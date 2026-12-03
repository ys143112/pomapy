using System;
using UnityEngine;

namespace Pomapy
{
    // Sent in the same snapshot as HP. All times are combat ticks, including on a dedicated server.
    [Serializable]
    public sealed class JobState
    {
        public int nextCast, castUntil, flightTicks, endFlight = -1, impactTick = -1, blockTick = -1, healTick = -1;
        public float fromX, fromZ, toX, toZ, impactX, impactZ;
        public int burnLeft, nextBurn, slowUntil, guardUntil, counterUntil;
    }

    public sealed partial class BattleSimulation
    {
        bool InsideGuard(Seat s) => State.combatTick < s.job.guardUntil;

        bool ZoneActive(Seat caster, SkillBuild kind)
        {
            return caster.skill == kind && caster.lastSkillTick >= 0 &&
                State.combatTick - caster.lastSkillTick < SkillBuilds.ZoneDuration;
        }

        bool InsideZone(Seat caster, Seat subject, SkillBuild kind)
        {
            if (!ZoneActive(caster, kind)) return false;
            float radius = kind == SkillBuild.FireField ? SkillBuilds.FieldRadius : SkillBuilds.GroveRadius;
            return (new Vector2(subject.x - caster.job.toX,
                subject.z - caster.job.toZ)).sqrMagnitude <= radius * radius;
        }

        static int FlightTicks(float distance) =>
            Math.Max(1, Mathf.CeilToInt(distance * Hz / SkillBuilds.BoltSpeed));

        static Vector2 CastPoint(SkillBuild skill, SkillTarget aim, Vector2 from, Vector2 enemy, Vector2 previousEnemyStep)
        {
            if (aim == SkillTarget.Self) return from;
            if (aim == SkillTarget.Enemy) return enemy;

            float range = SkillBuilds.Range(skill);
            Vector2 WithinReach(Vector2 point) =>
                from + Vector2.ClampMagnitude(InsideCourt(point) - from, range);
            Vector2 Lead(int ticks) => WithinReach(enemy + previousEnemyStep * ticks);
            if (skill == SkillBuild.FireField)
            {
                if (aim == SkillTarget.Between) return WithinReach((from + enemy) * .5f);
                if (aim == SkillTarget.EnemyLeft || aim == SkillTarget.EnemyRight)
                {
                    // Same caster-relative left as strafe. Coincident fighters have no lateral axis.
                    var toward = (enemy - from).normalized;
                    var left = new Vector2(-toward.y, toward.x);
                    float offset = aim == SkillTarget.EnemyLeft ? SkillBuilds.FieldRadius : -SkillBuilds.FieldRadius;
                    return WithinReach(enemy + left * offset);
                }
                return Lead(SkillBuilds.ZoneDelay);
            }

            // Find the earliest predicted position reachable after the throw. Both the search
            // horizon and the final point are bounded by this projectile's actual cast range.
            int maxFlight = FlightTicks(range);
            for (int flight = 1; flight < maxFlight; flight++)
            {
                var point = Lead(SkillBuilds.ThrowTicks + flight);
                if (FlightTicks(Vector2.Distance(from, point)) <= flight) return point;
            }
            return Lead(SkillBuilds.ThrowTicks + maxFlight);
        }

        // A ready, useful cast wins over the rule-selected action for this tick.
        // If the cast is ineligible, the caller continues the original action.
        internal static bool TryChooseAutomaticSkill(SkillBuild skill, Strategy.Observation view, Move ruleAction, out Vector2 target)
        {
            target = view.position;
            if (!view.skillReady || ruleAction is Move.EvadeProjectile or Move.ExitEnemyField) return false;
            switch (skill)
            {
                case SkillBuild.Pyromancer:
                case SkillBuild.Frost:
                    if (!view.inSkillRange) return false;
                    target = CastPoint(skill, SkillTarget.Lead, view.position, view.enemyPosition, view.previousEnemyStep);
                    return true;
                case SkillBuild.FireField:
                    if (!view.inSkillRange) return false;
                    target = InsideCourt(view.enemyPosition + view.previousEnemyStep * SkillBuilds.ZoneDelay);
                    return SkillBuilds.InRange(skill, Vector2.Distance(view.position, target));
                case SkillBuild.Grove:
                    return view.missingHp >= SkillBuilds.GroveAutoMissingHp;
                case SkillBuild.Knight:
                    return view.enemyInMeleeRange || (view.projectileInFlight && view.projectileOnCourse);
                default:
                    return false;
            }
        }

