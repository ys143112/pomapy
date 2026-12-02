using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace Pomapy
{
    [Serializable]
    public sealed class Command
    {
        public string kind, matchId, text;
        public int phaseId, playerId, revision;
        public SkillBuild skill;
    }

    [Serializable]
    public sealed class Frame
    {
        public int seat, connected;
        public MatchState state;
        public BattleEvent[] events; // what the battle decided since the previous frame
        public ChatLine[] chat;      // chat lines accepted since the previous frame
    }

    // Transport port: one seat's outgoing channel. ArenaWire (TCP) today; an NGO adapter could replace it.
    public interface ISeatLink : IDisposable
    {
        void Send(object message);
    }

    // One ordered, length-prefixed stream per seat. Never wait for a slow peer on Unity's thread.
    public sealed class ArenaWire : ISeatLink
    {
        readonly TcpClient socket;
        readonly BlockingCollection<byte[]> outgoing = new BlockingCollection<byte[]>(64);
        readonly Action<string> receive;
        readonly Action closed;
        readonly int maxInbound;
        int stopped;

        public ArenaWire(TcpClient socket, Action<string> receive, Action closed, int maxInbound)
        {
            this.socket = socket;
            this.receive = receive;
            this.closed = closed;
            this.maxInbound = maxInbound;
            socket.NoDelay = true;
            socket.SendTimeout = 4000;
            Run(Read);
            Run(Write);
        }

        public static void Run(ThreadStart work) => new Thread(work) { IsBackground = true }.Start();
        public void Send(object message)
        {
            if (Volatile.Read(ref stopped) != 0) return;
            var data = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(message));
            try { if (!outgoing.TryAdd(data)) Dispose(); }
            catch (InvalidOperationException) { }
        }

        static void ReadExactly(Stream stream, byte[] buffer)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int n = stream.Read(buffer, offset, buffer.Length - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
        }

        void Read()
        {
            try
            {
                var stream = socket.GetStream();
                var header = new byte[4];
                while (Volatile.Read(ref stopped) == 0)
                {
                    ReadExactly(stream, header);
                    int size = BitConverter.ToInt32(header, 0);
                    if (size < 1 || size > maxInbound) break;
                    var data = new byte[size];
                    ReadExactly(stream, data);
                    receive(Encoding.UTF8.GetString(data));
                }
            }
            catch (Exception) when (socket != null) { }
            finally { Dispose(); }
        }

        void Write()
        {
            try
            {
                var stream = socket.GetStream();
                foreach (var data in outgoing.GetConsumingEnumerable())
                {
                    var header = BitConverter.GetBytes(data.Length);
                    stream.Write(header, 0, header.Length);
                    stream.Write(data, 0, data.Length);
                }
            }
            catch (Exception) when (socket != null) { }
            finally { Dispose(); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            outgoing.CompleteAdding();
            socket.Close();
            closed();
        }
    }
}
