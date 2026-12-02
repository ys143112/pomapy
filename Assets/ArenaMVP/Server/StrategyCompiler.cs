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

        public static IEnumerator Interpret(string sentence, FighterBuild build, Action<string,string> finish, Func<bool> cancelled, IStrategyChoiceClient client)
        {
            cancelled ??= () => false;
            if (cancelled()) yield break;
            float deadline = Time.realtimeSinceStartup + DeadlineSeconds;
            StrategyPlanChoices choices;
            try { choices = new StrategyPlanChoices(sentence, build); }
            catch (FormatException ex) { finish(null, ex.Message); yield break; }
            var state = new JObject { ["작전 원문"] = sentence, ["내 빌드"] = SkillBuilds.Name(build.skill),
                ["빌드 효과"] = SkillBuilds.Description(build.skill), ["내 기본 공격 거리(m)"] = build.range,
                ["내가 할 수 있는 기본 행동"] = JObject.FromObject(Strategy.AvailableActions(build)) };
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
                finish(null, $"“{clause}” · 실행할 행동이 이 구절과 다릅니다. 조건과 행동을 나눠 적어 주세요.");
                yield break;
            }
            finish(plan.Json, null);
        }
    }
}
