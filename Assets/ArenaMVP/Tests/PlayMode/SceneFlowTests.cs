#if UNITY_EDITOR
using System;
using System.Collections;
using NUnit.Framework;
using Pomapy;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

public class SceneFlowTests
{
    const string Press = @"{""version"":2,""global"":[],""stages"":[{""name"":""교전"",""next"":[],""rules"":[{""all"":[],""do"":""Approach"",""strike"":true}]}]}";
    const string Screen = "Canvas/HUD/Screen/";
    static IEnumerator Compile(string text,FighterBuild build,Action<string,string> done,Func<bool> cancelled)
    {
        yield return null;
        done(Press,null);
    }
    static void Click(string path)
    {
        var button=GameObject.Find(Screen+path).GetComponent<Button>();
        Assert.IsTrue(button.interactable,path);
        button.onClick.Invoke();
    }
    static IEnumerator Until(Func<bool> condition, float seconds = 12)
    {
        float timeout=Time.realtimeSinceStartup+seconds;
        while(!condition() && Time.realtimeSinceStartup<timeout) yield return null;
        Assert.IsTrue(condition(),"화면 전환 시간 초과");
        yield return null;
    }

    [UnityTest]
    public IEnumerator P01_P03_ConfirmPauseResumeFinishAndRestartTwice()
    {
        yield return SceneManager.LoadSceneAsync("Arena_MVP");
        yield return null;
        var root=UnityEngine.Object.FindFirstObjectByType<MatchRoot>();
        root.editorCompiler=Compile;
        for(int round=0;round<2;round++)
        {
            string first=root.State.matchId;
            Click("Animals A/동물 확정");
            Click("Animals B/동물 확정");
            yield return Until(()=>root.State.phase==Phase.InitialInput);
            foreach(var id in new[]{"A","B"})
            {
                var field=GameObject.Find(Screen+"Editor "+id+"/Sentence").GetComponent<InputField>();
                field.text="붙어서 공격해";
                yield return null;
                yield return null;
                Click("Editor "+id+"/해석하기");
                int p=id=="A"?0:1;
                yield return Until(()=>root.State.seats[p].valid);
                Click("Editor "+id+"/검증된 전략 확정");
                if(p==0) { yield return null; Assert.AreEqual(0,root.State.combatTick); }
            }
            yield return Until(()=>root.State.seats[1].hp < root.State.seats[1].maxHp);
            var visual = root.view.fighters[0].Find("Visual");
            Assert.Greater(visual.localPosition.magnitude, .01f, "적중한 캐릭터에 돌진 동작이 보여야 합니다.");
            var damage = GameObject.Find(Screen+"Damage B").GetComponent<Text>();
            Assert.IsTrue(damage.enabled);
            Assert.AreEqual("−" + root.State.seats[1].lastDamageTaken, damage.text);
            Click("Strategy B/기회 사용");
            yield return null;yield return null;
            Assert.AreEqual(1,root.State.seats[1].chances);
            int tick=root.State.combatTick;
            var seat=root.State.seats[0];
            int hp=seat.hp, next=seat.nextAttack, recent=seat.recentUntil;
            float x=seat.x;
            var pausedPose = visual.localPosition;
            Click("Editor A/검증된 전략 확정");
            yield return new WaitForSecondsRealtime(3);
            Assert.AreEqual(tick,root.State.combatTick);Assert.AreEqual(x,seat.x);
            Assert.AreEqual(hp,seat.hp);Assert.AreEqual(next,seat.nextAttack);Assert.AreEqual(recent,seat.recentUntil);
            Assert.AreEqual(pausedPose, visual.localPosition);
            Click("Editor B/검증된 전략 확정");
            yield return Until(()=>root.State.combatTick>tick);
            Assert.Less(root.State.combatTick-tick,15);
            yield return Until(()=>root.State.phase==Phase.Finished, MatchController.Limit / MatchController.Hz + 2);
            Click("Result/새 전략으로 다시 경기");
            yield return null;yield return null;
            Assert.AreNotEqual(first,root.State.matchId);
            Assert.AreEqual(0,root.State.combatTick);
            Assert.AreEqual(2,root.State.seats[1].chances);
        }
    }
}
#endif
