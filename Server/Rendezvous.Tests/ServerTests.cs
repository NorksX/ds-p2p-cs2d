using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using Xunit;

namespace Rendezvous.Tests
{
    /// <summary>The rendezvous server over real UDP on loopback, one fresh server per test.</summary>
    public sealed class ServerTests : IDisposable
    {
        private readonly int port = Ports.FreeUdpPair();
        private readonly RendezvousServer server;

        public ServerTests()
        {
            server = new RendezvousServer(port, logPath: "");
            server.Start();
        }

        public void Dispose() => server.Dispose();

        [Fact]
        public void Hello_is_answered_with_the_observed_public_endpoint()
        {
            using var c = new TestClient(port);
            c.Send(OnlineProtocol.Hello, w => { w.Put("alice"); w.Put(OnlineProtocol.NatUnknown); });

            var r = c.Expect(OnlineProtocol.Welcome);
            Assert.NotNull(r);
            Assert.Equal("127.0.0.1", r.GetString());
            Assert.Equal(c.Port, r.GetInt());
        }

        [Fact]
        public void Probe_port_reports_the_mapping_seen_on_the_second_port()
        {
            using var c = new TestClient(port);
            c.Send(OnlineProtocol.Probe, toPort: port + OnlineProtocol.ProbePortOffset);

            var r = c.Expect(OnlineProtocol.Probed);
            Assert.NotNull(r);
            r.GetString();
            // Same socket, no NAT in between: same port on both server ports = "cone" classification.
            Assert.Equal(c.Port, r.GetInt());
        }

        [Fact]
        public void Advertised_lobby_is_listed_with_the_hosts_public_endpoint()
        {
            using var host = new TestClient(port);
            using var browser = new TestClient(port);
            host.Hello("host");
            host.Send(OnlineProtocol.Host, w => { w.Put("lobby-1"); w.Put("Host's game"); w.Put(2); w.Put(4); w.Put(OnlineProtocol.NatEndpointIndependent); });
            Thread.Sleep(100);

            browser.Send(OnlineProtocol.List);
            var r = browser.Expect(OnlineProtocol.Lobbies);
            Assert.NotNull(r);
            Assert.Equal(1, r.GetInt());
            Assert.Equal("lobby-1", r.GetString());
            Assert.Equal("Host's game", r.GetString());
            Assert.Equal("127.0.0.1", r.GetString());
            Assert.Equal(host.Port, r.GetInt());
            Assert.Equal(2, r.GetInt());
            Assert.Equal(4, r.GetInt());
            Assert.Equal(OnlineProtocol.NatEndpointIndependent, r.GetByte());
        }

        [Fact]
        public void Join_introduces_both_sides_to_each_other()
        {
            using var host = new TestClient(port);
            using var joiner = new TestClient(port);
            host.Hello("host");
            host.Send(OnlineProtocol.Host, w => { w.Put("lobby-1"); w.Put("g"); w.Put(1); w.Put(4); w.Put(OnlineProtocol.NatEndpointIndependent); });
            joiner.Hello("joiner", OnlineProtocol.NatSymmetric);
            Thread.Sleep(100);

            joiner.Send(OnlineProtocol.Join, w => w.Put("lobby-1"));

            var punch = host.Expect(OnlineProtocol.Punch);
            Assert.NotNull(punch);
            Assert.Equal("127.0.0.1", punch.GetString());
            Assert.Equal(joiner.Port, punch.GetInt());
            Assert.Equal(OnlineProtocol.NatSymmetric, punch.GetByte());

            var joining = joiner.Expect(OnlineProtocol.Joining);
            Assert.NotNull(joining);
            Assert.Equal("lobby-1", joining.GetString());
            Assert.Equal("127.0.0.1", joining.GetString());
            Assert.Equal(host.Port, joining.GetInt());
            Assert.Equal(OnlineProtocol.NatEndpointIndependent, joining.GetByte());
        }

        [Fact]
        public void Joining_an_unknown_lobby_is_refused()
        {
            using var c = new TestClient(port);
            c.Send(OnlineProtocol.Join, w => w.Put("nope"));
            var r = c.Expect(OnlineProtocol.NoLobby);
            Assert.NotNull(r);
            Assert.Equal("nope", r.GetString());
        }

        [Fact]
        public void Unhost_from_the_host_removes_the_lobby()
        {
            using var host = new TestClient(port);
            host.Hello("host");
            host.Send(OnlineProtocol.Host, w => { w.Put("lobby-1"); w.Put("g"); w.Put(1); w.Put(4); w.Put((byte)1); });
            Thread.Sleep(100);
            host.Send(OnlineProtocol.Unhost, w => w.Put("lobby-1"));
            Thread.Sleep(100);

            host.Send(OnlineProtocol.List);
            var r = host.Expect(OnlineProtocol.Lobbies);
            Assert.Equal(0, r.GetInt());
        }

