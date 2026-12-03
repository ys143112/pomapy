using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Pomapy
{
    // The whole match as the server sends it. Seat is split by owner across two files:
    // this file holds the player part (A: chances, draft, interpretation), FighterState.cs the fighter part (B).
    [Serializable]
    public class MatchState
    {
        public string matchId;
        public int phaseId, combatTick, requester = -1;
        public Phase phase;
        public Seat[] seats;
        public string result = "";

        // What one seat may see: the opponent's sentence and interpretation stay hidden until the match ends.
        public MatchState ViewFor(int seat)
        {
            if (phase == Phase.Finished || seat < 0 || seat > 1) return this;
            var view = JsonConvert.DeserializeObject<MatchState>(JsonConvert.SerializeObject(this));
            var other = view.seats[1 - seat];
            other.text = other.active = other.preview = other.error = other.stageReason = "";
            other.draftSkill = other.skill;
            other.stage = "비공개";
            other.selected = other.action;
            other.rule = 0;
            return view;
        }
    }

    // PlayerState part of a seat: what the player chose and how far their strategy got.
    public partial class Seat
    {
        public int chances = 2, revision, interprets;
        public SkillBuild draftSkill;
        public bool ready, pending, valid;
        public string text = "", active = "", preview = "", error = "";
    }

    // Something the battle decided this tick (hit, miss, skill, heal...). Sent with the snapshot so clients can show the moment.
    [Serializable]
    public sealed class BattleEvent
    {
        public int tick, player;
        public string kind;
        public object detail;
    }

    // The last battle events a screen has seen. Readers keep their own position (Since) so nothing is shown twice.
    public sealed class EventLog
    {
        const int Keep = 128;
        readonly List<BattleEvent> recent = new List<BattleEvent>();
        public int Total { get; private set; }

        public void Add(BattleEvent[] batch)
        {
            foreach (var e in batch)
            {
                if (recent.Count >= Keep) recent.RemoveAt(0);
                recent.Add(e);
                Total++;
            }
        }

        // Events after the given Total, e.g. Since(lastSeen) then lastSeen = Total.
        public IEnumerable<BattleEvent> Since(int seen)
        {
            int skip = Math.Max(0, recent.Count - (Total - seen));
            for (int i = skip; i < recent.Count; i++) yield return recent[i];
        }
    }
}
