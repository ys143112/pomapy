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

        bool InsideZone(Seat caster, Seat subject, SkillBuild kind)
        {
            if (caster.skill != kind || caster.lastSkillTick < 0) return false;
            int age = State.combatTick - caster.lastSkillTick;
            float radius = kind == SkillBuild.FireField ? SkillBuilds.FieldRadius : SkillBuilds.GroveRadius;
            return age < SkillBuilds.ZoneDuration && (new Vector2(subject.x - caster.job.toX,
                subject.z - caster.job.toZ)).sqrMagnitude <= radius * radius;
        }

        void Cast(int p, Vector2 from, Vector2 enemy)
        {
            var s = State.seats[p];
            var job = s.job;
            int tick = State.combatTick;
            var target = SkillBuilds.Range(s.skill) == 0 ? from : enemy;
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
                job.flightTicks = Math.Max(1, Mathf.CeilToInt(Vector2.Distance(from, target) * Hz / SkillBuilds.BoltSpeed));
                job.endFlight = -1;
            }
            if (s.skill == SkillBuild.Knight) job.guardUntil = tick + SkillBuilds.GuardTicks;
            Record("SkillCast", p, new { build = s.skill.ToString(), job.fromX, job.fromZ, job.toX, job.toZ, job.nextCast });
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
