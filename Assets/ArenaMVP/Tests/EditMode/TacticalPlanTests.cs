using NUnit.Framework;
using Pomapy;
using System;
using UnityEngine;

public class TacticalPlanTests
{
    const string Wait = "{'version':1,'rules':[{'all':[],'do':'Wait'}]}";
    const string Attack = "{'version':1,'rules':[{'all':[],'do':'BasicAttack'}]}";
    const string BothHits = @"{'version':2,'global':[{'all':[['hpRatio','<=',0.25]],'to':'비상'}],'stages':[
        {'name':'교전','next':[{'all':[['hitsDealt','>=',2]],'to':'후퇴'}],'rules':[{'all':[],'do':'Wait','strike':true}]},
        {'name':'후퇴','next':[{'all':[['stageSeconds','>=',2]],'to':'교전'}],'rules':[{'all':[],'do':'Retreat'}]},
        {'name':'비상','next':[],'rules':[{'all':[],'do':'Retreat'}]}]}";
    static string Single(string action, bool strike=false) => "{'version':2,'global':[],'stages':[{'name':'기본','next':[],'rules':[{'all':[],'do':" + action + (strike ? ",'strike':true" : "") + "}]}]}";
    static string Json(string fixture) => fixture.Replace("'", "\"");
    static void Draft(MatchController m,int p,string fixture)
    {
        Assert.IsTrue(m.BeginDraft(p,1,"전술 검증"));
        Assert.IsTrue(m.EndDraft(m.State.matchId,m.State.phaseId,p,1,Json(fixture),null));
        Assert.IsTrue(m.State.seats[p].valid,m.State.seats[p].error);
    }
    static MatchController Start(string a,string b,float distance=1.5f)
    {
        var m = new MatchController(new FighterBuild(),new FighterBuild { maxHp=40 });
        Draft(m,0,a);
        Draft(m,1,b);
        Assert.IsTrue(m.Confirm(0,1));
        Assert.IsTrue(m.Confirm(1,1));
        m.State.seats[0].x = 0;
        m.State.seats[1].x = distance;
        return m;
    }

    [TestCase(1.60f, 1.55f, 60)]
    [TestCase(1.50f, 1.50f, 50)]
    public void EachFighterUsesItsOwnBasicAttackRange(float startDistance, float expectedDistance, int expectedAttackerHp)
    {
        var match = new MatchController(new FighterBuild { range = 1.55f }, new FighterBuild { range = 1.50f });
        Draft(match, 0, Single("'Approach'", strike: true));
        Draft(match, 1, Single("{'action':'BasicAttack','onOutOfRange':'Wait','onCooldown':'Wait'}"));
        Assert.IsTrue(match.Confirm(0, 1));
        Assert.IsTrue(match.Confirm(1, 1));
        var attacker = match.State.seats[0];
        var defender = match.State.seats[1];
        attacker.x = 0;
        defender.x = startDistance;

        for (int i = 0; i < 5; i++) match.Step();

        Assert.AreEqual(50, defender.hp);
        Assert.AreEqual(expectedAttackerHp, attacker.hp);
        Assert.That(defender.x - attacker.x, Is.EqualTo(expectedDistance).Within(.001f));
        var playerView = match.State.ViewFor(0);
        Assert.AreEqual(1.55f, playerView.seats[0].meleeRange);
        Assert.AreEqual(1.50f, playerView.seats[1].meleeRange);
    }

    [TestCase(2.95f, 2.95f)]
    [TestCase(2.8f, 3f)]
    [TestCase(3.2f, 3f)]
    public void RequestedDistanceUsesMovementToleranceAndCorrectsTowardTarget(float start, float expected)
    {
        var match = Start(Single("{'targetDistance':3}"), Wait, start);
        StringAssert.Contains("3m 유지", match.State.seats[0].preview);
        for (int i = 0; i < 20; i++) match.Step();
        Assert.That(match.State.seats[1].x - match.State.seats[0].x, Is.EqualTo(expected).Within(.002f));
    }

    [TestCase(0)]
    [TestCase(1)]
    public void PursuerAndRunnerUseTheirOwnMovementSpeed(int pursuer)
    {
        var dog = UnityEditor.AssetDatabase.LoadAssetAtPath<FighterDefinition>("Assets/ArenaMVP/Data/Characters/Dog.asset").build;
        var cat = UnityEditor.AssetDatabase.LoadAssetAtPath<FighterDefinition>("Assets/ArenaMVP/Data/Characters/Cat.asset").build;
        var match = new MatchController(dog,cat);
        int runner = 1 - pursuer;
        Draft(match,runner,Single("'Retreat'"));
        Draft(match,pursuer,Single("'Approach'",strike:true));
        Assert.IsTrue(match.Confirm(0,1));
        Assert.IsTrue(match.Confirm(1,1));
        match.Step();
        Assert.AreEqual(match.Builds[runner].moveSpeed / MatchController.Hz, match.State.seats[runner].travelled, .0001f);
        Assert.AreEqual(match.Builds[pursuer].moveSpeed / MatchController.Hz, match.State.seats[pursuer].travelled, .0001f);
    }

    [TestCase("hitsDealt","후퇴")]
    [TestCase("hitsTaken","교전")]
    public void OnlyConfirmedHitsFromTheSpecifiedActorCount(string sensor,string expected)
    {
        var m = Start(BothHits.Replace("hitsDealt",sensor),Wait);
        for (int i=0;i<51;i++) m.Step();
        Assert.AreEqual(20,m.State.seats[1].hp);
        Assert.AreEqual("교전",m.State.seats[0].stage);
        m.Step();
        Assert.AreEqual(expected,m.State.seats[0].stage);
    }
    [Test] public void TakingTwoHitsTriggersEvenWithoutAttacking()
    {
        var m = Start(BothHits.Replace("hitsDealt","hitsTaken").Replace("'strike':true","'strike':false"),Attack);
        for (int i=0;i<52;i++) m.Step();
        Assert.AreEqual(40,m.State.seats[0].hp);
        Assert.AreEqual(40,m.State.seats[1].hp);
        Assert.AreEqual("후퇴",m.State.seats[0].stage);
    }
    [Test] public void RetainingKeepsStageCountersAndPausesItsTimer()
    {
        var m = Start(BothHits,Wait);
        m.Step();
        Assert.IsTrue(m.OpenEdit(0));
        Assert.IsTrue(m.RestoreActive(0,1));
        Assert.IsTrue(m.Confirm(0,1));
        Assert.IsTrue(m.Confirm(1,0));
        for (int i=1;i<52;i++) m.Step();
        Assert.AreEqual("후퇴",m.State.seats[0].stage);
        Assert.IsTrue(m.OpenEdit(1));
        for (int i=0;i<200;i++) m.Step();
        Assert.AreEqual(52,m.State.combatTick);
        Assert.IsTrue(m.Confirm(0,0));
        Assert.IsTrue(m.Confirm(1,0));
        while (m.State.combatTick < 151) m.Step();
        Assert.AreEqual("후퇴",m.State.seats[0].stage);
        m.Step();
        Assert.AreEqual("교전",m.State.seats[0].stage);
        m.Step();
        Assert.AreEqual("교전",m.State.seats[0].stage);
    }
    [Test] public void ReplacingResetsLocalCountsAndPreservesCombatCooldown()
    {
        var m = Start(BothHits,Wait);
        m.Step();
        Assert.IsTrue(m.OpenEdit(0));
        Draft(m,0,BothHits);
        Assert.IsTrue(m.Confirm(0,1));
        Assert.IsTrue(m.Confirm(1,0));
        while (m.State.combatTick < 52) m.Step();
        Assert.AreEqual("교전",m.State.seats[0].stage);
        Assert.AreEqual(20,m.State.seats[1].hp);
    }
    [Test] public void GlobalAtExactlyTenOutOfFortySuppressesAttack()
    {
        var m = Start(Wait,BothHits);
        m.State.seats[1].hp=10;
        m.Step();
        Assert.AreEqual("비상",m.State.seats[1].stage);
        Assert.AreEqual("후퇴",m.State.seats[1].action);
        Assert.AreEqual(60,m.State.seats[0].hp);
    }
    [TestCase(4.5f,"left",1)]
    [TestCase(1.6f,"right",-1)]
    public void RadiusAndOrbitChangeTogether(float distance,string orbit,int direction)
    {
        var m = Start(Single("{'min':2.9,'max':3.1,'orbit':'"+orbit+"'}"),Wait,distance);
        var a=m.State.seats[0]; var b=m.State.seats[1];
        // Keep the orbit away from walls.
        a.x=-distance; b.x=0;
        m.Step();
        Assert.AreEqual(Math.Sign(distance-3),Math.Sign(a.x+distance));
        Assert.AreEqual(direction,Math.Sign(a.z));
        for(int i=0;i<150;i++) m.Step();
        Assert.That(Vector2.Distance(new Vector2(a.x,a.z),Vector2.zero),Is.InRange(2.899f,3.101f));
        Assert.AreEqual(40,b.hp);
    }

    [Test] public void ConditionalRetreatStopsAtTargetAndNeverClosesIn()
    {
        string plan = Single("'Wait'").Replace("'rules':[", "'rules':[{'all':[['hpRatio','<',0.3]],'do':{'retreatTo':3}},");
        var match = Start(plan, Wait, 2.98f);
        var a = match.State.seats[0];
        var b = match.State.seats[1];
        a.hp = 18;
        match.Step();
        Assert.AreEqual(Move.Wait, a.actualMove);
        a.hp = 17;
        match.Step();
        Assert.AreEqual(Move.Retreat, a.actualMove);
        Assert.AreEqual(3f, b.x - a.x, .0002f);
        match.Step();
        Assert.AreEqual(Move.Wait, a.actualMove);
        b.x = 4f;
        match.Step();
        Assert.AreEqual(Move.Wait, a.actualMove);
    }

    [TestCase(2.975f)]
    [TestCase(3.025f)]
    public void TwoFightersShareTheCorrectionTowardTheSameDistance(float start)
    {
        string plan = Single("{'min':3,'max':3}");
        var match = Start(plan, plan, start);
        var a = match.State.seats[0];
        var b = match.State.seats[1];
        match.Step();
        Assert.AreEqual(3f, b.x - a.x, .0002f);
        for (int i = 0; i < 10; i++)
        {
            match.Step();
            Assert.AreEqual(Move.Wait, a.actualMove);
            Assert.AreEqual(Move.Wait, b.actualMove);
        }
    }

    [Test] public void SmallOrbitDriftDoesNotRestartTheOtherFightersDistanceCorrection()
    {
        const float distance = 2.895f;
        var match = Start(Single("{'min':2.9,'max':3.1,'orbit':'left'}"), Single("{'min':2.9,'max':3.1}"), distance);
        var a = match.State.seats[0];
        var b = match.State.seats[1];
        a.x = -distance;
        b.x = 0;
        for (int i = 0; i < 120; i++) match.Step();
        Assert.AreEqual(0f, b.travelled, .0001f);
        Assert.AreEqual(Move.StrafeLeft, a.actualMove);
    }
    [TestCase(false,30)]
    [TestCase(true,40)]
    public void PublicWindupCanBeDodged(bool dodge,int expectedHP)
    {
        string defense=Single("'Wait'").Replace("'rules':[","'rules':[{'all':[['enemyWindingUp','==',true]],'do':'StrafeLeft'},");
        var m=Start(Single("'AimedStrike'"),dodge?defense:Wait);
        m.Step();
        Assert.AreEqual(40,m.State.seats[1].hp);
        Assert.AreEqual(15,m.State.seats[0].windupUntil);
        for(int i=0;i<15;i++) m.Step();
        Assert.AreEqual(expectedHP,m.State.seats[1].hp);
        Assert.AreEqual(dodge, m.State.seats[0].lastMiss==15);
    }
    [Test] public void TimeBoundarySwitchesAtThreeSeconds()
    {
        var m=Start(BothHits.Replace("'hitsDealt','>=',2","'combatSeconds','>=',3").Replace("'strike':true","'strike':false"),Wait);
        for(int i=0;i<150;i++) m.Step();
        Assert.AreEqual("교전",m.State.seats[0].stage);
        m.Step();
        Assert.AreEqual("후퇴",m.State.seats[0].stage);
    }
    [TestCase("'to':'후퇴'","'to':'없는 단계'")]
    [TestCase("'hitsDealt','>=',2","'hitsDealt','>=',1.5")]
    [TestCase("'hpRatio','<=',0.25","'hiddenIntent','==',true")]
    [TestCase("'strike':true","'strike':'yes'")]
    public void InvalidPlansRejectedBeforeConfirmation(string before,string after) =>
        Assert.Throws<FormatException>(()=>Strategy.Parse(Json(BothHits.Replace(before,after)),new FighterBuild()));
    [Test] public void DistanceOnlyHoldsInsideBandWithoutLateralDrift()
    {
        var m = Start(Single("{'min':2.9,'max':3.1}"),Wait,3);
        m.Step();
        Assert.AreEqual("대기",m.State.seats[0].action);
        Assert.AreEqual(0,m.State.seats[0].z);
    }
    [Test] public void PursuitObservationComesFromOpponentMovement()
    {
        string response = Single("'Approach'").Replace("'rules':[","'rules':[{'all':[['enemyClosing','==',true]],'do':'Retreat'},");
        var m = Start(response,Wait,4);
        m.Step(); m.Step();
        Assert.AreEqual("접근",m.State.seats[0].action);
        m = Start(response,Single("'Approach'"),4);
        m.Step(); m.Step();
        Assert.AreEqual("후퇴",m.State.seats[0].action);
    }
    [Test] public void CannotSynthesizeUnownedMovement()
    {
        var build = new FighterBuild { allowed=new[]{"Retreat"} };
        Assert.Throws<FormatException>(()=>Strategy.Parse(Json(Single("{'min':2,'max':3,'orbit':'left'}")),build));
    }
}
