using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using Newtonsoft.Json;
using UnityEngine;

namespace Pomapy
{
    // Client side: connects to the server, sends commands and keeps the latest Frame it received.
    public sealed class ClientRoot : IDisposable
    {
        public MatchState State { get; private set; }
        public int MySeat { get; private set; } = -1;
        public int Connected { get; private set; }
        public string Status { get; private set; } = "";
        public bool Connecting { get; private set; }
        public readonly EventLog Events = new EventLog();
        public readonly ChatLog Chat = new ChatLog();
        readonly FighterDefinition[] animals;
        readonly ConcurrentQueue<Action> inbox = new ConcurrentQueue<Action>();
        ArenaWire link;
        int connectionAttempt;
        volatile bool disposed;

        public ClientRoot(FighterDefinition[] animals) { this.animals = animals; }

        public void Connect(string address, int port)
        {
            if (Connecting || link != null || string.IsNullOrWhiteSpace(address) || port < 1 || port > 65535) return;
            int attempt = ++connectionAttempt;
            Connecting = true;
            Status = "서버에 접속하는 중…";
            ArenaWire.Run(() =>
            {
                var tcp = new TcpClient();
                try
                {
                    var pending = tcp.BeginConnect(address.Trim(), port, null, null);
                    using (var wait = pending.AsyncWaitHandle)
                    {
                        if (!wait.WaitOne(6000)) throw new TimeoutException();
                        tcp.EndConnect(pending);
                    }
                    if (disposed) { tcp.Close(); return; }
                    inbox.Enqueue(() =>
                    {
                        if (attempt != connectionAttempt || disposed) { tcp.Close(); return; }
                        link = new ArenaWire(tcp, line => Queue(() => ReceiveFrame(attempt, line)),
                            () => Queue(() => Closed(attempt)), 131072);
                    });
                }
                catch (Exception)
                {
                    tcp.Close();
                    Queue(() => Closed(attempt));
                }
            });
        }

        public void Send(Command c) => link?.Send(c);

        public void Update()
        {
            for (int i = 0; i < 128 && inbox.TryDequeue(out var action); i++)
            {
                try { action(); }
                catch (JsonException e) { Debug.LogWarning("메시지 형식 오류: " + e.GetType().Name); }
            }
        }

        void Closed(int attempt)
        {
            if (attempt != connectionAttempt) return;
            link = null;
            State = null;
            MySeat = -1;
            Connected = 0;
            Connecting = false;
            Status = "연결이 종료되었습니다. 서버 주소·포트와 빈 자리를 확인하세요.";
        }

        void ReceiveFrame(int attempt, string line)
        {
            if (attempt != connectionAttempt) return;
            var f = JsonConvert.DeserializeObject<Frame>(line);
            if (f?.state?.seats?.Length != 2 || f.seat < 0 || f.seat > 1) return;
            for (int p = 0; p < 2; p++)
            {
                string id = f.state.seats[p]?.animalId;
                if (id != null && (State?.seats[p].animalId == id || Array.Exists(animals, animal => animal.animalId == id))) continue;
                link?.Dispose();
                Closed(attempt);
                connectionAttempt++;
                Status = "서버와 동물 목록이 다릅니다. 같은 버전의 클라이언트와 서버로 접속하세요.";
                return;
            }
            MySeat = f.seat;
            Connected = f.connected;
            bool transition = State?.matchId != f.state.matchId || State.phase != f.state.phase || State.phaseId != f.state.phaseId;
            State = f.state;
            if (f.events != null) Events.Add(f.events);
            Chat.Add(State.matchId, f.chat);
            if (transition) Debug.Log($"Pomapy seat={MySeat} match={State.matchId} phase={State.phaseId}/{State.phase} tick={State.combatTick} HP={State.seats[0].hp}/{State.seats[1].hp} {State.result}");
            Connecting = false;
        }

        void Queue(Action action)
        {
            if (disposed) return;
            if (inbox.Count >= 512) throw new IOException("수신 큐가 가득 찼습니다.");
            inbox.Enqueue(action);
        }

        public void Dispose()
        {
            disposed = true;
            link?.Dispose();
        }
    }
}
