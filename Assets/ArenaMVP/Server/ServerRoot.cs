using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Pomapy
{
    // Server side of one match: owns the MatchController, applies commands, runs the 50 Hz loop and sends each seat its view.
    // Transport (ISeatLink), log (IMatchLog) and the strategy compiler come in from outside.
    public sealed class ServerRoot : IDisposable
    {
        public delegate IEnumerator Compiler(string text, FighterBuild build, Action<string,string> finish, Func<bool> cancelled);

        public MatchState State => match.State;
        public int Connected { get; private set; }
        readonly MatchController match;
        readonly IMatchLog log;
        readonly Compiler compile;
        readonly Action<IEnumerator> startJob;
        readonly ISeatLink[] peers = new ISeatLink[2];
        readonly ConcurrentQueue<Action> inbox = new ConcurrentQueue<Action>();
        // Bumping a seat's id cancels its running interpret job.
        readonly int[] jobIds = new int[2];
        bool dirty = true;
        float accumulator, snapshotTime;

        // local: the editor plays both seats in one process, so both are always connected.
        public ServerRoot(FighterDefinition[] animals, IMatchLog log, Compiler compile, Action<IEnumerator> startJob, bool local)
        {
            this.log = log;
            this.compile = compile;
            this.startJob = startJob;
            match = new MatchController(animals, log.Write);
            if (local) Connected = 2;
        }

        // Called from transport threads; the work runs on Unity's thread in Update.
        public void Post(Action action, bool always = false)
        {
            if (!always && inbox.Count >= 512) throw new IOException("수신 큐가 가득 찼습니다.");
            inbox.Enqueue(action);
        }

        public int FreeSeat() => Array.FindIndex(peers, p => p == null);

        public void Attach(int seat, ISeatLink link)
        {
            peers[seat] = link;
            Connected++;
            dirty = true;
            match.Record("Connected", seat, new { Connected });
        }

        public void Receive(int seat, ISeatLink link, string line)
        {
            if (peers[seat] != link) return;
            var cmd = JsonConvert.DeserializeObject<Command>(line);
            if (cmd != null && cmd.playerId == seat) Handle(cmd);
        }

        public void Detach(int seat, ISeatLink link)
        {
            if (peers[seat] != link) return;
            peers[seat] = null;
            Connected--;
            match.Record("Disconnected", seat, new { });
            NewMatch();
        }

        public void Update(float deltaTime)
        {
            bool wasFighting = State.phase == Phase.Fighting;
            for (int i = 0; i < 128 && inbox.TryDequeue(out var action); i++)
            {
                try { action(); }
                catch (JsonException e) { Debug.LogWarning("메시지 형식 오류: " + e.GetType().Name); }
            }
            if (State.phase == Phase.Fighting && Connected == 2)
            {
                if (wasFighting) accumulator += deltaTime;
                while (accumulator >= 1f / MatchController.Hz && State.phase == Phase.Fighting)
                {
                    accumulator -= 1f / MatchController.Hz;
                    match.Tick();
                }
                if (State.phase == Phase.Finished) dirty = true;
            }
            else accumulator = 0;
            snapshotTime += deltaTime;
            if (dirty || (snapshotTime >= 0.05f && State.phase == Phase.Fighting)) Publish();
        }

        // Recent battle events for a local screen; remote screens get them in each Frame.
        public readonly EventLog Events = new EventLog();
        public readonly ChatLog Chat = new ChatLog();

        void Publish()
        {
            var events = match.TakeEvents();
            var chat = match.TakeChat();
            Events.Add(events);
            Chat.Add(State.matchId, chat);
            for (int i = 0; i < 2; i++) peers[i]?.Send(new Frame { state = State.ViewFor(i), seat = i, connected = Connected, events = events, chat = chat });
            dirty = false;
            snapshotTime = 0;
        }

        public void Handle(Command c)
        {
            // Chat belongs to the match, not a phase: accept it across phase changes of the same match.
            if (c.kind == "chat")
            {
                if (Connected == 2 && c.matchId == State.matchId && match.Chat(c.playerId, c.text, Time.realtimeSinceStartupAsDouble)) dirty = true;
                return;
            }
            if (Connected != 2 || !match.Current(c.matchId, c.phaseId) || c.playerId < 0 || c.playerId > 1) return;
            int p = c.playerId;
            switch (c.kind)
            {
                case "animal": match.ChooseAnimal(p, c.text); break;
                case "build": match.ChooseBuild(p, c.skill); break;
                case "lockAnimal": match.LockAnimal(p, c.text, c.skill); break;
                case "edit": if (match.OpenEdit(p)) accumulator = 0; break;
                case "draftBuild":
                    if (match.ChooseDraftBuild(p, c.revision, c.skill)) jobIds[p]++;
                    break;
                case "keep":
                    if (match.RestoreActive(p, c.revision)) jobIds[p]++;
                    break;
                case "confirm": if (match.Confirm(p, c.revision) && State.phase == Phase.Fighting) accumulator = 0; break;
                case "restart": if (State.phase == Phase.Finished) NewMatch(); break;
                case "interpret":
                    if (match.BeginDraft(p, c.revision, c.text))
                    {
                        int job = ++jobIds[p];
                        if (match.TryCompleteRecommendedDraft(p, c.revision)) break;
                        Func<bool> cancelled = () => jobIds[p] != job;
                        match.Record("CompilerStarted", p, new { model = StrategyCompiler.Model, draftRevision = c.revision });
                        Action<string,string> completed = (json, error) =>
                        {
                            if (match.EndDraft(c.matchId, c.phaseId, p, c.revision, json, error)) dirty = true;
                        };
                        startJob(compile(c.text, match.BuildForDraft(p), completed, cancelled));
                    }
                    break;
            }
            dirty = true; // Update publishes once at the end of the frame, however many commands arrived.
        }

        void NewMatch()
        {
            jobIds[0]++;
            jobIds[1]++;
            match.Reset();
            accumulator = 0;
            dirty = true;
        }

        public void Dispose()
        {
            foreach (var peer in peers) peer?.Dispose();
            log.Dispose();
        }
    }
}
