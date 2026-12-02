using System;
using System.Collections;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pomapy
{
    public interface IJevClient
    {
        IEnumerator Ask(JObject state, JObject questions, float deadline, Func<bool> cancelled, Action<JObject,string> finish);
    }

    internal sealed class JevClient : IJevClient
    {
        internal static string Model => ServerSetting.Read("POMAPY_JEV_MODEL") ?? "jev-latest";

        internal static JObject Choice(string instructions, JObject criteria) =>
            new JObject { ["type"] = "choice", ["instructions"] = instructions, ["criteria"] = criteria };

        readonly string model = Model;
        readonly string key = ServerSetting.Read("TYPESAFE_API_KEY");

        public IEnumerator Ask(JObject state, JObject questions, float deadline,
            Func<bool> cancelled, Action<JObject,string> finish)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                finish(null, "서버의 TYPESAFE_API_KEY 설정이 필요합니다.");
                yield break;
            }
            var body = new JObject { ["model"] = model, ["state"] = state, ["questions"] = questions };
            yield return ModelHttp.Post("https://api.typesafe.ai/v1/systemone", "Authorization", "Bearer " + key,
                body.ToString(Formatting.None), deadline, cancelled, (raw, error) =>
                {
                    if (error != null) { finish(null, error); return; }
                    JObject answers = null;
                    try { answers = JObject.Parse(raw)["answers"] as JObject; }
                    catch (JsonException) { }
                    finish(answers, answers == null ? "Jev 응답에서 작전 판단을 읽지 못했습니다." : null);
                });
        }

        // Ignore speculative questions only when their field is irrelevant to the selected plan.
        internal static string Read(JObject answers, JObject questions, string id)
        {
            var answer = answers[id] as JObject;
            var choice = answer?["choice"];
            var confidence = answer?["confidence"];
            if (answer?["type"]?.Type != JTokenType.String || (string)answer["type"] != "choice" || choice?.Type != JTokenType.String ||
                questions[id]?["criteria"]?[(string)choice] == null ||
                (confidence?.Type != JTokenType.Float && confidence?.Type != JTokenType.Integer))
                throw new FormatException("Jev가 서버에서 제시한 선택지를 반환하지 않았습니다.");
            double certainty = (double)confidence;
            if (!(certainty >= 0 && certainty <= 1))
                throw new FormatException("Jev 응답의 신뢰도 값을 확인할 수 없습니다.");
            if (certainty < 0.65)
                throw new FormatException("뜻을 하나로 정하기 어렵습니다. 조건과 행동을 나눠 적어 주세요.");
            return (string)choice;
        }
    }
}
