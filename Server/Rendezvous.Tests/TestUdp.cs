using System;
using System.Net;
using System.Net.Sockets;
using LiteNetLib.Utils;

namespace Rendezvous.Tests
{
    /// <summary>A bare UDP socket speaking the rendezvous wire format, standing in for a game client.</summary>
    internal sealed class TestClient : IDisposable
    {
        private readonly UdpClient udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly IPEndPoint server;

        public TestClient(int serverPort)
        {
            server = new IPEndPoint(IPAddress.Loopback, serverPort);
            udp.Client.ReceiveTimeout = 2000;
        }

        public IPEndPoint EndPoint => (IPEndPoint)udp.Client.LocalEndPoint;
        public int Port => EndPoint.Port;

        /// <summary>The cookie put into every message; 0 until <see cref="GetCookie"/> fetched the real one.</summary>
        public long Cookie;
        public string Key = OnlineProtocol.GameKey;

        /// <summary>First contact, as the game does it: a HELLO without a cookie is answered with one.</summary>
        public TestClient GetCookie()
        {
            Send(OnlineProtocol.Hello, w => { w.Put(""); w.Put(OnlineProtocol.NatUnknown); });
            Cookie = Expect(OnlineProtocol.Cookie).GetLong();
            return this;
        }

        /// <summary>Send an unconnected control message: [0x08][tag][key][cookie][fields...].</summary>
        public void Send(string tag, Action<NetDataWriter> body = null, int? toPort = null)
        {
            var w = new NetDataWriter();
            w.Put(OnlineProtocol.UnconnectedProperty);
            w.Put(tag);
            w.Put(Key);
            w.Put(Cookie);
            body?.Invoke(w);
            udp.Send(w.Data, w.Length, toPort == null ? server : new IPEndPoint(IPAddress.Loopback, toPort.Value));
        }

        public void SendRaw(byte[] data) => udp.Send(data, data.Length, server);

        public byte[] ReceiveRaw(int timeoutMs = 2000)
        {
            udp.Client.ReceiveTimeout = timeoutMs;
            IPEndPoint from = null;
            try { return udp.Receive(ref from); }
            catch (SocketException) { return null; }
        }

        /// <summary>Receive control messages until one with the expected tag arrives; null on timeout.</summary>
        public NetDataReader Expect(string tag, int timeoutMs = 2000)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                byte[] data = ReceiveRaw((int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds));
                if (data == null) return null;
                if (data[0] != OnlineProtocol.UnconnectedProperty) continue;
                var r = new NetDataReader(data, 1, data.Length);
                if (r.GetString() == tag) return r;
            }
            return null;
        }

        public void Hello(string playerId, byte nat = OnlineProtocol.NatEndpointIndependent)
        {
            GetCookie();
            Send(OnlineProtocol.Hello, w => { w.Put(playerId); w.Put(nat); });
            Expect(OnlineProtocol.Welcome);
        }

        public void Dispose() => udp.Dispose();
    }

    internal static class Ports
    {
        /// <summary>A free UDP port p such that p+1 (the probe port) is free too.</summary>
        public static int FreeUdpPair()
        {
            for (int attempt = 0; attempt < 50; attempt++)
            {
                using var a = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                a.Bind(new IPEndPoint(IPAddress.Any, 0));
                int p = ((IPEndPoint)a.LocalEndPoint).Port;
                if (p >= 65534) continue;
                try
                {
                    using var b = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    b.Bind(new IPEndPoint(IPAddress.Any, p + 1));
                    return p;
                }
                catch (SocketException) { }
            }
            throw new InvalidOperationException("no free UDP port pair");
        }

        public static int FreeTcp()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }
    }
}
