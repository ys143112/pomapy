using System;
using UnityEngine;

namespace Pomapy
{
    public enum SkillBuild { Basic, Flame, Tide, Lightning, Pyromancer, FireField, Frost, Grove, Knight }
    public enum SkillTarget { Enemy, Lead, Self, Between, EnemyLeft, EnemyRight }
    public enum AimAnchor { Self, Enemy, Between }
    public enum AimDirection { TowardEnemy, AwayFromEnemy, Left, Right, EnemyTravel, EnemyTravelBack }

    public static class SkillBuilds
    {
        public static readonly SkillBuild[] Options = (SkillBuild[])Enum.GetValues(typeof(SkillBuild));
        public const int FlameBonus = 11, TideHeal = 5, TideWindow = 2 * MatchController.Hz;
        public const float ChargeDistance = 2f, LightningRefundFraction = .25f;
        public const int FireImpact = 20, BurnDamage = 5, BurnPulses = 4, BurnPeriod = 35;
        public const int FrostDamage = 14, SlowTicks = 100, GuardTicks = 80, CounterWindow = 150, CounterBonus = 17;
        public const float FrostSpeed = .70f, GuardMultiplier = .50f;
        public const int FieldDamage = 10, GroveHeal = 10, GroveAutoMissingHp = 2 * GroveHeal, ZonePeriod = 40, ZonePulses = 5;
        public const int ThrowTicks = 10, PlantTicks = 14;
        public const int ZoneDelay = 28, ZoneDuration = ZoneDelay + (ZonePulses - 1) * ZonePeriod + 1;
        public const float FieldRadius = 1.95f, GroveRadius = 1.85f, BoltRadius = .52f, BoltSpeed = 6f;

        public static bool Active(SkillBuild build) => build == SkillBuild.Pyromancer || build == SkillBuild.FireField ||
            build == SkillBuild.Frost || build == SkillBuild.Grove || build == SkillBuild.Knight;
        public static bool Projectile(SkillBuild build) => build == SkillBuild.Pyromancer || build == SkillBuild.Frost;
        public static bool SupportsOffsetTarget(SkillBuild build) => build == SkillBuild.FireField || Projectile(build);
        public static double MaxAimOffset => 2 * BattleSimulation.CourtRadius;
        public static SkillTarget DefaultTarget(SkillBuild build) =>
            Range(build) > 0 ? SkillTarget.Enemy : SkillTarget.Self;

        public static SkillTarget[] SupportedTargets(SkillBuild build)
        {
            if (build == SkillBuild.FireField) return new[] {
                SkillTarget.Enemy, SkillTarget.Lead, SkillTarget.Self, SkillTarget.Between, SkillTarget.EnemyLeft, SkillTarget.EnemyRight
            };
            if (Projectile(build)) return new[] { SkillTarget.Enemy, SkillTarget.Lead };
            if (Active(build)) return new[] { SkillTarget.Self };
            return Array.Empty<SkillTarget>();
        }

