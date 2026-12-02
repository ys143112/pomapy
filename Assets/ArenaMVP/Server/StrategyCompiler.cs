using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Pomapy
{
    public static class StrategyCompiler
    {
        public const float DeadlineSeconds = 60f;
        public static string Model => GeminiStrategyClient.Model;
        internal const string DodgeAndReturnPlan = @"{
    ""version"": 2,
    ""global"": [],
    ""stages"": [
        {""name"": ""창을 기다림"", ""next"": [{""all"": [[""frostOnCourse"", ""=="", true]], ""to"": ""창 회피""}],
         ""rules"": [{""all"": [], ""do"": ""Wait""}]},
        {""name"": ""창 회피"", ""remember"": true,
         ""next"": [{""all"": [[""incomingFrost"", ""=="", false]], ""to"": ""직전 자리로 복귀""}],
         ""rules"": [{""all"": [], ""do"": ""EvadeProjectile""}]},
        {""name"": ""직전 자리로 복귀"",
         ""next"": [{""all"": [[""waypointReached"", ""=="", true], [""incomingFrost"", ""=="", false]], ""to"": ""창을 기다림""}],
         ""rules"": [{""all"": [[""frostOnCourse"", ""=="", true]], ""do"": ""EvadeProjectile""},
                     {""all"": [[""incomingFrost"", ""=="", true]], ""do"": ""Wait""},
                     {""all"": [], ""do"": {""goTo"": ""SavedPosition""}}]}
    ]
}";

        public static IEnumerator Interpret(string sentence, FighterBuild build, Action<string,string> finish, Func<bool> cancelled = null)
            => Interpret(sentence, build, finish, cancelled, new GeminiStrategyClient(Model));

        public static IEnumerator Interpret(string sentence, FighterBuild build, Action<string,string> finish, Func<bool> cancelled,
            IStrategyChoiceClient client, bool useLocalOrders = true)
        {
            cancelled ??= () => false;
            if (cancelled()) yield break;
            string normalized = LocalStrategyOrders.Normalize(sentence);
            Strategy localPlan;
            try { localPlan = useLocalOrders ? LocalStrategyOrders.TryCompile(normalized, build) : null; }
            catch (FormatException ex) { finish(null, ex.Message); yield break; }
            if (localPlan != null) { finish(localPlan.Json, null); yield break; }
            float deadline = Time.realtimeSinceStartup + DeadlineSeconds;
            StrategyPlanChoices choices;
            try { choices = new StrategyPlanChoices(sentence, build); }
            catch (FormatException ex) { finish(null, ex.Message); yield break; }
            var state = new JObject { ["작전 원문"] = sentence, ["내 빌드"] = SkillBuilds.Name(build.skill),
                ["빌드 효과"] = SkillBuilds.Description(build.skill), ["내 기본 공격 거리(m)"] = build.range };
            JObject answers = null;
            string error = null;
            void Receive(JObject data, string message) { answers = data; error = message; }
            yield return client.Ask(state, choices.Questions, deadline, cancelled, Receive);
            if (cancelled()) yield break;
            if (error != null) { finish(null, error); yield break; }
            if (answers == null) { finish(null, "모델이 작전 판단을 반환하지 않았습니다."); yield break; }
            Strategy plan;
            try { plan = choices.Compile(answers); }
            catch (FormatException ex) { finish(null, $"“{choices.Excerpt(answers)}” · {ex.Message}"); yield break; }
            if (GeminiStrategyClient.Read(answers, choices.Questions, "shape") == "single" &&
                GeminiStrategyClient.Read(answers, choices.Questions, "normalPriority") == "None" &&
                GeminiStrategyClient.Read(answers, choices.Questions, "normalRoute") == "direct" &&
                LocalStrategyOrders.MatchesSimpleChoice(normalized, GeminiStrategyClient.Read(answers, choices.Questions, "normal")))
            {
                finish(plan.Json, null);
                yield break;
            }

            var review = choices.ReviewQuestions();
            state["서버 실행 미리보기"] = plan.Preview;
            answers = null;
            yield return client.Ask(state, review, deadline, cancelled, Receive);
            if (cancelled()) yield break;
            if (error != null) { finish(null, error); yield break; }
            if (answers == null) { finish(null, "모델이 작전 검토 결과를 반환하지 않았습니다."); yield break; }
            string coverage;
            try { coverage = GeminiStrategyClient.Read(answers, review, "coverage"); }
            catch (FormatException ex) { finish(null, $"“{sentence}” · {ex.Message}"); yield break; }
            if (coverage != "ok")
            {
                string clause = (string)review["coverage"]["criteria"][coverage];
                finish(null, $"“{clause}” · 이 지시가 실행 미리보기에 반영됐는지 확인하지 못했습니다. 언제 어떤 행동을 할지 적어 주세요.");
                yield break;
            }
            finish(plan.Json, null);
        }
    }
}