        [Fact]
        public void A_live_lobby_cannot_be_taken_over_by_another_endpoint()
        {
            using var host = new TestClient(port);
            using var attacker = new TestClient(port);
            host.Hello("host");
            attacker.Hello("attacker");
            host.Send(OnlineProtocol.Host, w => { w.Put("lobby-1"); w.Put("real"); w.Put(1); w.Put(4); w.Put((byte)1); });
            Thread.Sleep(100);

            // The attacker read the id from LIST and re-advertises it as its own, then tries to close it.
            attacker.Send(OnlineProtocol.Host, w => { w.Put("lobby-1"); w.Put("fake"); w.Put(1); w.Put(4); w.Put((byte)1); });
            attacker.Send(OnlineProtocol.Unhost, w => w.Put("lobby-1"));
            Thread.Sleep(100);

            attacker.Send(OnlineProtocol.List);
            var r = attacker.Expect(OnlineProtocol.Lobbies);
            Assert.Equal(1, r.GetInt());
            Assert.Equal("lobby-1", r.GetString());
            Assert.Equal("real", r.GetString());
            Assert.Equal(host.EndPoint.Address.ToString(), r.GetString());
            Assert.Equal(host.EndPoint.Port, r.GetInt());
            Assert.Equal(1, server.HostRejected);
        }

        [Fact]
        public void Relay_forwards_between_registered_players_naming_the_sender()
        {
            using var a = new TestClient(port);
            using var b = new TestClient(port);
            a.Hello("a");
            b.Hello("b");

            byte[] frame = new byte[OnlineProtocol.RelayHeaderSize + 3];
            RelayLayer.WriteHeader(frame, 0, b.EndPoint);
            frame[7] = 1; frame[8] = 2; frame[9] = 3;
            a.SendRaw(frame);

            byte[] got = b.ReceiveRaw();
            Assert.NotNull(got);
            Assert.Equal(OnlineProtocol.RelayMagic, got[0]);
            Assert.Equal(a.EndPoint, RelayLayer.ReadHeader(got));       // header now names the SENDER
            Assert.Equal(new byte[] { 1, 2, 3 }, got[7..]);
        }

        [Fact]
        public void Relay_towards_an_unregistered_peer_is_answered_with_NORELAY()
        {
            using var a = new TestClient(port);
            a.Hello("a");
            var stranger = new IPEndPoint(IPAddress.Parse("203.0.113.9"), 4444);

            byte[] frame = new byte[OnlineProtocol.RelayHeaderSize + 1];
            RelayLayer.WriteHeader(frame, 0, stranger);
            a.SendRaw(frame);

            var r = a.Expect(OnlineProtocol.NoRelay);
            Assert.NotNull(r);
            Assert.Equal("203.0.113.9", r.GetString());
            Assert.Equal(4444, r.GetInt());
        }

        [Fact]
        public void Relay_from_an_unregistered_sender_is_dropped_silently()
        {
            using var b = new TestClient(port);
            using var stranger = new TestClient(port);
            b.Hello("b");

            byte[] frame = new byte[OnlineProtocol.RelayHeaderSize + 1];
            RelayLayer.WriteHeader(frame, 0, b.EndPoint);
            stranger.SendRaw(frame);

            Assert.Null(b.ReceiveRaw(500));        // nothing forwarded: no open reflector
            Assert.Null(stranger.ReceiveRaw(300)); // and no answer to the stranger either
        }

        [Fact]
        public void Control_floods_from_one_address_are_rate_limited()
        {
            using var c = new TestClient(port);
            for (int i = 0; i < 300; i++)
                c.Send(OnlineProtocol.List);

            int answers = 0;
            while (c.ReceiveRaw(300) != null)
                answers++;

            Assert.InRange(answers, 30, 80);   // burst of 40 (+ refill), not 300
            Assert.True(server.ControlDropped > 0);
        }

        [Fact]
        public void Health_endpoint_reflects_whether_the_udp_service_answers()
        {
            int healthPort = Ports.FreeTcp();
            new HealthEndpoint(port, healthPort).Start();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

            var ok = http.GetAsync($"http://127.0.0.1:{healthPort}/healthz").Result;
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

            server.Dispose(); // UDP service gone, HTTP listener still up
            var bad = http.GetAsync($"http://127.0.0.1:{healthPort}/healthz").Result;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, bad.StatusCode);
        }
    }
}
