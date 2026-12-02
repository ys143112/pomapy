using System;
using System.Collections.Generic;
using System.Linq;

namespace Pomapy
{
    // One chat message as both seats receive it. seq restarts at 1 in every match.
    [Serializable]
    public sealed class ChatLine
    {
        public int seq, player;
        public string text;
    }

    // The current match's conversation on one screen. A new matchId starts an empty log.
    public sealed class ChatLog
    {
        const int Keep = 50;
        readonly List<ChatLine> lines = new List<ChatLine>();
        string matchId;
        public IReadOnlyList<ChatLine> Lines => lines;

        public void Add(string match, ChatLine[] batch)
        {
            if (match != matchId) { matchId = match; lines.Clear(); }
            if (batch == null) return;
            foreach (var line in batch)
            {
                if (lines.Count > 0 && line.seq <= lines[lines.Count - 1].seq) continue;
                if (lines.Count >= Keep) lines.RemoveAt(0);
                lines.Add(line);
            }
        }
    }

    public sealed partial class MatchController
    {
        public const int ChatMaxLength = 80;
        public const double ChatInterval = 1.0;
        readonly List<ChatLine> pendingChat = new List<ChatLine>();
        readonly double[] lastChat = new double[2];
        int chatSeq;

        void ResetChat()
        {
            pendingChat.Clear();
            lastChat[0] = lastChat[1] = double.NegativeInfinity;
            chatSeq = 0;
        }

        // now: server seconds, used only for the per-seat interval. Chat never touches strategy, chances or the battle.
        public bool Chat(int p, string text, double now)
        {
            if (p < 0 || p > 1) return false;
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > ChatMaxLength || text.Any(char.IsControl)) return false;
            if (now - lastChat[p] < ChatInterval) return false;
            lastChat[p] = now;
            var line = new ChatLine { seq = ++chatSeq, player = p, text = text };
            pendingChat.Add(line);
            Record("Chat", p, new { line.seq, length = text.Length });
            return true;
        }

        // Lines accepted since the previous call, for the next Frame.
        public ChatLine[] TakeChat()
        {
            var taken = pendingChat.ToArray();
            pendingChat.Clear();
            return taken;
        }
    }
}
