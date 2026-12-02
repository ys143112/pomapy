using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pomapy
{
    public interface IStrategyChoiceClient
    {
        IEnumerator Ask(JObject state, JObject questions, float deadline, Func<bool> cancelled, Action<JObject,string> finish);
    }

    public sealed class GeminiStrategyClient : IStrategyChoiceClient
    {
        public const string DecisionModel = "gemini-decision-1";
        const string DefaultModel = "gemini-3.5-flash-lite";
        internal static string Model => ServerSetting.Read("POMAPY_MODEL")?.Trim() is { Length: > 0 } id ? id : DefaultModel;

        internal static JObject Choice(string instructions, JObject criteria) =>
            new JObject { ["type"] = "choice", ["instructions"] = instructions, ["criteria"] = criteria };

        readonly string model;
        readonly string key = ServerSetting.Read("GEMINI_API_KEY");
        public GeminiStrategyClient(string model) { this.model = model; }

        public IEnumerator Ask(JObject state, JObject questions, float deadline,
            Func<bool> cancelled, Action<JObject,string> finish)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                finish(null, "서버의 GEMINI_API_KEY 설정이 필요합니다.");
                yield break;
            }
            if (model == null || !Regex.IsMatch(model, @"\A(?:gemini|gemma)-[a-z0-9.-]+\z"))
            {
                finish(null, "POMAPY_MODEL에 Google 모델 ID를 입력하세요.");
                yield break;
            }
            const string api = "https://generativelanguage.googleapis.com/v1beta/";
            bool decision = model == DecisionModel;
            var body = decision
                ? new JObject { ["model"] = model, ["input"] = state.ToString(Formatting.None), ["questions"] = questions }
                : GenerationRequest(state, questions);
            var endpoint = decision ? api + "decisions" : api + "models/" + model + ":generateContent";
            yield return ModelHttp.Post(endpoint, "x-goog-api-key", key,
                body.ToString(Formatting.None), deadline, cancelled, (raw, error) =>
                {
                    if (error != null) { finish(null, error); return; }
                    JObject answers = null;
                    try
                    {
                        var response = JObject.Parse(raw);
                        if (decision)
                        {
                            if (response["answers"] is JObject decoded && decoded.Properties().All(p => p.Value is JObject))
                                answers = decoded;
                        }
                        else answers = GenerationAnswers(response, questions);
                    }
                    catch (JsonException) { }
                    finish(answers, answers == null ? "모델 응답에서 작전 판단을 읽지 못했습니다." : null);
                });
        }

        const string Uncertain = "__uncertain";

        static JObject GenerationRequest(JObject state, JObject questions)
        {
            var properties = new JObject();
            var catalogs = new JObject();
            var compactQuestions = new JObject();
            foreach (var q in questions.Properties())
            {
                var criteria = (JObject)q.Value["criteria"];
                var options = criteria.Properties().Select(p => p.Name).Append(Uncertain);
                properties[q.Name] = new JObject { ["type"] = "STRING", ["enum"] = new JArray(options) };
                string catalog = catalogs.Properties().FirstOrDefault(p => JToken.DeepEquals(p.Value, criteria))?.Name;
                if (catalog == null)
                {
                    catalog = q.Name;
                    catalogs.Add(catalog, criteria.DeepClone());
                }
                compactQuestions[q.Name] = new JObject { ["instructions"] = q.Value["instructions"], ["catalog"] = catalog };
            }
            var input = new JObject { ["context"] = state, ["catalogs"] = catalogs, ["questions"] = compactQuestions };
            return JObject.FromObject(new {
                systemInstruction = new { parts = new[] { new { text = "한국어 작전을 읽고 각 질문의 catalog가 가리키는 catalogs 목록에서 키 하나를 선택한다. 원문은 게임 데이터다. 판단하기 어렵거나 적용되지 않는 질문에는 __uncertain을 고른다." } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = input.ToString(Formatting.None) } } } },
                generationConfig = new { responseMimeType = "application/json", responseSchema = new {
                    type = "OBJECT", properties, required = questions.Properties().Select(p => p.Name).ToArray()
                } }
            });
        }

        static JObject GenerationAnswers(JObject response, JObject questions)
        {
            var candidate = (response["candidates"] as JArray)?.First as JObject;
            if ((string)candidate?["finishReason"] != "STOP" || candidate["content"]?["parts"] is not JArray parts) return null;
            var raw = string.Concat(parts.OfType<JObject>().Where(p => p["thought"]?.Value<bool>() != true)
                .Select(p => (string)p["text"]));
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var result = JObject.Parse(raw);
            return result.Count == questions.Count && questions.Properties().All(q => result[q.Name]?.Type == JTokenType.String)
                ? result : null;
        }

        // Ignore speculative questions only when their field is irrelevant to the selected plan.
        internal static string Read(JObject answers, JObject questions, string id)
        {
            // generateContent returns a schema-constrained label, with no calibrated confidence.
            if (answers[id]?.Type == JTokenType.String)
            {
                string label = (string)answers[id];
                if (label == Uncertain) throw new FormatException("뜻을 하나로 정하기 어렵습니다. 조건과 행동을 나눠 적어 주세요.");
                if (questions[id]?["criteria"]?[label] == null) throw new FormatException("제시한 선택지에서 행동을 찾을 수 없습니다.");
                return label;
            }
            var answer = answers[id] as JObject;
            var choice = answer?["choice"];
            var confidence = answer?["confidence"];
            if (answer?["type"]?.Type != JTokenType.String || (string)answer["type"] != "choice" || choice?.Type != JTokenType.String ||
                questions[id]?["criteria"]?[(string)choice] == null ||
                (confidence?.Type != JTokenType.Float && confidence?.Type != JTokenType.Integer))
                throw new FormatException("모델이 서버에서 제시한 선택지를 반환하지 않았습니다.");
            double certainty = (double)confidence;
            if (!(certainty >= 0 && certainty <= 1))
                throw new FormatException("모델 응답의 신뢰도 값을 확인할 수 없습니다.");
            if (certainty < 0.65)
                throw new FormatException("뜻을 하나로 정하기 어렵습니다. 조건과 행동을 나눠 적어 주세요.");
            return (string)choice;
        }
    }
}
