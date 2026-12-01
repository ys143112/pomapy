using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace Pomapy
{
    public enum Phase { InitialInput, Fighting, Editing, Finished, AnimalSelection }
    // What one combat tick decided. Battle returns it; Match turns it into the result.
    public enum Outcome { Continue, AWins, BWins, DoubleKO, Timeout }

    [Serializable]
    public class Seat
    {
        public string animalId, animalName;
        public SkillBuild skill;
        public int lastSkillTick = -1000, skillUses, lastHeal;
        public float lastDischargeDistance;
        public int hp, maxHp, nextAttack, recentUntil, chances = 2, revision, rule, interprets;
        public JobState job = new JobState();
        public int lastMeleeTick = -1000;
        public float meleeTargetX, meleeTargetZ;
        public int lastDamageTaken, windupUntil = -1, lastMiss = -1000;
        public int lastImpactTick = -1;
        public float impactX, impactZ;
        public bool aimedImpact;
        public float aimX, aimZ, strikeX, strikeZ;
        public Move actualMove;
        public float stepX, stepZ, travelled;
        public bool closing;
        public string stage = "", stageReason = "";
        public float x, z;
        public bool ready, pending, valid;
        public string text = "", active = "", preview = "", error = "", action = "대기", selected = "", comparison = "";

        public int TicksSinceStrike(int tick) => tick - lastMeleeTick;
    }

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
            var view = Newtonsoft.Json.JsonConvert.DeserializeObject<MatchState>(Newtonsoft.Json.JsonConvert.SerializeObject(this));
            var other = view.seats[1 - seat];
            other.text = other.active = other.preview = other.error = other.stageReason = "";
            other.stage = "비공개";
            other.selected = other.action;
            other.rule = 0;
            return view;
        }
    }

    public sealed partial class MatchController
    {
        public const int Hz = 50, Limit = 90 * Hz, HitWindow = 25;
        public MatchState State { get; private set; }
        public readonly FighterBuild[] Builds = new FighterBuild[2];
        readonly FighterDefinition[] animals;
        readonly List<(int player, int damage, string source)> impacts = new List<(int, int, string)>(6);
        readonly Strategy[] draft = new Strategy[2], active = new Strategy[2];
        public const int WindupTicks = 15;
        public const float AimHalfAngle = 15f;
        readonly Strategy.Memory[] memory = new Strategy.Memory[2];
        readonly bool[] startAfterStrike = new bool[2];
        readonly Vector2[] wallHeading = new Vector2[2];
        readonly Action<MatchState,string,int,object> log;

        public MatchController(FighterBuild a, FighterBuild b, Action<MatchState,string,int,object> logger = null)
        {
            Builds[0] = a.Copy();
            Builds[1] = b.Copy();
            log = logger;
            Reset();
        }

        public MatchController(FighterDefinition[] animals, Action<MatchState,string,int,object> logger)
        {
            this.animals = animals;
            log = logger;
            Reset();
        }

        public void Reset()
        {
            impacts.Clear();
            State = new MatchState { matchId = Guid.NewGuid().ToString("N"), seats = new Seat[2] };
            for (int p = 0; p < 2; p++)
            {
                var seat = State.seats[p] = new Seat { x = p == 0 ? -3 : 3 };
                if (animals != null) SetAnimal(p, animals[p]);
                else
                {
                    seat.animalName = Builds[p].name;
                    seat.skill = Builds[p].skill;
                    seat.hp = seat.maxHp = Builds[p].maxHp;
                }
                draft[p] = active[p] = null;
                memory[p] = new Strategy.Memory();
                startAfterStrike[p] = false;
                wallHeading[p] = Vector2.zero;
            }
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
                draft[i] = active[i];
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
        // shortcut: a fixed count per phase, so a model outage can exhaust it before any draft validates; add a wall-clock cooldown if that shows up in playtests.
        public const int InterpretsPerPhase = 5;
        static bool InterpretAllowed(Seat s) => s.interprets < InterpretsPerPhase;

        public bool RestoreActive(int p, int revision)
        {
            var s = State.seats[p];
            if (State.phase != Phase.Editing || s.ready || revision <= s.revision) return false;
            s.revision = revision;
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
                try { draft[p] = Strategy.Parse(json, Builds[p]); }
                catch (Exception ex) { error = "해석을 확인하세요. " + ex.Message; }
            }
            s.valid = draft[p] != null;
            s.error = error ?? "";
            s.preview = draft[p]?.Preview ?? "";
            Record(s.valid ? "StrategyValidated" : "StrategyRejected", p, new { draftRevision = revision, json = draft[p]?.Json, s.error });
            return true;
        }

        public bool Confirm(int p, int revision)
        {
            var s = State.seats[p];
            if (!Input || s.ready || !s.valid || s.revision != revision) return false;
            s.ready = true;
            Record("StrategyConfirmed", p, new { s.text, json = draft[p].Json });
            if (State.seats.All(seat => seat.ready))
            {
                for (int i = 0; i < 2; i++)
                {
                    if (active[i] != draft[i])
                    {
                        startAfterStrike[i] = State.seats[i].windupUntil >= 0;
                        if (!startAfterStrike[i]) StartStrategy(i);
                    }
                    active[i] = draft[i];
                    State.seats[i].active = State.seats[i].text;
                }
                State.phase = Phase.Fighting;
                Record("Resumed", -1, new { a = active[0].Json, b = active[1].Json, fighters = State.seats });
            }
            return true;
        }

        struct Decision { public Move selected, actual; public int rule; public Strategy.Intent intent; }

        void StartStrategy(int p)
        {
            memory[p].Enter(0, State.combatTick, "작전 시작");
            State.seats[p].stage = State.seats[p].stageReason = "";
            startAfterStrike[p] = false;
        }

        Decision Decide(int p, float distance)
        {
            var s = State.seats[p];
            if (startAfterStrike[p])
            {
                // ResolveStrike settles the original aim on its original combat tick.
                if (s.windupUntil >= 0)
                    return new Decision { selected = Move.AimedStrike, actual = Move.Wait, rule = -1 };
                StartStrategy(p);
            }
            var b = Builds[p];
            bool attackReady = State.combatTick >= s.nextAttack;
            bool canAttack = distance <= b.range + .00001f && attackReady;
            var enemy = State.seats[1-p];
            var observation = new Strategy.Observation {
                hpRatio = (double)s.hp / s.maxHp, distance = distance, tick = State.combatTick,
                recentHit = State.combatTick < s.recentUntil, attackReady = attackReady,
                skillReady = SkillBuilds.Ready(s, State.combatTick),
                inSkillRange = SkillBuilds.InRange(s.skill, distance),
                inEnemyFire = InsideZone(enemy, s, SkillBuild.FireField),
                incomingBolt = SkillBuilds.Projectile(enemy.skill) && enemy.lastSkillTick >= 0 && enemy.job.endFlight < 0,
                inOwnGrove = InsideZone(s, s, SkillBuild.Grove),
                counterReady = s.job.counterUntil > State.combatTick,
                enemyClosing = State.seats[1-p].closing, enemyWindingUp = State.seats[1-p].windupUntil >= State.combatTick
            };
            Strategy.Intent intent = null;
            Move selected;
            int rule;
            if (active[p].HasStages)
            {
                intent = active[p].Evaluate(observation,memory[p],out s.stage,out rule);
                s.stageReason = memory[p].reason;
                selected = intent.Choose(distance,canAttack);
            }
            else selected = active[p].Select(observation.hpRatio,distance,observation.recentHit,out rule,attackReady);
            bool striking = selected == Move.BasicAttack || selected == Move.AimedStrike;
            var actual = !Strategy.Permitted(selected,b) || s.windupUntil >= 0 || s.job.castUntil > State.combatTick || (striking && !canAttack) ||
                (selected == Move.UseSkill && !(observation.skillReady && observation.inSkillRange)) ||
                (selected == Move.Approach && distance <= b.range) ? Move.Wait : selected;
            return new Decision { selected = selected, actual = actual, rule = rule, intent = intent };
        }

        static Vector2 InsideCourt(Vector2 position) =>
            new Vector2(Mathf.Clamp(position.x,-6,6), Mathf.Clamp(position.y,-4,4));

        // Keep running along a blocking wall. Turn onto the next edge at a corner
        // instead of alternating between a clipped step and a step back into it.
        Vector2 RetreatPosition(int p, Vector2 start, Vector2 away, Vector2 opponent, float step)
        {
            var heading = wallHeading[p];
            if (heading != Vector2.zero)
            {
                var next = InsideCourt(start + heading * step);
                if (next != start) return next;
                var turn = new Vector2(heading.y, heading.x);
                if (InsideCourt(start + turn * step) == start) turn = -turn;
                wallHeading[p] = turn;
                return InsideCourt(start + turn * step);
            }
            var desired = start + away * step;
            var clipped = InsideCourt(desired);
            if (clipped == desired) return desired;
            bool sideWall = Mathf.Abs(clipped.x - desired.x) > Mathf.Abs(clipped.y - desired.y);
            if (sideWall ? start.x != clipped.x : start.y != clipped.y) return clipped;
            Vector2 tangent = sideWall ? Vector2.up : Vector2.right;
            var plus = InsideCourt(start + tangent * step);
            var minus = InsideCourt(start - tangent * step);
            bool takePlus = minus == start || (plus != start && (plus - opponent).sqrMagnitude >= (minus - opponent).sqrMagnitude);
            wallHeading[p] = takePlus ? tangent : -tangent;
            return takePlus ? plus : minus;
        }

        static bool IsStrafe(Move move) => move == Move.StrafeLeft || move == Move.StrafeRight;

        static Vector2 StrafePosition(Vector2 start, Vector2 opponent, Vector2 toward, Move move, Move other, float step)
        {
            var left = new Vector2(-toward.y, toward.x);
            var tangent = move == Move.StrafeLeft ? left : -left;
            // Opposite relative directions translate the pair. The same relative direction
            // turns both around their midpoint. A lone strafer orbits the opponent's start position.
            if (IsStrafe(other) && other != move) return InsideCourt(start + tangent * step);
            var radial = (start - opponent) * (move == other ? .5f : 1f);
            float radius = radial.magnitude;
            if (radius < .0001f) return InsideCourt(start + tangent * step);
            float angle = Mathf.Min(step / radius, Mathf.PI * .5f);
            return InsideCourt(start + radial * (Mathf.Cos(angle) - 1f) + tangent * (radius * Mathf.Sin(angle)));
        }

        void ApplyMotion(int p, ref Decision d, Move other, Vector2 toward, Vector2 opponent, float distance)
        {
            var s = State.seats[p];
            var b = Builds[p];
            if (d.actual != Move.Retreat) wallHeading[p] = Vector2.zero;
            var start = new Vector2(s.x, s.z);
            s.stepX = s.stepZ = 0;
            Vector2 end;
            float speedScale = State.combatTick < s.job.slowUntil ? SkillBuilds.FrostSpeed : 1f;
            float maxStep = b.moveSpeed * speedScale / Hz;
            if (d.intent != null && d.intent.band && d.actual != Move.Wait && d.actual != Move.BasicAttack)
            {
                // Share one speed budget between radius correction and orbiting.
                float error = distance - Mathf.Clamp(distance,d.intent.min,d.intent.max);
                float radial = Mathf.Clamp(error,-maxStep,maxStep);
                if (radial > 0) radial = Mathf.Min(radial, Mathf.Max(0,distance-b.range));
                if (IsStrafe(d.actual))
                {
                    radial = Mathf.Clamp(radial,-.8f*maxStep,.8f*maxStep);
                    float fraction = maxStep > 0 ? radial / maxStep : 0;
                    float lateral = maxStep * Mathf.Sqrt(Mathf.Max(0,1-fraction*fraction));
                    end = StrafePosition(start + toward*radial,opponent,toward,d.actual,other,lateral);
                }
                else if (radial < 0) end = RetreatPosition(p,start,-toward,opponent,-radial);
                else end = InsideCourt(start + toward*radial);
            }
            else if (d.actual == Move.Approach)
            {
                float gap = Mathf.Max(0, distance - b.range);
                float step = Mathf.Min(maxStep, other == Move.Approach ? gap * 0.5f : gap);
                end = InsideCourt(start + toward * step);
            }
            else if (d.actual == Move.Retreat) end = RetreatPosition(p, start, -toward, opponent, maxStep);
            else if (IsStrafe(d.actual)) end = StrafePosition(start, opponent, toward, d.actual, other, maxStep);
            else return;
            if (end == start) d.actual = Move.Wait;
            var displacement = end - start;
            s.stepX = displacement.x;
            s.stepZ = displacement.y;
            s.travelled += displacement.magnitude;
            s.x = end.x;
            s.z = end.y;
        }

        // Both decisions use the starting snapshot. Resolve the retreat displacement
        // before capping pursuit at melee range so a moving target can be caught.
        void MovePair(int first, ref Decision lead, ref Decision follow, Vector2 start, Vector2 otherStart, Vector2 toward, float distance)
        {
            var leadMove = lead.actual;
            ApplyMotion(first, ref lead, follow.actual, toward, otherStart, distance);
            if (lead.actual == Move.Retreat && follow.actual == Move.Approach)
            {
                var runner = State.seats[first];
                start = new Vector2(runner.x,runner.z);
                var delta = otherStart - start;
                distance = delta.magnitude;
                if (distance > 0) toward = delta / distance;
            }
            ApplyMotion(1-first, ref follow, leadMove, -toward, start, distance);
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

        // Battle side: advances one tick and reports the outcome; never changes the phase.
        public Outcome Step()
        {
            if (State.phase != Phase.Fighting) return Outcome.Continue;
            var a = State.seats[0];
            var b = State.seats[1];
            var startA = new Vector2(a.x, a.z);
            var startB = new Vector2(b.x, b.z);
            var delta = startB - startA;
            // Round sub-millimetre floating noise at threshold boundaries.
            float distance = Mathf.Round(delta.magnitude * 10000) / 10000;
            var direction = delta.sqrMagnitude == 0 ? Vector2.right : delta.normalized;
            var da = Decide(0, distance);
            var db = Decide(1, distance);
            if (db.actual == Move.Retreat && da.actual == Move.Approach)
                MovePair(1, ref db, ref da, startB, startA, -direction, distance);
            else
                MovePair(0, ref da, ref db, startA, startB, direction, distance);
            float after = Vector2.Distance(new Vector2(a.x,a.z), new Vector2(b.x,b.z));
            ObserveLowHealth(a, da.actual, distance, after);
            ObserveLowHealth(b, db.actual, distance, after);
            a.closing = Vector2.Distance(new Vector2(a.x,a.z),startB) < distance - .001f;
            b.closing = Vector2.Distance(new Vector2(b.x,b.z),startA) < distance - .001f;
            ApplyAction(0, da, distance, after);
            ApplyAction(1, db, distance, after);
            if (da.actual == Move.UseSkill) Cast(0, startA, startB);
            if (db.actual == Move.UseSkill) Cast(1, startB, startA);
            bool hitA = ResolveStrike(0,da.actual,direction);
            bool hitB = ResolveStrike(1,db.actual,-direction);
            // Read both triggers before either impact updates the counterattack window.
            bool skillA = hitA && TriggersSkill(a, da.actual);
            bool skillB = hitB && TriggersSkill(b, db.actual);
            bool counterA = hitA && a.job.counterUntil > State.combatTick;
            bool counterB = hitB && b.job.counterUntil > State.combatTick;
            if (hitA) ApplyHit(0, da.actual != Move.BasicAttack, skillA, counterA);
            if (hitB) ApplyHit(1, db.actual != Move.BasicAttack, skillB, counterB);
            if (skillA) ApplySkill(0);
            if (skillB) ApplySkill(1);
            AdvanceJobs(0);
            AdvanceJobs(1);
            HealGrove(0);
            HealGrove(1);
            foreach (var impact in impacts)
                Record("Hit",impact.player,new { impact.source, impact.damage, hpA = a.hp, hpB = b.hp });
            impacts.Clear();
            State.combatTick++;
            if (a.hp == 0 && b.hp == 0) return Outcome.DoubleKO;
            if (a.hp == 0) return Outcome.BWins;
            if (b.hp == 0) return Outcome.AWins;
            return State.combatTick >= Limit ? Outcome.Timeout : Outcome.Continue;
        }

        static void ObserveLowHealth(Seat seat, Move move, float distance, float after)
        {
            if (seat.hp > 0 && seat.hp * 4 <= seat.maxHp && seat.comparison == "")
                seat.comparison = $"HP {seat.hp}/{seat.maxHp} · {Strategy.Label(move)} · {distance:0.00} → {after:0.00}m";
        }

        string Victory(int winner, int loser)
        {
            var seats = State.seats;
            string Name(int p) => seats[0].animalName == seats[1].animalName
                ? $"{(p == 0 ? "A" : "B")} · {seats[p].animalName}" : seats[p].animalName;
            return $"{Name(winner)} 승리 · {Name(loser)} 탈락";
        }

        bool ResolveStrike(int p, Move move, Vector2 aim)
        {
            var seat = State.seats[p];
            if (move == Move.BasicAttack || move == Move.AimedStrike)
            {
                seat.aimX = aim.x;
                seat.aimZ = aim.y;
                seat.strikeX = seat.x;
                seat.strikeZ = seat.z;
                if (move == Move.BasicAttack) return true;
                seat.windupUntil = State.combatTick + WindupTicks;
                seat.nextAttack = State.combatTick + Builds[p].interval;
                Record("Windup",p,new { seat.aimX, seat.aimZ, seat.windupUntil });
            }
            if (seat.windupUntil != State.combatTick) return false;
            seat.windupUntil = -1;
            var enemy = State.seats[1-p];
            var offset = new Vector2(enemy.x-seat.x,enemy.z-seat.z);
            bool hit = offset.magnitude <= Builds[p].range + .00001f && (offset.sqrMagnitude < .000001f ||
                Vector2.Dot(new Vector2(seat.aimX,seat.aimZ),offset.normalized) >= Mathf.Cos(AimHalfAngle*Mathf.Deg2Rad));
            if (!hit)
            {
                seat.lastMiss = State.combatTick;
                Record("Miss",p,new { seat.aimX, seat.aimZ });
            }
            return hit;
        }

        bool TriggersSkill(Seat seat, Move resolvedMove) =>
            !SkillBuilds.Active(seat.skill) && SkillBuilds.Ready(seat, State.combatTick) && (seat.skill != SkillBuild.Flame || resolvedMove != Move.BasicAttack);

        void ApplySkill(int p)
        {
            var seat = State.seats[p];
            if (seat.skill == SkillBuild.Tide)
            {
                if (seat.hp == 0) return;
                seat.lastHeal = Math.Min(SkillBuilds.TideHeal, seat.maxHp - seat.hp);
                seat.hp += seat.lastHeal;
                if (seat.lastHeal > 0) seat.job.healTick = State.combatTick;
            }
            if (seat.skill == SkillBuild.Lightning)
            {
                seat.lastDischargeDistance = seat.travelled;
                seat.nextAttack = Math.Max(State.combatTick + 1, seat.nextAttack - SkillBuilds.LightningRefund);
            }
            seat.lastSkillTick = State.combatTick;
            seat.skillUses++;
            Record("SkillTriggered", p, new { build = seat.skill.ToString(), seat.skillUses, seat.lastHeal, seat.nextAttack });
        }

        void ApplyHit(int p, bool aimed, bool skill, bool counter)
        {
            var attacker = State.seats[p];
            var target = State.seats[1-p];
            attacker.lastMeleeTick = State.combatTick;
            attacker.meleeTargetX = target.x;
            attacker.meleeTargetZ = target.z;
            int bonus = skill && attacker.skill == SkillBuild.Flame ? SkillBuilds.FlameBonus : 0;
            if (counter)
            {
                attacker.job.counterUntil = 0;
                bonus += SkillBuilds.CounterBonus;
                Record("SwordCounter", p, new { bonus });
            }
            DealDamage(p, Builds[p].damage + bonus, aimed, DamageSource.Melee);
        }

        enum DamageSource { Melee, Frost, Fireball, FireField, Burn }

        void DealDamage(int p, int amount, bool aimed, DamageSource source)
        {
            var target = State.seats[1-p];
            if (amount <= 0 || target.hp <= 0) return;
            int tick = State.combatTick;
            if (InsideGuard(target))
            {
                int reduced = Mathf.CeilToInt(amount * SkillBuilds.GuardMultiplier);
                if (target.job.blockTick < target.lastSkillTick)
                    target.job.counterUntil = tick + SkillBuilds.CounterWindow + 1;
                target.job.blockTick = tick;
                Record("ShieldBlock", 1-p, new { prevented = amount - reduced, source = source.ToString() });
                amount = reduced;
            }
            int damage = Math.Min(target.hp, amount);
            target.lastDamageTaken = target.lastImpactTick == tick ? target.lastDamageTaken + damage : damage;
            target.hp -= damage;
            target.lastImpactTick = tick;
            target.impactX = target.x;
            target.impactZ = target.z;
            target.aimedImpact = aimed;
            State.seats[p].recentUntil = tick + HitWindow + 1;
            if (source is DamageSource.Melee or DamageSource.Frost or DamageSource.Fireball)
            {
                memory[p].hits++;
                memory[1-p].taken++;
            }
            if (log != null) impacts.Add((p, damage, source.ToString()));
        }

        void ApplyAction(int p, Decision d, float distance, float after)
        {
            var s = State.seats[p];
            s.actualMove = d.actual;
            s.selected = d.selected == Move.UseSkill ? SkillBuilds.ActionLabel(s.skill) : Strategy.Label(d.selected);
            s.action = d.actual == Move.UseSkill ? SkillBuilds.ActionLabel(s.skill) : Strategy.Label(d.actual);
            s.rule = d.rule;
            if (d.actual == Move.BasicAttack)
                s.nextAttack = State.combatTick + Builds[p].interval;
            Record("Decision", p, new { s.hp, distance, distanceAfter = after, s.stage, s.stageReason, hitsDealt = memory[p].hits, hitsTaken = memory[p].taken, stageTicks = State.combatTick - memory[p].entered, rule = d.rule, selected = d.selected.ToString(), actual = d.actual.ToString() });
        }
    }
}
