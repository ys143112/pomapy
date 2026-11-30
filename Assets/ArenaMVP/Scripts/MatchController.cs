using System;
using System.Linq;
using UnityEngine;

namespace Pomapy
{
    public enum Phase { InitialInput, Fighting, Editing, Finished }

    [Serializable]
    public class Seat
    {
        public int hp, maxHp, nextAttack, recentUntil, chances = 2, revision, rule;
        public int lastDamageTaken, windupUntil = -1, lastMiss = -1000;
        public float aimX, aimZ;
        public bool closing;
        public string stage = "", stageReason = "";
        public float x, z;
        public bool ready, pending, valid;
        public string text = "", active = "", preview = "", error = "", action = "대기", selected = "", comparison = "";

        public int TicksSinceStrike(int tick) => recentUntil == 0 ? int.MaxValue : tick - recentUntil + MatchController.HitWindow + 1;
    }

    [Serializable]
    public class MatchState
    {
        public string matchId;
        public int phaseId, combatTick, requester = -1;
        public Phase phase;
        public Seat[] seats;
        public string result = "";
    }

    public sealed class MatchController
    {
        public const int Hz = 50, Limit = 1500, HitWindow = 25;
        public MatchState State { get; private set; }
        public readonly FighterBuild[] Builds;
        readonly Strategy[] draft = new Strategy[2], active = new Strategy[2];
        public const int WindupTicks = 15;
        const float AimHalfAngle = 15f;
        readonly Strategy.Memory[] memory = new Strategy.Memory[2];
        readonly Vector2[] wallHeading = new Vector2[2];
        readonly Action<MatchState,string,int,object> log;

        public MatchController(FighterBuild a, FighterBuild b, Action<MatchState,string,int,object> logger = null)
        {
            Builds = new[] { a.Copy(), b.Copy() };
            log = logger;
            Reset();
        }

        public void Reset()
        {
            State = new MatchState { matchId = Guid.NewGuid().ToString("N"), seats = new Seat[2] };
            for (int p = 0; p < 2; p++)
            {
                State.seats[p] = new Seat { hp = Builds[p].maxHp, maxHp = Builds[p].maxHp, x = p == 0 ? -3 : 3 };
                draft[p] = active[p] = null;
                memory[p] = new Strategy.Memory();
                wallHeading[p] = Vector2.zero;
            }
            Record("MatchStarted", -1, new { builds = Builds });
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
                s.revision = 0;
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
            s.revision = revision;
            s.text = text;
            s.pending = true;
            s.valid = false;
            s.preview = s.error = "";
            draft[p] = null;
            Record("InterpretRequested", p, new { draftRevision = revision, text });
            return true;
        }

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
                        memory[i].Enter(0, State.combatTick, "작전 시작");
                        State.seats[i].windupUntil = -1;
                        State.seats[i].stage = State.seats[i].stageReason = "";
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

