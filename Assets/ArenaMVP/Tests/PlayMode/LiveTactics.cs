#if UNITY_EDITOR_WIN
using System;
using System.Collections;
using NUnit.Framework;
using Pomapy;
using UnityEngine.TestTools;

public class LiveTactics
{
    static Move FirstDecision(Strategy strategy, double hp, float distance, bool recentHit, bool ready = true, bool enemyClosing = false)
    {
        var build = new FighterBuild { maxHp = 100 };
        var match = new MatchController(build,build);
        for (int i = 0; i < 2; i++)
        {
            match.BeginDraft(i,1,"검사");
            match.EndDraft(match.State.matchId,0,i,1,i == 0 ? strategy.Json :
                "{\"version\":1,\"rules\":[{\"all\":[],\"do\":\"Wait\"}]}",null);
            Assert.IsTrue(match.Confirm(i,1));
        }
        var seat = match.State.seats[0];
        match.State.combatTick = 10;
        seat.x = 0;
        match.State.seats[1].x = distance;
        match.State.seats[1].closing = enemyClosing;
        seat.hp = (int)Math.Round(hp * 100);
        seat.nextAttack = ready ? 0 : 30;
        seat.recentUntil = recentHit ? 20 : 0;
        match.Step();
        foreach (Move action in Enum.GetValues(typeof(Move)))
            if (Strategy.Label(action) == seat.action) return action;
        throw new InvalidOperationException(seat.action);
    }

    [UnityTest]
    public IEnumerator LiveCountersAndTimedRepeat()
    {
        if (Environment.GetEnvironmentVariable("POMAPY_TEST_LIVE_GEMINI") != "1")
            Assert.Ignore("실제 Gemini 검사는 POMAPY_TEST_LIVE_GEMINI=1로 활성화합니다.");
        var build = new FighterBuild();
        foreach (bool reactToDamage in new[] {false,true})
        {
            string trigger = reactToDamage ? "내가 두 번 맞으면" : "내가 상대를 두 번 맞히면";
            string sentence = "붙어서 기본 공격해. " + trigger + " 2초 동안 공격하지 말고 후퇴한 뒤 처음부터 반복해.";
            string json=null,error=null;
            yield return StrategyCompiler.Interpret(sentence,build,(j,e)=>{json=j;error=e;});
            Assert.IsNull(error);
            var match = new MatchController(build,new FighterBuild());
            for (int p=0;p<2;p++)
            {
                Assert.IsTrue(match.BeginDraft(p,1,p==0 ? sentence : "대기"));
                match.EndDraft(match.State.matchId,0,p,1,p==0 ? json : "{\"version\":1,\"rules\":[{\"all\":[],\"do\":\"Wait\"}]}",null);
                Assert.IsTrue(match.Confirm(p,1),match.State.seats[p].error);
            }
            var seat=match.State.seats[0];
            TestContext.WriteLine(sentence + "\n" + seat.preview);
            seat.x=0;
            match.State.seats[1].x=1.5f;
            for (int i=0;i<52;i++) match.Step();
            Assert.IsNotEmpty(seat.stage);
            Assert.AreEqual(40,match.State.seats[1].hp);
            Assert.AreEqual(!reactToDamage,seat.action=="후퇴");
            if (!reactToDamage)
            {
                while (match.State.combatTick < 151) match.Step();
                Assert.AreEqual("후퇴",seat.action);
                match.Step();
                Assert.AreEqual("접근",seat.action);
            }
        }
    }

    [UnityTest]
    public IEnumerator SideMovementCombinesWithOtherOrders()
    {
        if (Environment.GetEnvironmentVariable("POMAPY_TEST_LIVE_GEMINI") != "1")
            Assert.Ignore("실제 Gemini 검사는 POMAPY_TEST_LIVE_GEMINI=1로 활성화합니다.");
        var build = new FighterBuild { name = "고양이", maxHp = 40 };
        string json=null, error=null;
        yield return StrategyCompiler.Interpret("상대를 중심으로 반지름 3미터 원을 시계 방향으로 돌아. 공격은 하지 마.",build,(j,e)=>{json=j;error=e;});
        Assert.IsNull(error);
        var orbit=Strategy.Parse(json,build);
        TestContext.WriteLine(orbit.Preview);
        Assert.AreEqual(Move.StrafeLeft,FirstDecision(orbit,1,5,false));
        Assert.AreEqual(Move.StrafeLeft,FirstDecision(orbit,1,2,false));
        Assert.AreEqual(Move.StrafeLeft,FirstDecision(orbit,1,3,false));

        yield return StrategyCompiler.Interpret("피가 절반 아래면 무조건 물러나. 그 외에는 붙어서 때리고 다음 공격을 준비하는 동안 오른쪽으로 옆걸음쳐.",build,(j,e)=>{json=j;error=e;});
        Assert.IsNull(error);
        var mix=Strategy.Parse(json,build);
        TestContext.WriteLine(mix.Preview);
        Assert.AreEqual(Move.Retreat,FirstDecision(mix,.49,1.4f,false,true));
        Assert.AreEqual(Move.Approach,FirstDecision(mix,1,5,false,true));
        Assert.AreEqual(Move.BasicAttack,FirstDecision(mix,1,1.4f,false,true));
        Assert.AreEqual(Move.StrafeRight,FirstDecision(mix,1,1.4f,false,false));
    }

