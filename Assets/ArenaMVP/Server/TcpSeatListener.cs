using System;
using System.Net;
using System.Net.Sockets;

namespace Pomapy
{
    // Transport adapter: accepts TCP players on one port and hands each to the server as a seat.
    public sealed class TcpSeatListener : IDisposable
    {
        readonly TcpListener listener;
        readonly ServerRoot server;
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public TcpSeatListener(int port, ServerRoot server)
        {
            this.server = server;
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start(4);
        }

        public void Poll()
        {
            if (!listener.Pending()) return;
            var tcp = listener.AcceptTcpClient();
            int seat = server.FreeSeat();
            if (seat < 0) { tcp.Close(); return; }
            ArenaWire peer = null;
            peer = new ArenaWire(tcp, line => server.Post(() => server.Receive(seat, peer, line)),
                () => server.Post(() => server.Detach(seat, peer), always: true), 4096);
            server.Attach(seat, peer);
        }

        public void Dispose() => listener.Stop();
    }
}
