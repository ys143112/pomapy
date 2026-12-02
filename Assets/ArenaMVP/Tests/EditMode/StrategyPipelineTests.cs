using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Pomapy;

// The interpret pipeline (draft → validate → repair → review) with a fake model: no network, no key.
public class StrategyPipelineTests
{
    const string Press = "{\"version\":2,\"global\":[],\"stages\":[{\"name\":\"교전\",\"next\":[],\"rules\":[{\"all\":[],\"do\":\"Approach\",\"strike\":true}]}]}";
    const string PressIntent = "{\"stages\":[{\"name\":\"교전\",\"otherwise\":{\"move\":\"Approach\",\"meleeWhenReady\":true}}]}";
    const string Verified = "{\"verified\":true}";

    sealed class FakeModel : IModelClient
    {
        readonly Queue<(string json, string error)> replies;
        public readonly List<string> systems = new List<string>();
        public FakeModel(params (string, string)[] r) { replies = new Queue<(string, string)>(r); }
        public IEnumerator Generate(string system, string input, float deadline, Func<bool> cancelled, Action<string,string> finish,
            string responseSchema = null)
        {
            systems.Add(system);
            yield return null;
            var (json, error) = replies.Dequeue();
            finish(json, error);
        }
    }

    // Unity runs nested IEnumerators for coroutines; do the same here.
    static void Run(IEnumerator job)
    {
        var stack = new Stack<IEnumerator>();
        stack.Push(job);
        for (int guard = 0; stack.Count > 0; guard++)
        {
            Assert.Less(guard, 1000, "끝나지 않음");
            var top = stack.Peek();
            if (!top.MoveNext()) stack.Pop();
            else if (top.Current is IEnumerator nested) stack.Push(nested);
        }
    }

    static (string json, string error, int calls) Interpret(FakeModel model, Func<bool> cancelled = null)
    {
        string json = null, error = null; int calls = 0;
        Run(StrategyCompiler.Interpret("붙어서 공격해", new FighterBuild(), (j, e) => { json = j; error = e; calls++; }, cancelled, model));
        return (json, error, calls);
    }

    [Test] public void ValidDraftThenVerifiedReturnsDraft()
    {
        var model = new FakeModel((PressIntent, null), (Verified, null));
        var r = Interpret(model);
        Assert.IsNull(r.error);
        Assert.AreEqual(Strategy.Parse(Press, new FighterBuild()).Json, r.json);
        Assert.AreEqual(2, model.systems.Count);
        StringAssert.Contains("검토 단계", model.systems[1]);
    }

    [Test] public void InvalidDraftIsRepairedOnce()
    {
        var model = new FakeModel(("{\"stages\":[]}", null), (PressIntent, null), (Verified, null));
        var r = Interpret(model);
        Assert.IsNull(r.error);
        Assert.AreEqual(3, model.systems.Count);
    }

    [Test] public void SecondInvalidDraftFails()
    {
        var model = new FakeModel(("not json", null), ("{}", null));
        var r = Interpret(model);
        Assert.IsNull(r.json);
        StringAssert.StartsWith("작전 검증 실패", r.error);
    }

    [Test] public void ModelErrorIsReported()
    {
        var r = Interpret(new FakeModel((null, "모델 요청 한도를 넘었습니다.")));
        Assert.AreEqual("모델 요청 한도를 넘었습니다.", r.error);
        Assert.AreEqual(1, r.calls);
    }

    [Test] public void UnsupportedAnswerIsPassedThrough()
    {
        const string unsupported = "{\"unsupported\":\"순간이동은 할 수 없습니다.\"}";
        var r = Interpret(new FakeModel((unsupported, null)));
        Assert.AreEqual(unsupported, r.json);
    }

    [Test] public void CancelledInterpretNeverCallsBack()
    {
        var r = Interpret(new FakeModel((PressIntent, null)), () => true);
        Assert.AreEqual(0, r.calls);
    }
}
