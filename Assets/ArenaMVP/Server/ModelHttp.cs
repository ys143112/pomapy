using System;
using System.Collections;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Pomapy
{
    internal static class ServerSetting
    {
        internal static string Read(string name)
        {
#if UNITY_EDITOR_WIN
            var userValue = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(userValue)) return userValue;
#endif
            return Environment.GetEnvironmentVariable(name);
        }
    }

    // Draft and review share the same deadline, including network retries.
    public static class ModelHttp
    {
        const int AttemptsPerCall = 3;
        public static float RetryDelay(long code, string retryAfter, int attempt)
        {
            if (code != 0 && code != 429 && (code < 500 || code >= 600)) return -1;
            if (float.TryParse(retryAfter, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds >= 0 && !float.IsInfinity(seconds)) return seconds;
            if (DateTimeOffset.TryParseExact(retryAfter, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                return (float)Math.Max(0, (when - DateTimeOffset.UtcNow).TotalSeconds);
            return 1 << attempt;
        }

        internal static IEnumerator Post(string endpoint, string authHeader, string credential, string json,
            float deadline, Func<bool> cancelled, Action<string,string> finish)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            const string timedOut = "모델 응답이 늦어 해석을 중단했습니다. 잠시 후 다시 해석하세요.";
            for (int attempt = 0; !cancelled(); attempt++)
            {
                float left = deadline - Time.realtimeSinceStartup;
                if (left < 1) { finish(null, timedOut); yield break; }
                float wait;
                using (var request = new UnityWebRequest(endpoint, "POST"))
                {
                    request.uploadHandler = new UploadHandlerRaw(payload);
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Content-Type", "application/json");
                    request.SetRequestHeader(authHeader, credential);
                    request.timeout = Math.Min(35, (int)Math.Ceiling(left));
                    var sending = request.SendWebRequest();
                    while (!sending.isDone && !cancelled() && Time.realtimeSinceStartup < deadline) yield return null;
                    if (cancelled()) { request.Abort(); yield break; }
                    if (Time.realtimeSinceStartup >= deadline) { request.Abort(); finish(null, timedOut); yield break; }
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        finish(request.downloadHandler.text, null);
                        yield break;
                    }
                    long code = request.responseCode;
                    wait = attempt + 1 < AttemptsPerCall
                        ? RetryDelay(code, request.GetResponseHeader("Retry-After"), attempt) : -1;
                    if (wait < 0 || Time.realtimeSinceStartup + wait + 1 > deadline)
                    {
                        string error = code switch {
                            429 => "모델 요청 한도를 넘었습니다 (HTTP 429). 잠시 후 다시 해석하세요.",
                            >= 500 and <= 599 => $"Google 모델 서비스가 요청을 처리하지 못했습니다 (HTTP {code}). 잠시 후 다시 해석하세요.",
                            0 => "Google 모델 서비스에 연결하지 못했습니다. 연결 상태를 확인한 뒤 다시 해석하세요.",
                            _ => $"모델 호출 실패 (HTTP {code}). 서버의 키와 모델 ID를 확인하세요."
                        };
                        finish(null, error);
                        yield break;
                    }
                    Debug.LogWarning($"모델 HTTP {code} · {wait.ToString("0.#", CultureInfo.InvariantCulture)}초 뒤 재시도");
                }
                float until = Time.realtimeSinceStartup + wait;
                while (Time.realtimeSinceStartup < until && !cancelled()) yield return null;
            }
        }
    }
}
