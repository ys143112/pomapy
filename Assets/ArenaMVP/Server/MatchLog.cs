using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace Pomapy
{
    // Log port: one line per match event.
    public interface IMatchLog : IDisposable
    {
        void Write(MatchState state, string name, int player, object detail);
    }

    // MatchLogs/<matchId>.jsonl. A disk error is reported once and never stops the match loop.
    public sealed class JsonlMatchLog : IMatchLog
    {
        readonly string dir;
        StreamWriter writer;
        string matchId;
        bool failed;

        public JsonlMatchLog(string dir) { this.dir = dir; }

        public void Write(MatchState state, string name, int player, object detail)
        {
            if (failed) return;
            try
            {
                if (matchId != state.matchId)
                {
                    writer?.Dispose();
                    Directory.CreateDirectory(dir);
                    writer = new StreamWriter(Path.Combine(dir, state.matchId + ".jsonl"), false, new UTF8Encoding(false));
                    matchId = state.matchId;
                }
                writer.WriteLine(JsonConvert.SerializeObject(new { state.matchId, state.phaseId, state.combatTick, @event = name,
                    playerId = player < 0 ? null : (player == 0 ? "A" : "B"), detail }));
                if (name != "Decision") writer.Flush();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                failed = true;
                Debug.LogError("경기 기록을 쓸 수 없어 기록을 멈춥니다: " + e.Message);
            }
        }

        public void Dispose() => writer?.Dispose();
    }
}