    [UnityTest]
    public IEnumerator KoreanOrdersSelectExpectedActions()
    {
        if (Environment.GetEnvironmentVariable("POMAPY_TEST_LIVE_GEMINI") != "1")
            Assert.Ignore("실제 Gemini 회귀 검사는 POMAPY_TEST_LIVE_GEMINI=1로 활성화합니다.");
        var build = new FighterBuild { name = "고양이", maxHp = 40 };
        string[] lines = { "도망가", "도망가면서 때려", "상대랑 3미터 간격을 유지해", "나한테 붙는 애만 때려. 쫓아가지는 마", "붙어서 싸우다가 내 체력이 30% 미만이면 3m까지 물러나", "상대가 멈춰 있어도 사거리 안이면 때려. 밖이면 가만히 기다려.", "상대 뒤로 순간이동해" };
        var expected = new [] {
            new[]{Move.Retreat,Move.Retreat,Move.Retreat,Move.Retreat},
            new[]{Move.Approach,Move.BasicAttack,Move.Retreat,Move.Approach},
            new[]{Move.Approach,Move.Retreat,Move.Retreat,Move.Wait},
            new[]{Move.Wait,Move.BasicAttack,Move.BasicAttack,Move.Wait},
            new[]{Move.Approach,Move.BasicAttack,Move.Retreat,Move.Wait},
            new[]{Move.Wait,Move.BasicAttack,Move.BasicAttack,Move.Wait}
        };
        // Check every sentence before failing: model answers vary, so one run should show all misses.
        var misses=new System.Collections.Generic.List<string>();
        for(int i=0;i<lines.Length;i++)
        {
            string json=null,error=null;
            yield return StrategyCompiler.Interpret(lines[i],build,(j,e)=>{json=j;error=e;});
            if(error!=null) { misses.Add(lines[i]+": "+error); continue; }
            if(i==expected.Length)
            {
                try { Strategy.Parse(json,build); misses.Add(lines[i]+": 지원 불가여야 함\n"+json); }
                catch (FormatException) { TestContext.WriteLine(lines[i]+" → 지원 불가"); }
                continue;
            }
            var s=Strategy.Parse(json,build);
            var actual=new[]{
                FirstDecision(s,1,5,false,enemyClosing:i==3),FirstDecision(s,1,1.4f,false,enemyClosing:i==3),
                FirstDecision(s,.25,1.4f,true,enemyClosing:i==3),FirstDecision(s,.25,3,false,enemyClosing:i==3)
            };
            string report=lines[i]+"\n"+s.Preview+"\n기대 "+string.Join(",",expected[i])+" · 실제 "+string.Join(",",actual);
            TestContext.WriteLine(report);
            if(!System.Linq.Enumerable.SequenceEqual(expected[i],actual)) misses.Add(report);
        }
        Assert.IsEmpty(misses,string.Join("\n\n",misses));
    }
    sealed class Runner : UnityEngine.MonoBehaviour {}

    [UnityTest]
    public IEnumerator CancelledInterpretEndsWithoutCallback()
    {
        if (Environment.GetEnvironmentVariable("POMAPY_TEST_LIVE_GEMINI") != "1")
            Assert.Ignore("실제 Gemini 검사는 POMAPY_TEST_LIVE_GEMINI=1로 활성화합니다.");
        bool cancel = false, called = false, ended = false;
        IEnumerator Run()
        {
            yield return StrategyCompiler.Interpret("붙어서 공격해", new FighterBuild(), (j,e) => called = true, () => cancel);
            ended = true;
        }
        var runner = new UnityEngine.GameObject("runner").AddComponent<Runner>();
        runner.StartCoroutine(Run());
        yield return null;
        yield return null;
        Assert.IsFalse(ended, "요청을 보내기 전에 끝남");
        cancel = true;
        for (int i = 0; i < 5 && !ended; i++) yield return null;
        UnityEngine.Object.Destroy(runner.gameObject);
        Assert.IsTrue(ended, "취소 후에도 계속 실행");
        Assert.IsFalse(called, "취소한 해석이 결과를 보냄");
    }
}
#endif