        public static string TargetLabel(SkillTarget target) => target switch {
            SkillTarget.Enemy => "상대 현재 위치", SkillTarget.Lead => "상대 예상 진로",
            SkillTarget.Self => "내 위치", SkillTarget.Between => "나와 상대 사이의 중간 지점",
            SkillTarget.EnemyLeft => "내가 상대를 바라볼 때 상대 왼쪽 옆", SkillTarget.EnemyRight => "내가 상대를 바라볼 때 상대 오른쪽 옆",
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
        public static float Range(SkillBuild build) => build switch {
            SkillBuild.Pyromancer => 5, SkillBuild.FireField => 4.5f, SkillBuild.Frost => 5.5f, _ => 0
        };
        // For a midpoint cast, the enemy can be twice as far away as the placement point.
        public static float MaxEnemyDistance(SkillBuild build, SkillTarget target) =>
            build == SkillBuild.FireField && target == SkillTarget.Between ? Range(build) * 2f : Range(build);
        public static bool InRange(SkillBuild build, double distance) =>
            Active(build) && (Range(build) == 0 || distance <= Range(build) + .00001);
        public static int Cooldown(SkillBuild build) => build switch {
            SkillBuild.Pyromancer => 275, SkillBuild.FireField => 325, SkillBuild.Frost => 250,
            SkillBuild.Grove => 450, SkillBuild.Knight => 300, _ => 0
        };
        public static string Name(SkillBuild build) => build switch {
            SkillBuild.Flame => "화염 강타", SkillBuild.Tide => "파도 반격", SkillBuild.Lightning => "번개 기동",
            SkillBuild.Pyromancer => "화염술사", SkillBuild.FireField => "화산술사", SkillBuild.Frost => "서리술사",
            SkillBuild.Grove => "숲지기", SkillBuild.Knight => "방패기사", _ => "기본형"
        };
        public static string ActionLabel(SkillBuild build) => build switch {
            SkillBuild.Pyromancer => "화염탄 투척", SkillBuild.FireField => "불장판 설치",
            SkillBuild.Frost => "서리창 발사", SkillBuild.Grove => "치유 지대 설치",
            SkillBuild.Knight => "방패 들기", _ => Name(build)
        };
        public static string Description(SkillBuild build) => build switch {
            SkillBuild.Flame => $"예고 공격 적중 시 피해 +{FlameBonus}.",
            SkillBuild.Tide => $"피격 후 2초 안에 반격 적중 시 HP {TideHeal} 회복.",
            SkillBuild.Lightning => $"{ChargeDistance}m 이동 후 공격 적중 시 기본 공격 간격의 {LightningRefundFraction:0%}만큼 남은 재사용 시간이 줄어듭니다.",
            SkillBuild.Pyromancer => $"화염탄 적중 시 피해 {FireImpact}. 이어서 화상이 {BurnDamage}씩 {BurnPulses}회 적용됩니다.",
            SkillBuild.FireField => $"지정 위치에 반경 {FieldRadius}m 불장판. 안에 있는 적에게 {FieldDamage}씩 최대 {ZonePulses}회.",
            SkillBuild.Frost => $"서리창 적중 시 피해 {FrostDamage}. {SlowTicks / (float)MatchController.Hz:0.#}초간 적 이동 속도 {1f - FrostSpeed:0%} 감소.",
            SkillBuild.Grove => $"발밑에 반경 {GroveRadius}m 치유 지대. 안에 머무르면 HP {GroveHeal}씩 최대 {ZonePulses}회 회복.",
            SkillBuild.Knight => $"{GuardTicks / (float)MatchController.Hz:0.#}초간 받는 피해 {1f - GuardMultiplier:0%} 감소. 첫 방어 후 {CounterWindow / (float)MatchController.Hz:0.#}초 내 다음 근접 공격 피해 +{CounterBonus}.",
            _ => "동물의 기본 공격과 이동 능력을 사용합니다."
        };
        public static bool Ready(Seat seat, int tick) => seat.skill switch {
            SkillBuild.Flame => true,
            SkillBuild.Tide => seat.lastImpactTick >= 0 && seat.lastImpactTick >= seat.lastSkillTick &&
                tick - seat.lastImpactTick <= TideWindow,
            SkillBuild.Lightning => seat.travelled - seat.lastDischargeDistance >= ChargeDistance,
            _ => Active(seat.skill) && tick >= seat.job.nextCast
        };
        public static string Example(SkillBuild build) => build switch {
            SkillBuild.Flame => "붙어서 방향을 고정하고 예고 공격해",
            SkillBuild.Tide => "가만히 기다리다가 한 대 맞으면 반격해",
            SkillBuild.Lightning => "상대를 왼쪽으로 돌다가 충전되면 붙어서 때려",
            SkillBuild.Pyromancer => "상대가 움직이는 방향으로 2m 앞에 화염탄을 던져. 안 닿으면 적 불장판을 피해 사거리까지 접근해",
            SkillBuild.FireField => "우리 사이에 불장판을 깔고, 다시 쓸 때까지 오른쪽 뒤로 빠져",
            SkillBuild.Frost => "서리창을 던지고 재사용을 기다리는 동안 거리를 벌려",
            SkillBuild.Grove => "체력이 70% 아래면 치유 지대를 깔아. 지대가 남아 있으면 안으로 돌아가서 기다리고, 그 밖에는 붙어서 싸워",
            SkillBuild.Knight => "다가오는 적이 2m 안에 들어오면 방패를 들고 붙어서 검으로 반격해",
            _ => "붙어서 공격해"
        };
        public static string Status(Seat seat, int tick)
        {
            string status = "";
            if (Active(seat.skill))
            {
                if (seat.job.counterUntil > tick) status = "반격 준비";
                else if (seat.job.guardUntil > tick) status = "방패 방어";
                else if (seat.skill == SkillBuild.Grove && seat.job.healTick >= 0 && tick - seat.job.healTick < 25)
                    status = $"회복 +{seat.lastHeal}";
                else status = Ready(seat, tick) ? "준비" : $"재사용 {(seat.job.nextCast - tick) / (float)MatchController.Hz:0.0}초";
            }
            else if (seat.skill != SkillBuild.Basic)
            {
                if (tick - seat.lastSkillTick <= 25) status = seat.skill == SkillBuild.Tide ? $"회복 +{seat.lastHeal}" : "발동!";
                else if (seat.skill == SkillBuild.Lightning && !Ready(seat, tick))
                    status = $"{Mathf.Max(0, seat.travelled - seat.lastDischargeDistance):0.0}/{ChargeDistance}m";
                else status = Ready(seat,tick) ? "준비" : "피격 대기";
            }
            if (seat.job.burnLeft > 0) status += "  ·  화상";
            if (seat.job.slowUntil > tick) status += "  ·  둔화";
            return status;
        }
    }
}