        Decision Decide(int p, float distance)
        {
            var s = State.seats[p];
            var b = Builds[p];
            bool attackReady = State.combatTick >= s.nextAttack;
            bool canAttack = distance <= b.range + .00001f && attackReady;
            var observation = new Strategy.Observation {
                hpRatio = (double)s.hp / s.maxHp, distance = distance, tick = State.combatTick,
                recentHit = State.combatTick < s.recentUntil, attackReady = attackReady,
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
            var actual = !Strategy.Permitted(selected,b) || s.windupUntil >= 0 || (striking && !canAttack) ||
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
            Vector2 end;
            if (d.intent != null && d.intent.band && d.actual != Move.Wait && d.actual != Move.BasicAttack)
            {
                // Share one speed budget between radius correction and orbiting.
                float error = distance - Mathf.Clamp(distance,d.intent.min,d.intent.max);
                float speed = error < 0 ? b.retreat : b.approach;
                float radial = Mathf.Clamp(error,-speed / Hz,speed / Hz);
                if (radial > 0) radial = Mathf.Min(radial, Mathf.Max(0,distance-b.range));
                if (IsStrafe(d.actual))
                {
                    radial = Mathf.Clamp(radial,-.8f*b.retreat/Hz,.8f*b.approach/Hz);
                    float fraction = speed > 0 ? radial * Hz / speed : 0;
                    float lateral = b.approach / Hz * Mathf.Sqrt(Mathf.Max(0,1-fraction*fraction));
                    end = StrafePosition(start + toward*radial,opponent,toward,d.actual,other,lateral);
                }
                else if (radial < 0) end = RetreatPosition(p,start,-toward,opponent,-radial);
                else end = InsideCourt(start + toward*radial);
            }
            else if (d.actual == Move.Approach)
            {
                float gap = Mathf.Max(0, distance - b.range);
                float step = Mathf.Min(b.approach / Hz, other == Move.Approach ? gap * 0.5f : gap);
                end = InsideCourt(start + toward * step);
            }
            else if (d.actual == Move.Retreat) end = RetreatPosition(p, start, -toward, opponent, b.retreat / Hz);
            else if (IsStrafe(d.actual)) end = StrafePosition(start, opponent, toward, d.actual, other, b.approach / Hz);
            else return;
            if (end == start) d.actual = Move.Wait;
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

        public void Step()
        {
            if (State.phase != Phase.Fighting) return;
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
            if (b.hp == 10 && b.maxHp == 40 && b.comparison == "")
                b.comparison = $"HP 10/40 · {Strategy.Label(db.actual)} · {distance:0.00} → {after:0.00}m";
            a.closing = Vector2.Distance(new Vector2(a.x,a.z),startB) < distance - .001f;
            b.closing = Vector2.Distance(new Vector2(b.x,b.z),startA) < distance - .001f;
            ApplyAction(0, da, distance, after);
            ApplyAction(1, db, distance, after);
            bool hitA = ResolveStrike(0,da.actual,direction);
            bool hitB = ResolveStrike(1,db.actual,-direction);
            if (hitA) ApplyHit(0);
            if (hitB) ApplyHit(1);
            if (hitA) RecordHit(0);
            if (hitB) RecordHit(1);
            State.combatTick++;
            if (a.hp == 0 && b.hp == 0) State.result = "무승부 · 동시 탈락";
            else if (a.hp == 0) State.result = "고양이 승리 · 강아지 탈락";
            else if (b.hp == 0) State.result = "강아지 승리 · 고양이 탈락";
            else if (State.combatTick >= Limit) State.result = "무승부 · 제한 시간";
            if (State.result != "")
            {
                State.phase = Phase.Finished;
                Record("MatchEnded", -1, new { reason = State.result, fighters = State.seats });
            }
        }

        bool ResolveStrike(int p, Move move, Vector2 aim)
        {
            var seat = State.seats[p];
            if (move == Move.BasicAttack) return true;
            if (move == Move.AimedStrike)
            {
                seat.aimX = aim.x;
                seat.aimZ = aim.y;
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

        void ApplyHit(int p)
        {
            State.seats[p].recentUntil = State.combatTick + HitWindow + 1;
            memory[p].hits++;
            memory[1-p].taken++;
            TakeHit(State.seats[1-p],Builds[p].damage);
        }
        void RecordHit(int p) => Record("Hit",p,new { damage = Builds[p].damage, hpA = State.seats[0].hp, hpB = State.seats[1].hp });

        static void TakeHit(Seat target, int damage)
        {
            target.lastDamageTaken = Math.Min(target.hp, damage);
            target.hp -= target.lastDamageTaken;
        }

        void ApplyAction(int p, Decision d, float distance, float after)
        {
            var s = State.seats[p];
            s.selected = Strategy.Label(d.selected);
            s.action = Strategy.Label(d.actual);
            s.rule = d.rule;
            if (d.actual == Move.BasicAttack)
                s.nextAttack = State.combatTick + Builds[p].interval;
            Record("Decision", p, new { s.hp, distance, distanceAfter = after, s.stage, s.stageReason, hitsDealt = memory[p].hits, hitsTaken = memory[p].taken, stageTicks = State.combatTick - memory[p].entered, rule = d.rule, selected = d.selected.ToString(), actual = d.actual.ToString() });
        }
    }
}
