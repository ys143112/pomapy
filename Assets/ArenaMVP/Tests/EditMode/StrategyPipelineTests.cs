using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pomapy;

public class StrategyPipelineTests
{
    sealed class FakeChoices : IStrategyChoiceClient
    {
        readonly Queue<Func<JObject,JObject>> replies;
        public readonly List<float> deadlines = new List<float>();

        public FakeChoices(params Func<JObject,JObject>[] replies) =>
            this.replies = new Queue<Func<JObject,JObject>>(replies);

        public IEnumerator Ask(JObject state, JObject questions, float deadline, Func<bool> cancelled, Action<JObject,string> finish)
        {
            deadlines.Add(deadline);
            yield return null;
            finish(replies.Dequeue()(questions), null);
        }
    }

    static JObject Choice(string value, double confidence = 1) =>
        new JObject { ["type"] = "choice", ["choice"] = value, ["confidence"] = confidence };

    static (string json, string error, int callbacks) Interpret(string text, FakeChoices client, Func<bool> cancelled = null,
        SkillBuild skill = SkillBuild.Basic)
    {
        string json = null, error = null;
        int callbacks = 0;
        var stack = new Stack<IEnumerator>();
        stack.Push(StrategyCompiler.Interpret(text, new FighterBuild { skill = skill }, (j,e) => { json = j; error = e; callbacks++; }, cancelled, client));
        while (stack.Count > 0)
        {
            var top = stack.Peek();
            if (!top.MoveNext()) stack.Pop();
            else if (top.Current is IEnumerator nested) stack.Push(nested);
        }
        return (json, error, callbacks);
    }

    [TestCase("두 번 맞히면 후퇴", "hitsDealt", "Approach", "BasicAttack")]
    [TestCase("두 번 맞으면 후퇴", "hitsTaken", "Wait", "None")]
    public void CountAndSubjectArePreserved(string text, string sensor, string normal, string priority)
    {
        var client = new FakeChoices(q =>
        {
            var choices = (JObject)q["enterGuard"]["criteria"];
            var threshold = choices.Properties().Single(p => p.Name.StartsWith(sensor + "_") && p.Value.ToString().Contains("두 번"));
            return new JObject { ["shape"] = Choice("sequence"), ["normal"] = Choice(normal), ["changed"] = Choice("Retreat"),
                ["normalPriority"] = Choice(priority), ["normalOutside"] = Choice("Default"), ["normalCooldown"] = Choice("Default"),
                ["normalRoute"] = Choice("direct"), ["changedPriority"] = Choice("None"), ["changedRoute"] = Choice("direct"),
                ["enterGuard"] = Choice(threshold.Name), ["enterComparison"] = Choice("ge") };
        }, q => new JObject { ["coverage"] = Choice("ok") });
        var result = Interpret(text, client);
        Assert.IsNull(result.error);
        var stages = JObject.Parse(result.json)["stages"];
        var guard = stages[0]["next"][0]["all"][0];
        Assert.AreEqual(sensor, (string)guard[0]);
        Assert.AreEqual(">=", (string)guard[1]);
        Assert.AreEqual(2, (double)guard[2]);
        Assert.AreEqual(priority == "BasicAttack", (bool?)stages[0]["rules"][0]["strike"] ?? false);
        Assert.AreEqual("Retreat", (string)stages[1]["rules"][0]["do"]);
        Assert.AreEqual(2, client.deadlines.Count);
        Assert.AreEqual(client.deadlines[0], client.deadlines[1]);
    }

