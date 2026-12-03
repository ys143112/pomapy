using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Pomapy
{
    internal sealed class StrategyTrace
    {
        const int MaxResponseLength = 16384;
        static readonly string fileName = $"strategy-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl";
        readonly string requestId = Guid.NewGuid().ToString("N");
        readonly double startedAt = Time.realtimeSinceStartupAsDouble;
        bool writeFailed;

        public static StrategyTrace Start(string sentence, FighterBuild build, IModelClient model)
        {
            try
            {
                if (!ServerSettings.StrategyTraceEnabled) return null;
                var trace = new StrategyTrace();
                trace.Write("Received", new { sentence, animal = build.name, skill = build.skill.ToString(),
                    model = model is GeminiClient ? GeminiClient.Model : model.GetType().Name });
                return trace;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning("작전 해석 상세 로그 설정을 읽지 못했습니다: " + ex.GetType().Name);
                return null;
            }
        }

        public void Write(string stage, object detail)
        {
            if (writeFailed) return;
            try
            {
                string directory = ServerSettings.StrategyTraceDirectory;
                Directory.CreateDirectory(directory);
                var row = new { timeUtc = DateTime.UtcNow, requestId, elapsedMs = (long)((Time.realtimeSinceStartupAsDouble - startedAt) * 1000), stage, detail };
                File.AppendAllText(Path.Combine(directory, fileName), JsonConvert.SerializeObject(row, Formatting.None) + "\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                writeFailed = true;
                Debug.LogWarning("작전 해석 상세 로그를 저장하지 못했습니다: " + ex.GetType().Name);
            }
        }

        public void ModelResponse(string stage, string response, string error)
        {
            int length = response?.Length ?? 0;
            Write("ModelResponse", new { phase = stage, response = length > MaxResponseLength ? response.Substring(0, MaxResponseLength) : response,
                responseLength = length, truncated = length > MaxResponseLength, error });
        }
    }
}
