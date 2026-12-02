using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace Pomapy
{
    // Scene entry point. Builds the server side (dedicated server, editor local match) or the client side,
    // and gives BattleView one place to read state and send commands.
    public sealed class MatchRoot : MonoBehaviour
    {
        public FighterDefinition[] animals;
        public BattleView view;
        public int Port { get; private set; } = 7777;
        public bool Local { get; private set; }
#if UNITY_EDITOR
        [NonSerialized] public Func<string,FighterBuild,Action<string,string>,Func<bool>,IEnumerator> editorCompiler = StrategyCompiler.Interpret;
#endif
#if UNITY_EDITOR || UNITY_SERVER
        ServerRoot server;
        TcpSeatListener listener;
        MatchState ServerState => server?.State;
        EventLog ServerEvents => server?.Events;
        ChatLog ServerChat => server?.Chat;
        int ServerConnected => server?.Connected ?? 0;
#else
        MatchState ServerState => null;
        EventLog ServerEvents => null;
        ChatLog ServerChat => null;
        int ServerConnected => 0;
#endif
        ClientRoot client;

        public MatchState State => ServerState ?? client?.State;
        // Battle events (hit, miss, skill...) in arrival order, for effects that should fire on the moment.
        public EventLog Events => ServerEvents ?? client?.Events;
        // This match's chat, oldest first. Send with Send(player, "chat", text: message).
        public ChatLog Chat => ServerChat ?? client?.Chat;
        public int Connected => client != null ? client.Connected : ServerConnected;
        public int MySeat => client?.MySeat ?? -1;
        public string Status => client?.Status ?? "";
        public bool Connecting => client?.Connecting ?? false;

#if UNITY_EDITOR
        public const string TwoScreenTestKey = "Pomapy.TwoScreenTest";
        // Multiplayer Play Mode's additional editors (Player 2, 3...). The project path does not show it: clones report the main Assets folder.
        static bool AdditionalEditor => !Unity.Multiplayer.PlayMode.CurrentPlayer.IsMainEditor;

        // A script reload during Play drops the listener field but not its socket, which then holds the port until the editor quits.
        void OnEnable() => UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ReleasePort;
        void OnDisable() => UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ReleasePort;
        void ReleasePort() { listener?.Dispose(); listener = null; }

        // The additional editors can enter Play before the main editor listens, so retry for a while.
        IEnumerator JoinLocalServer()
        {
            for (int i = 0; i < 30 && client?.State == null; i++)
            {
                if (client == null || !client.Connecting) Connect("127.0.0.1", Port);
                yield return new WaitForSecondsRealtime(1);
            }
        }
#endif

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
                server = NewServer(local: false);
                listener = new TcpSeatListener(Port, server);
                Debug.Log("Pomapy Dedicated Server TCP " + Port + " · " + Application.persistentDataPath);
            }
            catch (Exception e) { listener?.Dispose(); listener = null; Debug.LogError(e.Message); Application.Quit(1); }
#elif UNITY_EDITOR
            if (Option("-connect") != null) Connect(Option("-connect"), Port);
            // Command-line test runs (unity test, CI) always use one screen, whatever this PC's test mode is.
            else if (!Application.isBatchMode && UnityEditor.EditorPrefs.GetBool(TwoScreenTestKey, false))
            {
                // Two-screen test (Pomapy → 테스트 모드): the main editor serves and watches, Multiplayer Play Mode's additional editors join as A and B.
                if (AdditionalEditor) StartCoroutine(JoinLocalServer());
                else
                {
                    server = NewServer(local: false);
                    try
                    {
                        listener = new TcpSeatListener(Port, server);
                        Debug.Log("Pomapy 두 화면 테스트 · 서버 TCP " + Port + " · 추가 에디터 2개가 A·B로 접속합니다.");
                    }
                    catch (System.Net.Sockets.SocketException)
                    {
                        Debug.LogError($"Pomapy 두 화면 테스트 · 포트 {Port}을 이미 다른 곳이 쓰고 있어 서버를 열지 못했습니다. 다른 Play·서버를 멈추고, 그래도 안 되면 메인 에디터를 다시 여세요.");
                    }
                }
            }
            else
            {
                Local = true;
                server = NewServer(local: true);
            }
#else
            if (Option("-connect") != null) Connect(Option("-connect"), Port);
#endif
        }

#if UNITY_EDITOR || UNITY_SERVER
        ServerRoot NewServer(bool local)
        {
            var log = new JsonlMatchLog(Path.Combine(Application.persistentDataPath, "MatchLogs"));
#if UNITY_EDITOR
            // Read the field at call time: tests swap editorCompiler after Start.
            ServerRoot.Compiler compile = (text, build, finish, cancelled) => editorCompiler(text, build, finish, cancelled);
#else
            ServerRoot.Compiler compile = StrategyCompiler.Interpret;
#endif
            return new ServerRoot(animals, log, compile, job => StartCoroutine(job), local);
        }
#endif

        public void Connect(string address, int port)
        {
            client ??= new ClientRoot(animals);
            client.Connect(address, port);
        }

        void Update()
        {
#if UNITY_EDITOR || UNITY_SERVER
            listener?.Poll();
            server?.Update(Time.unscaledDeltaTime);
#endif
            client?.Update();
        }

        public void Send(int player, string kind, int revision = 0, string text = null, SkillBuild skill = SkillBuild.Basic)
        {
            if (State == null || (!Local && MySeat != player)) return;
            var c = new Command { playerId = player, kind = kind, matchId = State.matchId, phaseId = State.phaseId, revision = revision, text = text, skill = skill };
#if UNITY_EDITOR || UNITY_SERVER
            if (Local) { server.Handle(c); return; }
#endif
            client?.Send(c);
        }

        void OnDestroy()
        {
#if UNITY_EDITOR || UNITY_SERVER
            listener?.Dispose();
            server?.Dispose();
#endif
            client?.Dispose();
        }
    }
}
