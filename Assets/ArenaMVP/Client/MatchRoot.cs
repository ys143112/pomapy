using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace Pomapy
{
    public sealed class MatchRoot : MonoBehaviour
    {
        public FighterDefinition[] animals;
        public BattleView view;
        public int Port { get; private set; } = 7777;
        public int MySeat { get; private set; } = -1;
        public bool Local { get; private set; }
        public int Connected { get; private set; }
        public MatchState State { get; private set; }
        public string Status { get; private set; } = "";
        public bool Connecting { get; private set; }
        MatchController match;
        readonly ArenaWire[] peers = new ArenaWire[2];
        readonly ConcurrentQueue<Action> inbox = new ConcurrentQueue<Action>();
        // Bumping a seat's id cancels its running interpret job.
        readonly int[] jobIds = new int[2];
#if UNITY_EDITOR
        [NonSerialized] public Func<string,FighterBuild,Action<string,string>,Func<bool>,IEnumerator> editorCompiler = StrategyCompiler.Interpret;
#endif
        TcpListener listener;
        ArenaWire client;
        StreamWriter log;
        string logMatch;
        volatile bool disposed;
        int connectionAttempt;
        bool dirty;
        float accumulator, snapshotTime;

        static string Option(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        void Start()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = 60;
            int.TryParse(Option("-port"), out int port);
            if (port > 0 && port <= 65535) Port = port;
#if UNITY_SERVER && !UNITY_EDITOR
            if (view) view.gameObject.SetActive(false);
            try
            {
                listener = new TcpListener(IPAddress.Any, Port);
                listener.Start(4);
                CreateMatch();
                Debug.Log("Pomapy Dedicated Server TCP " + Port + " · " + Application.persistentDataPath);
            }
            catch (Exception e) { listener?.Stop(); listener = null; Debug.LogError(e.Message); Application.Quit(1); }
#elif UNITY_EDITOR
            if (Option("-connect") == null)
            {
                Local = true;
                Connected = 2;
                CreateMatch();
            }
            else Connect(Option("-connect"), Port);
#else
            if (Option("-connect") != null) Connect(Option("-connect"), Port);
#endif
        }

        void CreateMatch()
        {
            match = new MatchController(animals, Record);
            State = match.State;
            dirty = true;
        }

        void Record(MatchState state, string name, int player, object detail)
        {
            if (logMatch != state.matchId)
            {
                log?.Dispose();
                var dir = Path.Combine(Application.persistentDataPath, "MatchLogs");
                Directory.CreateDirectory(dir);
                log = new StreamWriter(Path.Combine(dir, state.matchId + ".jsonl"), false, new UTF8Encoding(false));
                logMatch = state.matchId;
            }
            log.WriteLine(JsonConvert.SerializeObject(new { state.matchId, state.phaseId, state.combatTick, @event = name,
                playerId = player < 0 ? null : (player == 0 ? "A" : "B"), detail }));
            if (name != "Decision") log.Flush();
        }

        public void Connect(string address, int port)
        {
            if (Connecting || client != null || string.IsNullOrWhiteSpace(address) || port < 1 || port > 65535) return;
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
                        client = new ArenaWire(tcp, line => Queue(() => ReceiveFrame(attempt, line)),
                            () => Queue(() => ClientClosed(attempt)), 131072);
                    });
                }
                catch (Exception)
                {
                    tcp.Close();
                    Queue(() => ClientClosed(attempt));
                }
            });
        }

        void ClientClosed(int attempt)
        {
            if (attempt != connectionAttempt) return;
            client = null;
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
                client?.Dispose();
                ClientClosed(attempt);
                connectionAttempt++;
                Status = "서버와 동물 목록이 다릅니다. 같은 버전의 클라이언트와 서버로 접속하세요.";
                return;
            }
            MySeat = f.seat;
            Connected = f.connected;
            bool transition = State?.matchId != f.state.matchId || State.phase != f.state.phase || State.phaseId != f.state.phaseId;
            State = f.state;
            if (transition) Debug.Log($"Pomapy seat={MySeat} match={State.matchId} phase={State.phaseId}/{State.phase} tick={State.combatTick} HP={State.seats[0].hp}/{State.seats[1].hp} {State.result}");
            Connecting = false;
        }

        void Queue(Action action)
        {
            if (disposed) return;
            if (inbox.Count >= 512) throw new IOException("수신 큐가 가득 찼습니다.");
            inbox.Enqueue(action);
        }

        void Accept()
        {
            if (listener == null || !listener.Pending()) return;
            var tcp = listener.AcceptTcpClient();
            int seat = Array.FindIndex(peers, p => p == null);
            if (seat < 0) { tcp.Close(); return; }
            ArenaWire peer = null;
            peer = new ArenaWire(tcp, line => Queue(() =>
            {
                if (peers[seat] != peer) return;
                var cmd = JsonConvert.DeserializeObject<Command>(line);
                if (cmd != null && cmd.playerId == seat) Handle(cmd);
            }), () => inbox.Enqueue(() =>
            {
                if (peers[seat] != peer) return;
                peers[seat] = null;
                Connected--;
                match.Record("Disconnected", seat, new { });
                NewMatch();
            }), 4096);
            peers[seat] = peer;
            Connected++;
            dirty = true;
            match.Record("Connected", seat, new { Connected });
        }

        void Update()
        {
            Accept();
            bool wasFighting = match != null && State.phase == Phase.Fighting;
            for (int i = 0; i < 128 && inbox.TryDequeue(out var action); i++)
            {
                try { action(); }
                catch (JsonException e) { Debug.LogWarning("메시지 형식 오류: " + e.GetType().Name); }
            }
            if (match == null) return;
            if (State.phase == Phase.Fighting && Connected == 2)
            {
                if (wasFighting) accumulator += Time.unscaledDeltaTime;
                while (accumulator >= 1f / MatchController.Hz && State.phase == Phase.Fighting)
                {
                    accumulator -= 1f / MatchController.Hz;
                    match.Tick();
                }
                if (State.phase == Phase.Finished) dirty = true;
            }
            else accumulator = 0;
            snapshotTime += Time.unscaledDeltaTime;
            if (dirty || (snapshotTime >= 0.05f && State.phase == Phase.Fighting)) Publish();
        }

        void Publish()
        {
            for (int i = 0; i < 2; i++) peers[i]?.Send(new Frame { state = State.ViewFor(i), seat = i, connected = Connected });
            dirty = false;
            snapshotTime = 0;
        }

        public void Send(int player, string kind, int revision = 0, string text = null, SkillBuild skill = SkillBuild.Basic)
        {
            if (State == null || (!Local && MySeat != player)) return;
            var c = new Command { playerId = player, kind = kind, matchId = State.matchId, phaseId = State.phaseId, revision = revision, text = text, skill = skill };
            if (Local) Handle(c);
            else client?.Send(c);
        }

        void Handle(Command c)
        {
            if (Connected != 2 || !match.Current(c.matchId, c.phaseId) || c.playerId < 0 || c.playerId > 1) return;
            int p = c.playerId;
            switch (c.kind)
            {
                case "animal": match.ChooseAnimal(p, c.text); break;
                case "build": match.ChooseBuild(p, c.skill); break;
                case "lockAnimal": match.LockAnimal(p, c.text, c.skill); break;
                case "edit": if (match.OpenEdit(p)) accumulator = 0; break;
                case "keep":
                    if (match.RestoreActive(p, c.revision)) jobIds[p]++;
                    break;
                case "confirm": if (match.Confirm(p, c.revision) && State.phase == Phase.Fighting) accumulator = 0; break;
                case "restart": if (State.phase == Phase.Finished) NewMatch(); break;
#if UNITY_EDITOR || UNITY_SERVER
                case "interpret":
                    if (match.BeginDraft(p, c.revision, c.text))
                    {
                        int job = ++jobIds[p];
                        Func<bool> cancelled = () => jobIds[p] != job;
                        match.Record("CompilerStarted", p, new { model = StrategyCompiler.Model, draftRevision = c.revision });
                        Action<string,string> completed = (json, error) =>
                        {
                            if (match.EndDraft(c.matchId, c.phaseId, p, c.revision, json, error)) dirty = true;
                        };
#if UNITY_EDITOR
                        StartCoroutine(editorCompiler(c.text, match.Builds[p], completed, cancelled));
#else
                        StartCoroutine(StrategyCompiler.Interpret(c.text, match.Builds[p], completed, cancelled));
#endif
                    }
                    break;
#endif
            }
            dirty = true; // Update publishes once at the end of the frame, however many commands arrived.
        }

        void NewMatch()
        {
            jobIds[0]++;
            jobIds[1]++;
            match.Reset();
            State = match.State;
            accumulator = 0;
            dirty = true;
        }

        void OnDestroy()
        {
            disposed = true;
            listener?.Stop();
            client?.Dispose();
            foreach (var peer in peers) peer?.Dispose();
            log?.Dispose();
        }
    }
}
