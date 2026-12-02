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

    static (string json, string error, int callbacks) Interpret(string text, FakeChoices client, Func<bool> cancelled = null)
    {
        string json = null, error = null;
        int callbacks = 0;
        var stack = new Stack<IEnumerator>();
        stack.Push(StrategyCompiler.Interpret(text, new FighterBuild(), (j,e) => { json = j; error = e; callbacks++; }, cancelled, client));
        while (stack.Count > 0)
        {
            var top = stack.Peek();
            if (!top.MoveNext()) stack.Pop();
            else if (top.Current is IEnumerator nested) stack.Push(nested);
        }
        return (json, error, callbacks);
    }

    [TestCase("두 번 맞히면 후퇴", "hitsDealt", "ApproachStrike")]
    [TestCase("두 번 맞으면 후퇴", "hitsTaken", "Wait")]
    public void CountAndSubjectArePreserved(string text, string sensor, string normal)
    {
        var client = new FakeChoices(q =>
        {
            var choices = (JObject)q["enterGuard"]["criteria"];
            var threshold = choices.Properties().Single(p => p.Name.StartsWith(sensor + "_") && p.Value.ToString().Contains("두 번"));
            return new JObject { ["shape"] = Choice("sequence"), ["normal"] = Choice(normal), ["changed"] = Choice("Retreat"),
                ["enterGuard"] = Choice(threshold.Name), ["enterComparison"] = Choice("ge") };
        }, q => new JObject { ["coverage"] = Choice("ok") });
        var result = Interpret(text, client);
        Assert.IsNull(result.error);
        var stages = JObject.Parse(result.json)["stages"];
        var guard = stages[0]["next"][0]["all"][0];
        Assert.AreEqual(sensor, (string)guard[0]);
        Assert.AreEqual(">=", (string)guard[1]);
        Assert.AreEqual(2, (double)guard[2]);
        Assert.AreEqual("Retreat", (string)stages[1]["rules"][0]["do"]);
        Assert.AreEqual(2, client.deadlines.Count);
        Assert.AreEqual(client.deadlines[0], client.deadlines[1]);
    }

    [TestCase("Teleport", 1)]
    [TestCase("Wait", .2)]
    public void UnofferedOrUncertainActionCannotBeConfirmed(string action, double confidence)
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice(action, confidence) });
        var result = Interpret("기다려", client);
        Assert.IsNull(result.json);
        StringAssert.Contains("기다려", result.error);
        Assert.AreEqual(1, result.callbacks);
    }

    [Test] public void MissingClauseInReviewRejectsEntireDraft()
    {
        var client = new FakeChoices(q => new JObject { ["shape"] = Choice("single"), ["normal"] = Choice("Wait") },
            q => new JObject { ["coverage"] = Choice("part1") });
        var result = Interpret("기다려, 그리고 순간이동해", client);
        Assert.IsNull(result.json);
        StringAssert.Contains("그리고 순간이동해", result.error);
    }

    [Test] public void LateAnswerAfterCancellationCannotPublishADraft()
    {
        bool cancel = false;
        var client = new FakeChoices(q => { cancel = true; return new JObject(); });
        var result = Interpret("기다려", client, () => cancel);
        Assert.AreEqual(0, result.callbacks);
        Assert.AreEqual(1, client.deadlines.Count);
    }
}
