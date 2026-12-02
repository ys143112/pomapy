#if UNITY_EDITOR
using System;
using System.Collections;
using NUnit.Framework;
using Pomapy;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

// One TCP server and two clients on this PC: the same path two Windows PCs use, without the UI.
public class NetworkLoopbackTests
{
    const string Press = "{\"version\":2,\"global\":[],\"stages\":[{\"name\":\"교전\",\"next\":[],\"rules\":[{\"all\":[],\"do\":\"Approach\",\"strike\":true}]}]}";
    sealed class Runner : MonoBehaviour {}
    sealed class NullLog : IMatchLog { public void Write(MatchState s, string n, int p, object d) {} public void Dispose() {} }

    static IEnumerator Compile(string text, FighterBuild build, Action<string,string> done, Func<bool> cancelled)
    {
        yield return null;
        done(Press, null);
    }

    ServerRoot server; TcpSeatListener listener; ClientRoot[] clients; GameObject runner;

    void Pump() { listener.Poll(); server.Update(Time.unscaledDeltaTime); foreach (var c in clients) c.Update(); }

    IEnumerator Until(Func<bool> condition, string what)
    {
        float end = Time.realtimeSinceStartup + 10;
        while (!condition() && Time.realtimeSinceStartup < end) { Pump(); yield return null; }
        Assert.IsTrue(condition(), what + " 시간 초과");
    }

    ClientRoot Seat(int p) => Array.Find(clients, c => c.MySeat == p);

    static Command Cmd(ClientRoot c, string kind, string text = null, int revision = 0) => new Command {
        playerId = c.MySeat, kind = kind, matchId = c.State.matchId, phaseId = c.State.phaseId, revision = revision, text = text,
        skill = c.State.seats[c.MySeat].skill };

    [UnityTest]
    public IEnumerator TwoClientsPlayOverTcpAndOpponentStrategyStaysHidden()
    {
        yield return SceneManager.LoadSceneAsync("Arena_MVP");
        var animals = UnityEngine.Object.FindFirstObjectByType<MatchRoot>().animals;
        runner = new GameObject("runner"); var jobs = runner.AddComponent<Runner>();
        server = new ServerRoot(animals, new NullLog(), Compile, job => jobs.StartCoroutine(job), local: false);
        listener = new TcpSeatListener(0, server);
        clients = new[] { new ClientRoot(animals), new ClientRoot(animals) };
        try
        {
            foreach (var c in clients) c.Connect("127.0.0.1", listener.Port);
            yield return Until(() => Array.TrueForAll(clients, c => c.State != null && c.Connected == 2 && c.MySeat >= 0), "두 클라이언트 접속");
            Assert.AreNotEqual(clients[0].MySeat, clients[1].MySeat);

            foreach (var c in clients) c.Send(Cmd(c, "lockAnimal", c.State.seats[c.MySeat].animalId));
            yield return Until(() => Array.TrueForAll(clients, c => c.State.phase == Phase.InitialInput), "출전 확정");

            Seat(0).Send(Cmd(Seat(0), "interpret", "A만 아는 작전", 1));
            Seat(1).Send(Cmd(Seat(1), "interpret", "B만 아는 작전", 1));
            yield return Until(() => Array.TrueForAll(clients, c => c.State.seats[c.MySeat].valid), "작전 해석");

            var a = Seat(0).State; var b = Seat(1).State;
            Assert.AreEqual("A만 아는 작전", a.seats[0].text);
            Assert.AreEqual("", a.seats[1].text, "A 화면에 B 원문이 오면 안 됨");
            Assert.AreEqual("", a.seats[1].preview, "A 화면에 B 해석이 오면 안 됨");
            Assert.AreEqual("", b.seats[0].text, "B 화면에 A 원문이 오면 안 됨");
            Assert.AreEqual("B만 아는 작전", b.seats[1].text);

            foreach (var c in clients) c.Send(Cmd(c, "confirm", null, 1));
            yield return Until(() => Array.TrueForAll(clients, c => c.State.phase == Phase.Fighting && c.State.combatTick > 10), "전투 시작");
            Assert.AreEqual("", Seat(0).State.seats[1].active, "전투 중에도 상대 작전은 비공개");
            Assert.AreEqual(Seat(0).State.seats[1].hp, Seat(1).State.seats[1].hp, "두 화면의 체력은 같아야 함");
            yield return Until(() => Array.TrueForAll(clients, c => System.Linq.Enumerable.Any(c.Events.Since(0), e => e.kind == "Hit")), "적중 이벤트 수신");

            // Chat in the middle of the fight: both screens get the same lines in the same order.
            Seat(0).Send(Cmd(Seat(0), "chat", "잘 피하네"));
            Seat(1).Send(Cmd(Seat(1), "chat", "아직 멀었어"));
            yield return Until(() => Array.TrueForAll(clients, c => c.Chat.Lines.Count == 2), "채팅 수신");
            for (int i = 0; i < 2; i++)
                Assert.AreEqual((clients[0].Chat.Lines[i].seq, clients[0].Chat.Lines[i].player, clients[0].Chat.Lines[i].text),
                    (clients[1].Chat.Lines[i].seq, clients[1].Chat.Lines[i].player, clients[1].Chat.Lines[i].text), "두 화면의 대화는 같아야 함");
            if (Seat(0).State.phase != Phase.Finished)
                Assert.AreEqual("", Seat(0).State.seats[1].active, "채팅 뒤에도 경기 중 상대 작전은 비공개");
        }
        finally
        {
            foreach (var c in clients) c.Dispose();
            listener.Dispose(); server.Dispose(); UnityEngine.Object.Destroy(runner);
        }
    }
}
#endif