        void Cast(int p, Vector2 from, Vector2 target, bool automatic)
        {
            var s = State.seats[p];
            var job = s.job;
            int tick = State.combatTick;
            job.fromX = from.x;
            job.fromZ = from.y;
            job.toX = target.x;
            job.toZ = target.y;
            job.nextCast = tick + SkillBuilds.Cooldown(s.skill);
            s.lastSkillTick = tick;
            s.skillUses++;
            s.nextAttack = Math.Max(s.nextAttack, tick + 12);
            if (s.skill == SkillBuild.FireField || s.skill == SkillBuild.Grove) job.castUntil = tick + SkillBuilds.PlantTicks;
            if (SkillBuilds.Projectile(s.skill))
            {
                job.castUntil = tick + SkillBuilds.ThrowTicks;
                job.flightTicks = FlightTicks(Vector2.Distance(from, target));
                job.endFlight = -1;
            }
            if (s.skill == SkillBuild.Knight) job.guardUntil = tick + SkillBuilds.GuardTicks;
            string build = s.skill.ToString();
            Record("SkillCast", p, new { build, job.fromX, job.fromZ, job.toX, job.toZ, job.nextCast },
                logDetail: new { build, job.fromX, job.fromZ, job.toX, job.toZ, job.nextCast, automatic });
        }

        void AdvanceJobs(int p)
        {
            var s = State.seats[p];
            var target = State.seats[1-p];
            if (s.lastSkillTick >= 0 && SkillBuilds.Projectile(s.skill) && s.job.endFlight < 0)
                AdvanceBolt(p, s, target);
            if (PulseDue(s, target, SkillBuild.FireField))
                DealDamage(p, SkillBuilds.FieldDamage, false, DamageSource.FireField);
            if (target.job.burnLeft > 0 && State.combatTick >= target.job.nextBurn)
            {
                DealDamage(p, SkillBuilds.BurnDamage, false, DamageSource.Burn);
                target.job.burnLeft--;
                target.job.nextBurn += SkillBuilds.BurnPeriod;
            }
        }

        void AdvanceBolt(int p, Seat s, Seat target)
        {
            var j = s.job;
            int tick = State.combatTick, age = tick - s.lastSkillTick - SkillBuilds.ThrowTicks;
            if (age < 0) return;
            var from = new Vector2(j.fromX, j.fromZ);
            var to = new Vector2(j.toX, j.toZ);
            var before = Vector2.Lerp(from, to, (age - 1f) / j.flightTicks);
            var after = Vector2.Lerp(from, to, age / (float)j.flightTicks);
            // Sweep the relative motion of both the projectile and the moving animal.
            var offset = new Vector2(target.x - target.stepX, target.z - target.stepZ) - before;
            var delta = new Vector2(target.stepX, target.stepZ) - (after - before);
            float along = delta.sqrMagnitude > 0 ? Mathf.Clamp01(-Vector2.Dot(offset, delta) / delta.sqrMagnitude) : 0;
            bool hit = (offset + delta * along).sqrMagnitude <= SkillBuilds.BoltRadius * SkillBuilds.BoltRadius;
            if (!hit && age < j.flightTicks) return;
            j.endFlight = tick;
            if (!hit)
            {
                Record("ProjectileMiss", p, new { build = s.skill.ToString(), j.toX, j.toZ });
                return;
            }
            j.impactTick = tick;
            j.impactX = target.x;
            j.impactZ = target.z;
            if (s.skill == SkillBuild.Frost)
            {
                target.job.slowUntil = tick + SkillBuilds.SlowTicks + 1;
                DealDamage(p, SkillBuilds.FrostDamage, false, DamageSource.Frost);
            }
            else
            {
                target.job.burnLeft = SkillBuilds.BurnPulses;
                target.job.nextBurn = tick + SkillBuilds.BurnPeriod;
                DealDamage(p, SkillBuilds.FireImpact, false, DamageSource.Fireball);
            }
        }

        bool PulseDue(Seat s, Seat subject, SkillBuild kind)
        {
            int elapsed = State.combatTick - s.lastSkillTick - SkillBuilds.ZoneDelay;
            return elapsed >= 0 && elapsed % SkillBuilds.ZonePeriod == 0 && InsideZone(s, subject, kind);
        }

        void HealGrove(int p)
        {
            var s = State.seats[p];
            if (!PulseDue(s, s, SkillBuild.Grove) || s.hp == 0 || s.hp >= s.maxHp) return;
            s.lastHeal = Math.Min(s.maxHp - s.hp, SkillBuilds.GroveHeal);
            s.hp += s.lastHeal;
            s.job.healTick = State.combatTick;
            Record("GroveHeal", p, new { s.lastHeal, s.hp });
        }
    }
}
