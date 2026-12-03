using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace Pomapy
{
    public enum Phase { InitialInput, Fighting, Editing, Finished, AnimalSelection }
    // What one combat tick decided. Battle returns it; Match turns it into the result.
    public enum Outcome { Continue, AWins, BWins, DoubleKO, Timeout }

    public sealed partial class MatchController
    {
        public const int Hz = 50, Limit = 90 * Hz, HitWindow = 25;
        public MatchState State { get; private set; }
        public readonly FighterBuild[] Builds = new FighterBuild[2];
        readonly FighterDefinition[] animals;
        readonly Strategy[] draft = new Strategy[2], active = new Strategy[2];
        readonly Strategy[] lastValidatedDraft = new Strategy[2];
        readonly string[] lastValidatedText = new string[2];
        public const int WindupTicks = 15;
        public const float AimHalfAngle = 15f;
        readonly BattleSimulation battle;
        readonly Action<MatchState,string,int,object> log;

        public MatchController(FighterBuild a, FighterBuild b, Action<MatchState,string,int,object> logger = null)
        {
            Builds[0] = a.Copy();
            Builds[1] = b.Copy();
            log = logger;
            battle = new BattleSimulation(this);
            Reset();
        }

        public MatchController(FighterDefinition[] animals, Action<MatchState,string,int,object> logger)
        {
            this.animals = animals;
            log = logger;
            battle = new BattleSimulation(this);
            Reset();
        }

        public void Reset()
        {
            State = new MatchState { matchId = Guid.NewGuid().ToString("N"), seats = new Seat[2] };
            for (int p = 0; p < 2; p++)
            {
                var seat = State.seats[p] = new Seat { x = p == 0 ? -3 : 3 };
                if (animals != null) SetAnimal(p, animals[p]);
                else
                {
                    seat.animalName = Builds[p].name;
                    seat.meleeRange = Builds[p].range;
                    seat.skill = Builds[p].skill;
                    seat.hp = seat.maxHp = Builds[p].maxHp;
                }
                draft[p] = active[p] = null;
                lastValidatedDraft[p] = null;
                lastValidatedText[p] = null;
            }
            battle.Reset();
            ResetChat();
            if (animals != null) State.phase = Phase.AnimalSelection;
            Record("MatchStarted", -1, new { State.phase, builds = Builds });
        }

        void SetAnimal(int p, FighterDefinition animal)
        {
            var seat = State.seats[p];
            Builds[p] = animal.build.Copy();
            Builds[p].skill = seat.skill;
            seat.animalId = animal.animalId;
            seat.animalName = animal.build.name;
            seat.meleeRange = Builds[p].range;
            seat.hp = seat.maxHp = Builds[p].maxHp;
        }

        public void ChooseAnimal(int p, string id)
        {
            if (State.phase != Phase.AnimalSelection || State.seats[p].ready) return;
            var animal = Array.Find(animals, entry => entry.animalId == id);
            if (animal != null) SetAnimal(p, animal);
        }

        public void ChooseBuild(int p, SkillBuild choice)
        {
            if (State.phase != Phase.AnimalSelection || State.seats[p].ready ||
                !Enum.IsDefined(typeof(SkillBuild), choice)) return;
            State.seats[p].skill = Builds[p].skill = choice;
        }

        public void LockAnimal(int p, string id, SkillBuild choice = SkillBuild.Basic)
        {
            var seat = State.seats[p];
            if (State.phase != Phase.AnimalSelection || seat.ready || seat.animalId != id || seat.skill != choice) return;
            seat.ready = true;
            Record("AnimalLocked", p, new { seat.animalId, build = Builds[p] });
            if (!State.seats.All(s => s.ready)) return;
            foreach (var s in State.seats) { s.ready = false; s.interprets = 0; }
            State.phase = Phase.InitialInput;
            State.phaseId++;
        }

        public void Record(string name, int p, object detail) => log?.Invoke(State, name, p, detail);
        public bool Current(string match, int phase) => State.matchId == match && State.phaseId == phase;
        public bool Input => State.phase == Phase.InitialInput || State.phase == Phase.Editing;

        public bool OpenEdit(int p)
        {
            if (State.phase != Phase.Fighting || State.seats[p].chances <= 0) return false;
            State.seats[p].chances--;
            State.phase = Phase.Editing;
            State.phaseId++;
            State.requester = p;
            for (int i = 0; i < 2; i++)
            {
                var s = State.seats[i];
                s.ready = s.pending = false;
                s.valid = true;
                s.revision = s.interprets = 0;
                s.error = "";
                s.text = s.active;
                s.draftSkill = s.skill;
                draft[i] = active[i];
                lastValidatedDraft[i] = null;
                lastValidatedText[i] = null;
                s.preview = draft[i].Preview;
            }
            Record("EditOpened", p, new { remainingA = State.seats[0].chances, remainingB = State.seats[1].chances, fighters = State.seats });
            return true;
        }

        public bool BeginDraft(int p, int revision, string text)
        {
            var s = State.seats[p];
            if (!Input || s.ready || revision <= s.revision || string.IsNullOrWhiteSpace(text) || text.Length > 300) return false;
            // Answer a refused request through the revision so the client stops waiting,
            // but keep the last validated draft: InitialInput has no other way to confirm.
            s.revision = revision;
            if (!InterpretAllowed(s))
            {
                s.pending = false; // an answer still in flight now carries a stale revision
                s.error = "이번 단계의 작전 해석 횟수를 모두 사용했습니다.";
                Record("InterpretLimited", p, new { draftRevision = revision, s.interprets });
                return false;
            }
            s.interprets++;
            s.text = text;
            s.pending = true;
            s.valid = false;
            s.preview = s.error = "";
            draft[p] = null;
            Record("InterpretRequested", p, new { draftRevision = revision, text });
            return true;
        }

        // Each accepted interpret costs up to three model calls; the client cannot be trusted to throttle itself.
        public const int InterpretsPerPhase = 5;
        static bool InterpretAllowed(Seat s) => s.interprets < InterpretsPerPhase;
        public static bool CanUseAutomaticPlan(Seat s) =>
            !s.ready && !s.pending && !s.valid && !InterpretAllowed(s);

        public FighterBuild BuildForDraft(int p)
        {
            var build = Builds[p].Copy();
            if (State.phase == Phase.Editing) build.skill = State.seats[p].draftSkill;
            return build;
        }

        public bool ChooseDraftBuild(int p, int revision, SkillBuild choice)
        {
            var s = State.seats[p];
            if (State.phase != Phase.Editing || s.ready || revision <= s.revision ||
                s.draftSkill == choice || !Enum.IsDefined(typeof(SkillBuild), choice)) return false;
            s.revision = revision;
            s.draftSkill = choice;
            s.pending = s.valid = false;
            s.preview = s.error = "";
            draft[p] = lastValidatedDraft[p] = null;
            lastValidatedText[p] = null;
            Record("DraftBuildSelected", p, new { draftRevision = revision, choice });
            return true;
        }

        public bool RestoreActive(int p, int revision)
        {
            var s = State.seats[p];
            if (State.phase != Phase.Editing || s.ready || revision <= s.revision) return false;
            s.revision = revision;
            if (s.draftSkill != s.skill)
            {
                s.draftSkill = s.skill;
                lastValidatedDraft[p] = null;
                lastValidatedText[p] = null;
            }
            draft[p] = active[p];
            s.text = s.active;
            s.preview = active[p].Preview;
            s.error = "";
            s.pending = false;
            s.valid = true;
            Record("StrategyRetained", p, new { draftRevision = revision, s.text });
            return true;
        }

        public bool EndDraft(string match, int phase, int p, int revision, string json, string error)
        {
            var s = State.seats[p];
            if (!Current(match, phase) || !Input || !s.pending || s.revision != revision) return false;
            s.pending = false;
            if (error == null)
            {
                try { draft[p] = Strategy.Parse(json, BuildForDraft(p)); }
                catch (Exception ex) { error = "해석을 확인하세요. " + ex.Message; }
            }
            s.valid = draft[p] != null;
            s.error = error ?? "";
            s.preview = draft[p]?.Preview ?? "";
            Record(s.valid ? "StrategyValidated" : "StrategyRejected", p, new { draftRevision = revision, json = draft[p]?.Json, s.error });
            if (s.valid)
            {
                lastValidatedDraft[p] = draft[p];
                lastValidatedText[p] = s.text;
            }
            else if (!InterpretAllowed(s) && lastValidatedDraft[p] != null)
            {
                draft[p] = lastValidatedDraft[p];
                s.text = lastValidatedText[p];
                s.preview = draft[p].Preview;
                s.error = "";
                s.valid = true;
            }
            return true;
        }

        public bool TryCompleteRecommendedDraft(int p, int revision)
        {
            var seat = State.seats[p];
            if (!Input || !seat.pending || seat.revision != revision || string.IsNullOrEmpty(seat.animalId)) return false;
            var skill = BuildForDraft(p).skill;
            var recommendation = SkillBuilds.RecommendedPlan(seat.animalId, skill);
            if (!string.Equals(seat.text.Trim(), recommendation.Text, StringComparison.Ordinal)) return false;
            Record("RecommendedStrategySelected", p, new { draftRevision = revision, seat.animalId, skill });
            return EndDraft(State.matchId, State.phaseId, p, revision, recommendation.Json, null);
        }

        public bool Confirm(int p, int revision)
        {
            var s = State.seats[p];
            if (!Input || s.ready || s.pending || s.revision != revision) return false;
            if (!s.valid)
            {
                if (!CanUseAutomaticPlan(s) || lastValidatedDraft[p] != null) return false;
                draft[p] = Strategy.AutomaticPlan(BuildForDraft(p));
                s.text = "자동 작전 · 상황 판단";
                s.preview = draft[p].Preview;
                s.error = "";
                s.valid = true;
                Record("AutomaticStrategySelected", p, new { draftRevision = revision, json = draft[p].Json });
            }
            s.ready = true;
            Record("StrategyConfirmed", p, new { s.text, json = draft[p].Json });
            if (State.seats.All(seat => seat.ready))
            {
                for (int i = 0; i < 2; i++)
                {
                    if (State.phase == Phase.Editing && State.seats[i].draftSkill != Builds[i].skill)
                        battle.ApplyBuild(i, State.seats[i].draftSkill);
                    if (active[i] != draft[i]) battle.ApplyStrategy(i);
                    active[i] = draft[i];
                    State.seats[i].active = State.seats[i].text;
                }
                State.phase = Phase.Fighting;
                Record("Resumed", -1, new { a = active[0].Json, b = active[1].Json, fighters = State.seats });
            }
            return true;
        }

        // Match side: runs one combat tick only while fighting and settles the result once.
        public void Tick()
        {
            if (State.phase != Phase.Fighting) return;
            var outcome = Step();
            if (outcome != Outcome.Continue) Finish(outcome);
        }

        void Finish(Outcome outcome)
        {
            State.result = outcome switch
            {
                Outcome.DoubleKO => "무승부 · 동시 탈락",
                Outcome.AWins => Victory(0, 1),
                Outcome.BWins => Victory(1, 0),
                _ => "무승부 · 제한 시간",
            };
            State.phase = Phase.Finished;
            Record("MatchEnded", -1, new { reason = State.result, fighters = State.seats });
        }

        string Victory(int winner, int loser)
        {
            var seats = State.seats;
            string Name(int p) => seats[0].animalName == seats[1].animalName
                ? $"{(p == 0 ? "A" : "B")} · {seats[p].animalName}" : seats[p].animalName;
            return $"{Name(winner)} 승리 · {Name(loser)} 탈락";
        }

        // Battle side does the tick; Match only reads the Outcome.
        public Outcome Step() => battle.Step();
        public BattleEvent[] TakeEvents() => battle.TakeEvents();

        internal Strategy Active(int p) => active[p];
    }
}
