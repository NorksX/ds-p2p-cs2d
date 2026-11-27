using System;
using System.Net;
using System.Threading;
using Xunit;

namespace Rendezvous.Tests
{
    /// <summary>The client-side relay layer in isolation (same source file the Unity game compiles).</summary>
    public sealed class RelayLayerTests
    {
        private static readonly IPEndPoint Server = new IPEndPoint(IPAddress.Parse("198.51.100.10"), 7000);
        private static readonly IPEndPoint Peer = new IPEndPoint(IPAddress.Parse("203.0.113.5"), 50001);
        private static readonly byte[] Payload = { 9, 8, 7, 6 };

        private static RelayLayer NewLayer(double fallbackSeconds = 0)
        {
            return new RelayLayer
            {
                Server = Server,
                FallbackAfterPackets = 4,
                FallbackAfterSeconds = fallbackSeconds,
            };
        }

        /// <summary>Run one outbound packet through the layer the way LiteNetLib does (buffer has spare room).</summary>
        private static (IPEndPoint to, byte[] bytes) Out(RelayLayer layer, IPEndPoint to)
        {
            byte[] buffer = new byte[Payload.Length + layer.ExtraPacketSizeForLayer];
            Buffer.BlockCopy(Payload, 0, buffer, 0, Payload.Length);
            int offset = 0, length = Payload.Length;
            layer.ProcessOutBoundPacket(ref to, ref buffer, ref offset, ref length);
            return (to, buffer[offset..(offset + length)]);
        }

        private static (IPEndPoint from, byte[] bytes) In(RelayLayer layer, IPEndPoint from, byte[] packet)
        {
            byte[] buffer = (byte[])packet.Clone();
            int length = buffer.Length;
            layer.ProcessInboundPacket(ref from, ref buffer, ref length);
            return (from, buffer[..length]);
        }

        [Fact]
        public void Without_a_server_the_layer_does_nothing()
        {
            var layer = new RelayLayer { ForceRelay = true };
            var (to, bytes) = Out(layer, Peer);
            Assert.Equal(Peer, to);
            Assert.Equal(Payload, bytes);
        }

        [Fact]
        public void A_reply_from_the_peer_makes_the_path_direct()
        {
            var layer = NewLayer();
            Out(layer, Peer);
            In(layer, Peer, Payload);

            Assert.Equal(PathKind.Direct, layer.GetPath(Peer));
            for (int i = 0; i < 10; i++)
                Assert.Equal(Peer, Out(layer, Peer).to); // never relayed once direct
        }

        [Fact]
        public void Unanswered_sends_fall_back_to_the_relay_with_a_destination_header()
        {
            var layer = NewLayer();
            for (int i = 0; i < 4; i++)
                Assert.Equal(Peer, Out(layer, Peer).to); // first attempts go direct

            var (to, bytes) = Out(layer, Peer);          // 5th unanswered send: fall back
            Assert.Equal(Server, to);
            Assert.Equal(OnlineProtocol.RelayMagic, bytes[0]);
            Assert.Equal(Peer, RelayLayer.ReadHeader(bytes));
            Assert.Equal(Payload, bytes[OnlineProtocol.RelayHeaderSize..]);
            Assert.Equal(PathKind.Relayed, layer.GetPath(Peer));
        }

        [Fact]
        public void Fallback_waits_for_the_time_threshold_too()
        {
            var layer = NewLayer(fallbackSeconds: 30);
            for (int i = 0; i < 20; i++)
                Assert.Equal(Peer, Out(layer, Peer).to); // many sends, but not 30 s yet
            Assert.Equal(PathKind.Pending, layer.GetPath(Peer));
        }

        [Fact]
        public void A_relayed_frame_is_unwrapped_and_attributed_to_the_original_sender()
        {
            var layer = NewLayer();
            byte[] frame = new byte[OnlineProtocol.RelayHeaderSize + Payload.Length];
            RelayLayer.WriteHeader(frame, 0, Peer);
            Buffer.BlockCopy(Payload, 0, frame, OnlineProtocol.RelayHeaderSize, Payload.Length);

            var (from, bytes) = In(layer, Server, frame);
            Assert.Equal(Peer, from);
            Assert.Equal(Payload, bytes);

            // The peer relayed to us, so we relay back: both directions agree.
            Assert.Equal(PathKind.Relayed, layer.GetPath(Peer));
            Assert.Equal(Server, Out(layer, Peer).to);
        }

        [Fact]
        public void Control_messages_from_the_server_are_left_alone()
        {
            var layer = NewLayer();
            byte[] control = { OnlineProtocol.UnconnectedProperty, 1, 2, 3, 4, 5, 6, 7, 8 };
            var (from, bytes) = In(layer, Server, control);
            Assert.Equal(Server, from);
            Assert.Equal(control, bytes);
        }

        [Fact]
        public void Force_relay_wraps_from_the_first_packet()
        {
            var layer = NewLayer(fallbackSeconds: 30);
            layer.ForceRelay = true;
            Assert.Equal(Server, Out(layer, Peer).to);
        }

        [Fact]
        public void Direct_only_peers_are_never_relayed_even_when_forced()
        {
            var layer = NewLayer();
            layer.ForceRelay = true;
            layer.MarkDirectOnly(Peer);
            for (int i = 0; i < 10; i++)
                Assert.Equal(Peer, Out(layer, Peer).to);
        }

        [Fact]
        public void Lan_loopback_and_server_addresses_are_never_relayed()
        {
            var layer = NewLayer();
            layer.ForceRelay = true;
            foreach (string ip in new[] { "192.168.1.5", "10.0.0.7", "172.16.4.4", "127.0.0.1", "100.64.1.1", "198.51.100.10" })
            {
                var ep = new IPEndPoint(IPAddress.Parse(ip), 7001);
                Assert.Equal(ep, Out(layer, ep).to);
            }
        }

        [Fact]
        public void A_pause_between_sends_starts_a_fresh_attempt()
        {
            var layer = NewLayer();
            layer.AttemptIdleResetSeconds = 0.05;
            for (int i = 0; i < 4; i++)
                Out(layer, Peer);
            Thread.Sleep(150);

            Assert.Equal(Peer, Out(layer, Peer).to); // would have been the relay without the reset
            Assert.Equal(PathKind.Pending, layer.GetPath(Peer));
        }

        [Fact]
        public void Path_changes_are_reported_once_each()
        {
            var layer = NewLayer();
            Out(layer, Peer);
            In(layer, Peer, Payload);

            Assert.True(layer.TryDequeueChange(out IPEndPoint ep, out PathKind kind));
            Assert.Equal(Peer, ep);
            Assert.Equal(PathKind.Direct, kind);
            Assert.False(layer.TryDequeueChange(out _, out _));
        }

        [Fact]
        public void Reset_forgets_every_path()
        {
            var layer = NewLayer();
            Out(layer, Peer);
            In(layer, Peer, Payload);
            layer.Reset();
            Assert.Equal(PathKind.Pending, layer.GetPath(Peer));
        }
    }
}
