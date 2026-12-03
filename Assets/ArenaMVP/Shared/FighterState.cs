using System;

namespace Pomapy
{
    // FighterState part of a seat: the animal on the field. BattleSimulation owns these values.
    [Serializable]
    public partial class Seat
    {
        public string animalId, animalName;
        public float? meleeRange;
        public SkillBuild skill;
        public int lastSkillTick = -1000, skillUses, lastHeal;
        public float lastDischargeDistance;
        public int hp, maxHp, nextAttack, recentUntil, rule;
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
        public string action = "대기", selected = "", comparison = "";

        public int TicksSinceStrike(int tick) => tick - lastMeleeTick;
    }
}
