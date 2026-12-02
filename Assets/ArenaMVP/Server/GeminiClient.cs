using System;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Pomapy
{
    // LLM port: one model call. finish(json, null) on success, finish(null, message) on failure.
    public interface IModelClient
    {
        IEnumerator Generate(string system, string input, float deadline, Func<bool> cancelled, Action<string,string> finish,
            string responseSchema = null);
    }

    // Gemini adapter: API key from ServerSettings (settings file or environment), 429/5xx retries, abort on cancel.
    public sealed class GeminiClient : IModelClient
    {
        public static string Model => ServerSettings.Get("POMAPY_MODEL") ?? "gemini-3.5-flash-lite";
        public const int AttemptsPerCall = 3;

        // Seconds to wait before retrying a failed call, or -1 when retrying will not help.
        public static float RetryDelay(long code, string retryAfter, string body, int attempt)
        {
            if (code != 0 && code != 429 && code < 500) return -1;
            if (float.TryParse(retryAfter, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0) return seconds;
            var hint = Regex.Match(body ?? "", @"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""");
            if (hint.Success) return float.Parse(hint.Groups[1].Value, CultureInfo.InvariantCulture);
            return 1 << attempt;
        }

        static string CallFailure(long code) => code == 429
            ? "모델 요청 한도를 넘었습니다. 잠시 후 다시 해석하세요."
            : $"모델 호출 실패 (HTTP {code}). 서버 설정을 확인한 뒤 다시 해석하세요.";

        public IEnumerator Generate(string system, string input, float deadline, Func<bool> cancelled, Action<string,string> finish,
            string responseSchema = null)
        {
            var key = ServerSettings.Get("GEMINI_API_KEY");
            if (key == null)
            {
#if UNITY_EDITOR
                finish(null, "Gemini API 키가 없습니다. Unity 메뉴 Pomapy → Server Settings에서 입력하세요.");
#else
                finish(null, $"서버의 Gemini API 키가 없습니다. {ServerSettings.FileName} 또는 GEMINI_API_KEY를 설정하세요.");
#endif
                yield break;
            }
            var generationConfig = new JObject { ["responseMimeType"] = "application/json", ["temperature"] = 0 };
            if (responseSchema != null) generationConfig["responseJsonSchema"] = JObject.Parse(responseSchema);
            var body = new {
                systemInstruction = new { parts = new[] { new { text = system } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = input } } } },
                generationConfig
            };
            byte[] payload = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body));
            string endpoint = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(Model) + ":generateContent";
            for (int attempt = 0; ; attempt++)
            {
                float left = deadline - Time.realtimeSinceStartup;
                if (left < 1) { finish(null, "모델 응답이 늦어 해석을 중단했습니다. 잠시 후 다시 해석하세요."); yield break; }
                float wait;
                using (var request = new UnityWebRequest(endpoint, "POST"))
                {
                    request.uploadHandler = new UploadHandlerRaw(payload);
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Content-Type", "application/json");
                    request.SetRequestHeader("x-goog-api-key", key);
                    request.timeout = Math.Min(35, (int)Math.Ceiling(left));
                    var sending = request.SendWebRequest();
                    while (!sending.isDone)
                    {
                        // Leaving the using block disposes the request; StopCoroutine would skip that.
                        if (cancelled()) { request.Abort(); yield break; }
                        yield return null;
                    }
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        string json = null;
                        try
                        {
                            var candidate = JObject.Parse(request.downloadHandler.text)["candidates"]?[0];
                            if ((string)candidate?["finishReason"] == "STOP")
                            {
                                var parts = candidate["content"]?["parts"] as JArray;
                                if (parts != null) foreach (var part in parts)
                                    if ((bool?)part["thought"] != true) json += (string)part["text"];
                            }
                        }
                        catch (JsonException) { }
                        finish(json, string.IsNullOrWhiteSpace(json) ? "모델이 완성된 규칙을 반환하지 않았습니다. 문장을 바꾸어 다시 시도하세요." : null);
                        yield break;
                    }
                    long code = request.responseCode;
                    wait = attempt + 1 < AttemptsPerCall
                        ? RetryDelay(code, request.GetResponseHeader("Retry-After"), request.downloadHandler.text, attempt) : -1;
                    if (wait < 0 || Time.realtimeSinceStartup + wait + 1 > deadline) { finish(null, CallFailure(code)); yield break; }
                    Debug.LogWarning($"Gemini HTTP {code} · {wait:0.#}초 뒤 재시도 ({attempt + 2}/{AttemptsPerCall})");
                }
                float until = Time.realtimeSinceStartup + wait;
                while (Time.realtimeSinceStartup < until)
                {
                    if (cancelled()) yield break;
                    yield return null;
                }
            }
        }
    }
}
