using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pomapy;

public class MatchTests
{
    const string Press = "{\"version\":1,\"rules\":[{\"all\":[[\"distance\",\">\",1.5]],\"do\":\"Approach\"},{\"all\":[],\"do\":\"BasicAttack\"}]}";
    const string Kite = "{\"version\":1,\"rules\":[{\"all\":[[\"recentHit\",\"==\",true]],\"do\":\"Retreat\"}," ;
    static string HitRun => Kite + Press.Substring(Press.IndexOf("[{",StringComparison.Ordinal)+1);
    static string Low => Press.Replace("\"rules\":[","\"rules\":[{\"all\":[[\"hpRatio\",\"<\",0.3],[\"distance\",\"<\",3]],\"do\":\"Retreat\"},{\"all\":[[\"hpRatio\",\"<\",0.3]],\"do\":\"Wait\"},");

    static MatchController Make(int damage=10,Action<MatchState,string,int,object> log=null) =>
        new MatchController(new FighterBuild{name="소",damage=damage},new FighterBuild{name="고양이",maxHp=40,damage=damage},log);
    static void Draft(MatchController m,int p,string json,int revision=1)
    {
        Assert.IsTrue(m.BeginDraft(p,revision,"테스트 전략"));
        Assert.IsTrue(m.EndDraft(m.State.matchId,m.State.phaseId,p,revision,json,null));
        Assert.IsTrue(m.State.seats[p].valid,m.State.seats[p].error);
    }
    static void Start(MatchController m,string b=Press)
    {
        Draft(m,0,Press); Draft(m,1,b);
        Assert.IsTrue(m.Confirm(0,1));
        m.Step();
        Assert.AreEqual(0,m.State.combatTick);
        Assert.IsTrue(m.Confirm(1,1));
    }
    static void Resume(MatchController m)
    {
        Assert.IsTrue(m.Confirm(0,0));
        Assert.IsTrue(m.Confirm(1,0));
    }