    [TestCase("Teleport", 1)]
    [TestCase("Wait", .2)]
    public void UnofferedOrUncertainActionCannotBeConfirmed(string action, double confidence)
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice(action, confidence) });
        var result = Interpret("가만히 있어", client);
        Assert.IsNull(result.json);
        StringAssert.Contains("가만히 있어", result.error);
        Assert.AreEqual(1, result.callbacks);
    }

    [Test] public void MissingClauseInReviewRejectsEntireDraft()
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice("Wait"),
            ["normalPriority"] = Choice("None"), ["normalRoute"] = Choice("direct") },
            q => new JObject { ["coverage"] = Choice("part1") });
        var result = Interpret("기다려, 그리고 순간이동해", client);
        Assert.IsNull(result.json);
        StringAssert.Contains("그리고 순간이동해", result.error);
    }

    [TestCase("공격하지 말고 제자리에서 기다려", "Wait")]
    [TestCase("붙어서 공격해", "Approach")]
    [TestCase("창을 피한 뒤 방금 있던 자리로 돌아와", "EvadeProjectile")]
    public void ExactOrdersNeedNoModel(string text, string action)
    {
        var client = new FakeChoices();
        var result = Interpret(text, client);
        Assert.IsNull(result.error);
        StringAssert.Contains("\"do\":\"" + action + "\"", result.json);
        Assert.IsEmpty(client.deadlines);
    }

    [Test] public void MatchingSimpleOrderNeedsOneModelCall()
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice("Wait"),
            ["normalPriority"] = Choice("None"), ["normalRoute"] = Choice("direct") });
        var result = Interpret("가만히 있어", client);
        Assert.IsNull(result.error);
        Assert.IsNotNull(result.json);
        Assert.AreEqual(1, client.deadlines.Count);
    }

    [TestCase("왼쪽으로 돌면서 서리창을 던져", "StrafeLeft")]
    [TestCase("다가가지 말고 닿으면 서리창 써", "Wait")]
    public void SameSkillComposesWithDifferentMovement(string text, string movement)
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice(movement),
            ["normalPriority"] = Choice("UseSkill"), ["normalAim"] = Choice("Default"), ["normalOutside"] = Choice("Default"),
            ["normalCooldown"] = Choice("Default"), ["normalRoute"] = Choice("direct") },
            q => new JObject { ["coverage"] = Choice("ok") });
        var result = Interpret(text, client, skill: SkillBuild.Frost);
        Assert.IsNull(result.error);
        var action = JObject.Parse(result.json)["stages"][0]["rules"][0]["do"];
        Assert.AreEqual("Enemy", (string)action["target"]);
        Assert.AreEqual("UseSkill", (string)action["action"]);
        Assert.AreEqual(movement, (string)action["onOutOfRange"]);
        Assert.AreEqual(movement, (string)action["onCooldown"]);
        Assert.AreEqual(2, client.deadlines.Count);
    }

    [Test] public void SequenceWithoutEndConditionAsksForIt()
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("needsTransition") });
        var result = Interpret("도망친 뒤 스킬을 써", client, skill: SkillBuild.Frost);
        Assert.IsNull(result.json);
        StringAssert.Contains("언제 끝내고", result.error);
        Assert.AreEqual(1, client.deadlines.Count);
    }

    [Test] public void AimAndCooldownCanOverrideIndependentPartsOfARule()
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice("StrafeLeft"),
            ["normalPriority"] = Choice("UseSkill"), ["normalAim"] = Choice("Between"), ["normalOutside"] = Choice("Default"),
            ["normalCooldown"] = Choice("Retreat"), ["normalRoute"] = Choice("direct") },
            q => new JObject { ["coverage"] = Choice("ok") });
        var result = Interpret("왼쪽으로 돌며 우리 사이에 불장판을 깔아. 재사용 중에는 물러나.", client, skill: SkillBuild.FireField);
        Assert.IsNull(result.error);
        var action = JObject.Parse(result.json)["stages"][0]["rules"][0]["do"];
        Assert.AreEqual("Between", (string)action["target"]);
        Assert.AreEqual("StrafeLeft", (string)action["onOutOfRange"]);
        Assert.AreEqual("Retreat", (string)action["onCooldown"]);
    }

    [TestCase("도망. 스킬 사용", SkillBuild.Frost, "Enemy", "Retreat")]
    [TestCase("도망치면서 스킬을 써", SkillBuild.Knight, "Self", null)]
    public void RetreatAndCastHaveAnExplicitFallback(string text, SkillBuild skill, string target, string outside)
    {
        var client = new FakeChoices();
        var result = Interpret(text, client, skill: skill);
        Assert.IsNull(result.error);
        var row = JObject.Parse(result.json)["stages"][0]["rules"][0];
        Assert.AreEqual("UseSkill", (string)row["do"]["action"]);
        Assert.AreEqual(target, (string)row["do"]["target"]);
        Assert.AreEqual("Retreat", (string)row["do"]["onCooldown"]);
        Assert.AreEqual(outside, (string)row["do"]["onOutOfRange"]);
        Assert.IsNull(row["strike"]);
        Assert.IsEmpty(client.deadlines);
    }

    [Test] public void RetreatAndCastRejectsABuildWithoutAnActiveSkill()
    {
        var client = new FakeChoices();
        var result = Interpret("도망. 스킬 사용", client);
        Assert.IsNull(result.json);
        StringAssert.Contains("직접 사용할 수 있는 스킬이 없습니다", result.error);
        Assert.IsEmpty(client.deadlines);
    }

    [Test] public void LateAnswerAfterCancellationCannotPublishADraft()
    {
        bool cancel = false;
        var client = new FakeChoices(q => { cancel = true; return new JObject(); });
        var result = Interpret("가만히 있어", client, () => cancel);
        Assert.AreEqual(0, result.callbacks);
        Assert.AreEqual(1, client.deadlines.Count);
    }
}
