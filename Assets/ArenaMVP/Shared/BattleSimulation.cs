using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Pomapy
{
    // Battle side: one combat tick for both fighters (decide, move, strike, skills, damage) and its Outcome.
    // Reads the confirmed strategies from the match; never changes the match phase (E3 G04).
    public sealed partial class BattleSimulation
    {
        const int Hz = MatchController.Hz, Limit = MatchController.Limit, HitWindow = MatchController.HitWindow, WindupTicks = MatchController.WindupTicks;
        const float AimHalfAngle = MatchController.AimHalfAngle;
        readonly MatchController match;
        readonly List<(int player, int damage, string source)> impacts = new List<(int, int, string)>(6);
        readonly Strategy.Memory[] memory = new Strategy.Memory[2];
        readonly bool[] startAfterStrike = new bool[2];
        readonly Vector2[] wallHeading = new Vector2[2];
        MatchState State => match.State;
        FighterBuild[] Builds => match.Builds;
        readonly List<BattleEvent> events = new List<BattleEvent>();

        // Every battle record is also an event for the clients, except the per-tick decision trace.
        void Record(string name, int p, object detail)
        {
            match.Record(name, p, detail);
            if (name == "Decision") return;
            if (events.Count >= 256) events.RemoveAt(0); // shortcut: drops the oldest if nobody drains; fine for a 2-player view.
            events.Add(new BattleEvent { tick = State.combatTick, player = p, kind = name, detail = detail });
        }

        // Events since the last call, oldest first.
        public BattleEvent[] TakeEvents()
        {
            var taken = events.ToArray();
            events.Clear();
            return taken;
        }

        public BattleSimulation(MatchController match) { this.match = match; }

        public void Reset()
        {
            impacts.Clear();
            events.Clear();
            for (int p = 0; p < 2; p++)
            {
                memory[p] = new Strategy.Memory();
                startAfterStrike[p] = false;
                wallHeading[p] = Vector2.zero;
            }
        }

        // A newly confirmed strategy starts now, or right after the strike that was already winding up.
        public void ApplyStrategy(int p)
        {
            startAfterStrike[p] = State.seats[p].windupUntil >= 0;
            if (!startAfterStrike[p]) StartStrategy(p);
        }

        struct Decision
        {
            public Move selected, actual;
            public int rule;
            public Strategy.Intent intent;
            public SkillTarget target;
            public float approachRange;
            public Vector2 previousEnemyStep;
        }

        void StartStrategy(int p)
        {
            memory[p].Enter(0, State.combatTick, State.seats[p].travelled, "작전 시작");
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
            var position = new Vector2(s.x, s.z);
            var previousPosition = position - new Vector2(s.stepX, s.stepZ);
            // Measure the enemy's last displacement against our stationary, previous position.
            var enemyOffset = new Vector2(enemy.x, enemy.z) - previousPosition;
            var previousEnemyOffset = enemyOffset - new Vector2(enemy.stepX, enemy.stepZ);
            int tick = State.combatTick;
            bool Recent(int eventTick) => eventTick >= 0 && eventTick <= tick && tick - eventTick <= HitWindow;
            var observation = new Strategy.Observation {
                hpRatio = (double)s.hp / s.maxHp, enemyHpRatio = (double)enemy.hp / enemy.maxHp, distance = distance, tick = tick,
                centerDistance = position.magnitude, wallDistance = Mathf.Min(CourtHalfWidth - Mathf.Abs(s.x), CourtHalfDepth - Mathf.Abs(s.z)),
                travelled = s.travelled,
                recentHit = tick < s.recentUntil, recentMiss = Recent(s.lastMiss), recentDamage = Recent(s.lastImpactTick) && s.lastDamageTaken > 0,
                enemyMissedStrike = Recent(enemy.lastMiss),
                enemyMissedProjectile = SkillBuilds.Projectile(enemy.skill) && Recent(enemy.job.endFlight) && enemy.job.endFlight != enemy.job.impactTick,
                attackReady = attackReady, skillReady = SkillBuilds.Ready(s, tick),
                inSkillRange = SkillBuilds.InRange(s.skill, distance),
                inEnemyFire = InsideZone(enemy, s, SkillBuild.FireField),
                enemyInOwnFire = InsideZone(s, enemy, SkillBuild.FireField),
                incomingBolt = SkillBuilds.Projectile(enemy.skill) && enemy.lastSkillTick >= 0 && enemy.job.endFlight < 0,
                projectileOnCourse = ProjectileOnCourse(enemy, position),
                inOwnGrove = InsideZone(s, s, SkillBuild.Grove), ownGroveActive = ZoneActive(s, SkillBuild.Grove),
                counterReady = s.job.counterUntil > tick, enemyGuarding = InsideGuard(enemy),
                enemyClosing = enemy.closing, enemyRetreating = enemyOffset.magnitude > previousEnemyOffset.magnitude + .001f,
                enemyWindingUp = enemy.windupUntil >= tick, enemyInMeleeRange = distance <= Builds[1-p].range + .00001f
            };
            Strategy.Intent intent = null;
            Move selected;
            int rule;
            if (match.Active(p).HasStages)
            {
                intent = match.Active(p).Evaluate(observation,memory[p],out s.stage,out rule);
                s.stageReason = memory[p].reason;
                selected = intent.Choose(distance,canAttack);
            }
            else selected = match.Active(p).Select(observation.hpRatio,distance,observation.recentHit,out rule,attackReady);
            var d = new Decision {
                selected = selected, rule = rule, intent = intent,
                target = intent != null && intent.configuredAttack ? intent.target : SkillBuilds.DefaultTarget(s.skill)
            };
            if (!Strategy.Permitted(selected,b) || s.windupUntil >= 0 || s.job.castUntil > State.combatTick)
                d.actual = Move.Wait;
            else
                d.actual = Strategy.ResolveMove(intent, selected, b, observation, out d.approachRange);
            return d;
        }

        const float CourtHalfWidth = 6f;
        internal const float CourtHalfDepth = 4f;
        internal static readonly double CourtRadius = Math.Sqrt(CourtHalfWidth * CourtHalfWidth + CourtHalfDepth * CourtHalfDepth);
        static float CombatDistance(Vector2 delta) => Mathf.Round(delta.magnitude * 10000f) / 10000f;
        static Vector2 InsideCourt(Vector2 position) =>
            new Vector2(Mathf.Clamp(position.x,-CourtHalfWidth,CourtHalfWidth), Mathf.Clamp(position.y,-CourtHalfDepth,CourtHalfDepth));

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

        static bool IsDisengage(Move move) => move == Move.DisengageLeft || move == Move.DisengageRight;

        Vector2 DisengagePosition(int p, Vector2 start, Vector2 toward, Vector2 opponent, Move move, float step)
        {
            float side = move == Move.DisengageLeft ? 1f : -1f;
            var tangent = new Vector2(-toward.y, toward.x) * side;
            var direction = (tangent - toward).normalized;
            var desired = start + direction * step;
            var clipped = InsideCourt(desired);
            if (Mathf.Abs(desired.x) < CourtHalfWidth && Mathf.Abs(desired.y) < CourtHalfDepth)
            {
                wallHeading[p] = Vector2.zero;
                return desired;
            }
            if (wallHeading[p] == Vector2.zero)
            {
                // Keep the requested component that is free along the wall.
                if (clipped != start) return clipped;
                if (clipped.x != desired.x && clipped.y != desired.y)
                {
                    // Both axes are blocked at a corner. Choose the exit farther from the opponent.
                    var exitX = new Vector2(-Mathf.Sign(direction.x), 0);
                    var exitZ = new Vector2(0, -Mathf.Sign(direction.y));
                    var away = start - opponent;
                    wallHeading[p] = Vector2.Dot(exitX, away) >= Vector2.Dot(exitZ, away) ? exitX : exitZ;
                }
            }
            // Keep a blocked corner's exit until the requested diagonal opens into the court.
            return RetreatPosition(p, start, direction, opponent, step);
        }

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
            if (d.actual != s.actualMove || (d.actual != Move.Retreat && !IsDisengage(d.actual))) wallHeading[p] = Vector2.zero;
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
                float gap = Mathf.Max(0, distance - d.approachRange);
                float step = Mathf.Min(maxStep, Strategy.ClosesToRange(other) ? gap * 0.5f : gap);
                end = InsideCourt(start + toward * step);
            }
            else if (d.actual == Move.Retreat) end = RetreatPosition(p, start, -toward, opponent, maxStep);
            else if (IsStrafe(d.actual)) end = StrafePosition(start, opponent, toward, d.actual, other, maxStep);
            else if (IsDisengage(d.actual)) end = DisengagePosition(p, start, toward, opponent, d.actual, maxStep);
            else if (!TryTacticalStep(p, d, other, start, opponent, toward, maxStep, out end)) return;
            if (end == start) d.actual = Move.Wait;
            var displacement = end - start;
            s.stepX = displacement.x;
            s.stepZ = displacement.y;
            s.travelled += displacement.magnitude;
            s.x = end.x;
            s.z = end.y;
        }

        // Pursuit can use the opponent's displacement once both moves have been chosen.
        // A caster closing only to skill range yields ground to a simultaneous closer approach.
        static bool ApproachAfter(Decision follower, Decision leader) => follower.actual == Move.Approach &&
            (leader.actual == Move.Retreat || IsDisengage(leader.actual) ||
             (leader.actual == Move.Approach && follower.selected == Move.UseSkill && follower.approachRange > leader.approachRange));

        void MovePair(int first, ref Decision lead, ref Decision follow, Vector2 start, Vector2 otherStart, Vector2 toward, float distance)
        {
            var leadMove = lead.actual;
            bool updatePursuit = ApproachAfter(follow, lead);
            ApplyMotion(first, ref lead, follow.actual, toward, otherStart, distance);
            if (updatePursuit)
            {
                var runner = State.seats[first];
                start = new Vector2(runner.x,runner.z);
                var delta = otherStart - start;
                distance = delta.magnitude;
                if (distance > 0) toward = delta / distance;
                leadMove = Move.Wait; // The gap already includes all movement from the leader.
            }
            ApplyMotion(1-first, ref follow, leadMove, -toward, start, distance);
        }



        // Battle side: advances one tick and reports the outcome; never changes the phase.
        public Outcome Step()
        {
            if (State.phase != Phase.Fighting) return Outcome.Continue;
            var a = State.seats[0];
            var b = State.seats[1];
            var startA = new Vector2(a.x, a.z);
            var startB = new Vector2(b.x, b.z);
            var previousStepA = new Vector2(a.stepX, a.stepZ);
            var previousStepB = new Vector2(b.stepX, b.stepZ);
            var delta = startB - startA;
            // Round sub-millimetre floating noise at threshold boundaries.
            float distance = CombatDistance(delta);
            var direction = delta.sqrMagnitude == 0 ? Vector2.right : delta.normalized;
            var da = Decide(0, distance);
            var db = Decide(1, distance);
            // Keep the last observed movement even after the first seat takes its new step.
            da.previousEnemyStep = previousStepB;
            db.previousEnemyStep = previousStepA;
            if (ApproachAfter(da, db))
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
            if (da.actual == Move.UseSkill) Cast(0, startA, startB, previousStepB, da.target);
            if (db.actual == Move.UseSkill) Cast(1, startB, startA, previousStepA, db.target);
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
            bool hit = CombatDistance(offset) <= Builds[p].range + .00001f && (offset.sqrMagnitude < .000001f ||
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
            impacts.Add((p, damage, source.ToString()));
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