    [Test] public void E01_E09_DefaultResultOnceAndFreshRestart()
    {
        int ends=0;
        var m=Make(10,(s,e,p,d)=>{if(e=="MatchEnded")ends++;});
        Start(m);
        for(int i=0;i<1501;i++)m.Tick();
        Assert.AreEqual("소 승리 · 고양이 탈락",m.State.result);
        Assert.AreEqual(20,m.State.seats[0].hp);
        Assert.AreEqual(0,m.State.seats[1].hp);
        Assert.AreEqual(1,ends);
        var old=m.State;
        m.Reset();
        Assert.IsFalse(m.Current(old.matchId,old.phaseId));
        Assert.AreEqual(Phase.InitialInput,m.State.phase);
        Assert.AreEqual(60,m.State.seats[0].hp);
        Assert.AreEqual(2,m.State.seats[1].chances);
        Assert.IsFalse(m.State.seats[0].valid);
    }
    [TestCase(0)]
    [TestCase(MatchController.Limit - 1)]
    public void E02_SimultaneousKnockoutBeforeTimeout(int tick)
    {
        var m=Make(); Start(m);
        foreach(var s in m.State.seats){s.hp=10;s.x=0;}
        m.State.combatTick=tick;m.Tick();
        Assert.AreEqual("무승부 · 동시 탈락",m.State.result);
    }
    [Test] public void E03_TimeoutAtCombatLimit()
    {
        var m=Make(0); Start(m);
        for(int i=0;i<MatchController.Limit - 1;i++)m.Tick();
        Assert.AreEqual(Phase.Fighting,m.State.phase);
        m.Tick();Assert.AreEqual("무승부 · 제한 시간",m.State.result);
    }
    [Test] public void OpponentStrategyHiddenUntilFinished()
    {
        var m=Make(); Start(m,HitRun); m.Step();
        var view=m.State.ViewFor(0);
        Assert.AreEqual("테스트 전략",view.seats[0].text);
        Assert.IsNotEmpty(view.seats[0].preview);
        var other=view.seats[1];
        Assert.AreEqual("",other.text); Assert.AreEqual("",other.active); Assert.AreEqual("",other.preview);
        Assert.AreEqual("비공개",other.stage);
        Assert.AreEqual(m.State.seats[1].hp,other.hp);
        Assert.AreEqual("테스트 전략",m.State.seats[1].text,"원본 상태는 그대로");
        m.State.phase=Phase.Finished;
        Assert.AreSame(m.State,m.State.ViewFor(0));
    }
    [Test] public void BattleEventsReportHitsOnceAndSkipDecisions()
    {
        var m=Make(); Start(m);
        for(int i=0;i<200 && m.State.seats[1].hp==m.State.seats[1].maxHp;i++) m.Tick();
        var events=m.TakeEvents();
        var hit=System.Array.Find(events,e=>e.kind=="Hit");
        Assert.IsNotNull(hit,"적중 이벤트");
        Assert.IsFalse(System.Array.Exists(events,e=>e.kind=="Decision"),"매 틱 결정 기록은 이벤트가 아님");
        Assert.IsEmpty(m.TakeEvents(),"한 번 꺼낸 이벤트는 다시 나오지 않음");
        var log=new EventLog(); log.Add(events); int seen=log.Total;
        log.Add(new[]{new BattleEvent{kind="Miss"}});
        CollectionAssert.AreEqual(new[]{"Miss"},System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(log.Since(seen),e=>e.kind)));
    }
    [Test] public void AutomaticSkillOriginStaysInServerLog()
    {
        const string autoCast = "{\"version\":2,\"skillPolicy\":\"Auto\",\"global\":[],\"stages\":[{\"name\":\"교전\",\"next\":[],\"rules\":[{\"all\":[],\"do\":\"Wait\"}]}]}";
        object serverCast = null;
        var match = new MatchController(new FighterBuild { skill = SkillBuild.Pyromancer }, new FighterBuild(),
            (_, name, _, detail) => { if (name == "SkillCast") serverCast = detail; });
        Draft(match, 0, autoCast);
        Draft(match, 1, Press);
        Assert.IsTrue(match.Confirm(0, 1));
        Assert.IsTrue(match.Confirm(1, 1));
        match.State.seats[0].x = 0;
        match.State.seats[1].x = 3;
        match.Step();

        Assert.IsNotNull(serverCast);
        Assert.AreEqual(true, serverCast.GetType().GetProperty("automatic")?.GetValue(serverCast));
        var publicCast = Array.Find(match.TakeEvents(), e => e.kind == "SkillCast");
        Assert.IsNotNull(publicCast);
        Assert.IsNull(publicCast.detail.GetType().GetProperty("automatic"));
        var opponentView = match.State.ViewFor(1).seats[0];
        Assert.AreEqual(SkillBuilds.ActionLabel(SkillBuild.Pyromancer), opponentView.action);
        Assert.AreEqual(opponentView.action, opponentView.selected);
    }
    [Test] public void StepReportsOutcomeWithoutFinishing()
    {
        int ends=0;
        var m=Make(10,(s,e,p,d)=>{if(e=="MatchEnded")ends++;}); Start(m);
        foreach(var s in m.State.seats){s.hp=10;s.x=0;}
        Assert.AreEqual(Outcome.DoubleKO,m.Step());
        Assert.AreEqual(Phase.Fighting,m.State.phase);
        Assert.AreEqual("",m.State.result);
        Assert.AreEqual(0,ends);
    }
    [TestCase(0)]
    [TestCase(1)]
    public void E04_E06_OnlyRequesterPaysAndOpponentCanStillEdit(int p)
    {
        var m=Make();Start(m);
        Assert.AreEqual(2,m.State.seats[p].chances);
        for(int i=0;i<2;i++)
        {
            int phase=m.State.phaseId;
            Assert.IsTrue(m.OpenEdit(p));
            Assert.IsFalse(m.OpenEdit(1-p));
            Assert.IsFalse(m.Current(m.State.matchId,phase));
            Assert.AreEqual(2,m.State.seats[1-p].chances);
            Resume(m);
        }
        Assert.IsFalse(m.OpenEdit(p));
        Assert.IsTrue(m.OpenEdit(1-p));
        Draft(m,p,HitRun);
        Assert.IsTrue(m.Confirm(p,1));
        Assert.IsTrue(m.Confirm(1-p,0));
        Assert.AreEqual(0,m.State.seats[p].chances);
    }
    [Test] public void E07_E08_OwnHitWindowCooldownRangeAndPermissions()
    {
        var m=Make();Start(m,HitRun);
        m.State.seats[0].x=0;m.State.seats[1].x=1.5f;
        m.Step();m.Step();
        Assert.AreEqual("대기",m.State.seats[0].action);
        Assert.AreEqual("후퇴",m.State.seats[1].action);
        var rule=Strategy.Parse(HitRun,m.Builds[1]);
        Assert.AreEqual(Move.BasicAttack,rule.Select(1,1.5,false,out _));
        var onlyAttack=Press.Substring(0,Press.IndexOf("[{",StringComparison.Ordinal))+"[{\"all\":[],\"do\":\"BasicAttack\"}]}";
        m=Make();Draft(m,0,onlyAttack);Draft(m,1,onlyAttack);m.Confirm(0,1);m.Confirm(1,1);m.Step();
        Assert.AreEqual(60,m.State.seats[0].hp);
        Assert.Throws<FormatException>(()=>Strategy.Parse(Press.Replace("Approach","Teleport"),m.Builds[0]));
        Assert.Throws<FormatException>(()=>Strategy.Parse(Press,new FighterBuild{allowed=new[]{"Retreat"}}));
    }
    [Test] public void D2_CatAtTenOfFortyChangesActionAndDistance()
    {
        foreach(string strategy in new[]{Press,Low})
        {
            var m=Make();Start(m,strategy);
            while(m.State.seats[1].hp>10 && m.State.phase==Phase.Fighting)m.Step();
            Assert.AreEqual(10,m.State.seats[1].hp);
            float before=m.State.seats[1].x-m.State.seats[0].x;
            m.Step();
            float after=m.State.seats[1].x-m.State.seats[0].x;
            Assert.AreEqual(strategy==Press?"대기":"후퇴",m.State.seats[1].action);
            Assert.AreEqual(strategy==Press?0:m.Builds[1].moveSpeed/MatchController.Hz,after-before,.0001f);
            TestContext.WriteLine(m.State.seats[1].comparison);
        }
        var rule=Strategy.Parse(Low,new FighterBuild());
        Assert.AreEqual(Move.Approach,rule.Select(18d/60,2,false,out _));
        Assert.AreEqual(Move.Wait,rule.Select(10d/60,3,false,out _));
    }
    [Test] public void D2_RejectInvalidOrLateDraftAndKeepPhaseFrozen()
    {
        var m=Make();string id=m.State.matchId;
        Assert.IsTrue(m.BeginDraft(0,1,"첫 문장"));
        Assert.IsTrue(m.BeginDraft(0,2,"새 문장"));
        Assert.IsFalse(m.EndDraft(id,0,0,1,Press,null));
        Assert.IsTrue(m.EndDraft(id,0,0,2,"{}",null));
        Assert.IsFalse(m.Confirm(0,2));
        Assert.IsFalse(m.State.seats[0].valid);
        Draft(m,0,Press,3);Draft(m,1,Press);m.Confirm(0,3);m.Confirm(1,1);
        m.OpenEdit(1);m.Confirm(0,0);
        var frozen=m.State.seats[0];
        for(int i=0;i<300;i++)m.Step();
        Assert.AreEqual(0,m.State.combatTick);Assert.AreEqual(-3,frozen.x);
        Draft(m,1,HitRun);m.Confirm(1,1);m.Step();Assert.AreEqual(1,m.State.combatTick);
        m.Reset();Assert.IsFalse(m.EndDraft(id,0,0,1,Press,null));
    }
    [TestCase("hpRatio","<","1.2")]
    [TestCase("recentHit",">","true")]
    [TestCase("opponentHP","<","1")]
    [TestCase("distance","==","\"3\"")]
    public void D2_RejectBadConditions(string field,string op,string value)
    {
        var json=Press.Replace("\"distance\",\">\",1.5","\""+field+"\",\""+op+"\","+value);
        Assert.Throws<FormatException>(()=>Strategy.Parse(json,new FighterBuild()));
    }

    [Test] public void EditingCanRestoreValidatedStrategyWhileAnotherResponseIsInFlight()
    {
        var m=Make();Start(m);m.OpenEdit(1);
        Assert.IsTrue(m.BeginDraft(1,1,"후퇴해"));
        Assert.IsTrue(m.RestoreActive(1,2));
        Assert.IsFalse(m.EndDraft(m.State.matchId,m.State.phaseId,1,1,HitRun,null));
        Assert.IsTrue(m.Confirm(1,2));
        Assert.AreEqual(1,m.State.seats[1].chances);
    }

    [TestCase("01")]
    [TestCase("+1")]
    [TestCase(".1")]
    public void RejectNonJsonNumbers(string value)
    {
        Assert.Throws<FormatException>(()=>Strategy.Parse(Press.Replace("1.5",value),new FighterBuild()));
    }

    const string Wait = "{\"version\":1,\"rules\":[{\"all\":[],\"do\":\"Wait\"}]}";

    [TestCase("StrafeLeft",-1)]
    [TestCase("StrafeRight",1)]
    public void SideStepOrbitsStationaryOpponent(string move,int firstZ)
    {
        var m=Make();
        Draft(m,0,Wait); Draft(m,1,Wait.Replace("Wait",move));
        m.Confirm(0,1); m.Confirm(1,1);
        var cat=m.State.seats[1]; m.State.seats[0].x=0; cat.x=2;
        m.Step();
        Assert.AreEqual(firstZ,Math.Sign(cat.z));
        for(int i=0;i<200;i++)
        {
            m.Step();
            Assert.AreEqual(2,Math.Sqrt(cat.x*cat.x+cat.z*cat.z),.0001);
        }
        Assert.AreEqual(60,m.State.seats[0].hp);
    }

    [TestCase("StrafeLeft",true)]
    [TestCase("StrafeRight",false)]
    public void BothStrafersResolveFromOneSnapshot(string second,bool turn)
    {
        var m=Make();
        Draft(m,0,Wait.Replace("Wait","StrafeLeft")); Draft(m,1,Wait.Replace("Wait",second));
        m.Confirm(0,1); m.Confirm(1,1);
        var a=m.State.seats[0]; var b=m.State.seats[1]; a.x=-1;b.x=1;
        for(int i=0;i<50;i++) m.Step();
        Assert.AreEqual(2,Math.Sqrt(Math.Pow(b.x-a.x,2)+Math.Pow(b.z-a.z,2)),.0001);
        Assert.AreEqual(turn ? -a.z : a.z,b.z,.0001);
    }

    [Test] public void AttackWhenReadyAndCircleThroughoutCooldown()
    {
        var m=Make();
        string rules=Wait.Replace("\"rules\":[","\"rules\":[{\"all\":[[\"attackReady\",\"==\",true],[\"distance\",\"<=\",1.5]],\"do\":\"BasicAttack\"},").Replace("\"do\":\"Wait\"","\"do\":\"StrafeRight\"");
        Draft(m,0,Wait); Draft(m,1,rules); m.Confirm(0,1); m.Confirm(1,1);
        var a=m.State.seats[0]; var b=m.State.seats[1]; a.x=0;b.x=1.5f;
        m.Step(); Assert.AreEqual(50,a.hp);
        for(int i=1;i<50;i++) { m.Step(); Assert.AreEqual("오른쪽 측면 이동",b.action); }
        m.Step(); Assert.AreEqual(40,a.hp);
        var locked=new FighterBuild { allowed=new[]{"Approach","BasicAttack"} };
        Assert.IsFalse(Strategy.AvailableActions(locked).ContainsKey("StrafeRight"));
        Assert.Throws<FormatException>(()=>Strategy.Parse(rules,locked));
    }

    [Test] public void SideStepStaysInsideCourtEvenFromCoincidentRoots()
    {
        var m=Make();
        Draft(m,0,Wait); Draft(m,1,Wait.Replace("Wait","StrafeRight")); m.Confirm(0,1); m.Confirm(1,1);
        var a=m.State.seats[0]; var b=m.State.seats[1]; a.x=b.x=6; a.z=b.z=4;
        for(int i=0;i<100;i++) { m.Step(); Assert.That(b.x,Is.InRange(-6f,6f)); Assert.That(b.z,Is.InRange(-4f,4f)); }
    }

    [Test] public void RetreatRunsAlongWallAndTurnsAtTheCorner()
    {
        var m=Make();
        Draft(m,0,Wait); Draft(m,1,Wait.Replace("Wait","Retreat"));
        m.Confirm(0,1); m.Confirm(1,1);
        var cat=m.State.seats[1];
        cat.x=6;
        float step=m.Builds[1].moveSpeed/MatchController.Hz;
        for(int i=0;i<Math.Ceiling(5.5/step);i++)
        {
            float dx=cat.x, dz=cat.z;
            m.Step();
            double moved=Math.Sqrt(Math.Pow(cat.x-dx,2)+Math.Pow(cat.z-dz,2));
            Assert.That(moved,Is.InRange(.0001d,step+.00001d));
            Assert.That(cat.x,Is.InRange(-6f,6f));
            Assert.That(cat.z,Is.InRange(-4f,4f));
        }
        Assert.AreEqual(4f,cat.z,.0001f); // wall clamp accumulates float error (3.99999738)
        Assert.Less(cat.x,5);
    }

    [TestCase(1.5f,"후퇴")]
    [TestCase(3f,"대기")]
    [TestCase(5f,"접근")]
    public void HoldDistanceSettlesFromEitherSide(float startDistance,string firstAction)
    {
        var m=Make();
        const string hold = "{\"version\":1,\"rules\":[{\"all\":[[\"distance\",\"<\",2.9]],\"do\":\"Retreat\"},{\"all\":[[\"distance\",\">\",3.1]],\"do\":\"Approach\"},{\"all\":[],\"do\":\"Wait\"}]}";
        Draft(m,0,Wait); Draft(m,1,hold); m.Confirm(0,1); m.Confirm(1,1);
        m.State.seats[0].x=0; var cat=m.State.seats[1]; cat.x=startDistance;
        m.Step(); Assert.AreEqual(firstAction,cat.action);
        for(int i=0;i<100;i++) m.Step();
        Assert.That(cat.x,Is.InRange(2.8999f,3.1001f)); Assert.AreEqual("대기",cat.action);
    }

    [Test] public void InterpretLimitKeepsLastValidDraftAndResetsEachPhase()
    {
        var m=Make();int n=MatchController.InterpretsPerPhase;
        for(int r=1;r<=n;r++) Assert.IsTrue(m.BeginDraft(0,r,"문장"+r));
        Assert.IsTrue(m.EndDraft(m.State.matchId,m.State.phaseId,0,n,Press,null));
        Assert.IsFalse(m.BeginDraft(0,n+1,"한 번 더"));
        var s=m.State.seats[0];
        Assert.AreEqual(n+1,s.revision);Assert.IsTrue(s.valid);Assert.IsFalse(s.pending);
        Assert.AreEqual("문장"+n,s.text);Assert.IsNotEmpty(s.error);
        Assert.IsTrue(m.Confirm(0,n+1));
        Draft(m,1,Press);Assert.IsTrue(m.Confirm(1,1));
        Assert.IsTrue(m.OpenEdit(1));
        Assert.AreEqual(0,m.State.seats[0].interprets);
        Assert.IsTrue(m.BeginDraft(0,1,"새 단계"));
    }

    [Test] public void RefusalWhileInterpretingStopsWaiting()
    {
        var m=Make();int n=MatchController.InterpretsPerPhase;
        for(int r=1;r<=n;r++) Assert.IsTrue(m.BeginDraft(0,r,"문장"));
        Assert.IsFalse(m.BeginDraft(0,n+1,"초과"));
        Assert.IsFalse(m.State.seats[0].pending);
        Assert.IsFalse(m.EndDraft(m.State.matchId,m.State.phaseId,0,n,Press,null));
    }
}
