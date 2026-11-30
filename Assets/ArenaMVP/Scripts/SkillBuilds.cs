using UnityEngine;

namespace Pomapy
{
    public enum SkillBuild { Basic, Flame, Tide, Lightning }

    internal static class SkillBuilds
    {
        public static readonly SkillBuild[] Options = { SkillBuild.Basic, SkillBuild.Flame, SkillBuild.Tide, SkillBuild.Lightning };
        public const int FlameBonus = 6, TideHeal = 4, TideWindow = 2 * MatchController.Hz, LightningRefund = 18;
        public const float ChargeDistance = 2.5f;

        public static string Name(SkillBuild build) => build switch {
            SkillBuild.Flame => "화염 강타", SkillBuild.Tide => "파도 반격",
            SkillBuild.Lightning => "번개 기동", _ => "기본형"
        };

        public static string Description(SkillBuild build) => build switch {
            SkillBuild.Flame => $"예고 공격을 맞히면 피해 +{FlameBonus}.",
            SkillBuild.Tide => $"피격 후 {TideWindow / MatchController.Hz}초 안에 반격을 맞히면 HP {TideHeal} 회복. 피격당 한 번.",
            SkillBuild.Lightning => $"{ChargeDistance}m 이동 후 적중하면 다음 공격이 {LightningRefund / (float)MatchController.Hz:0.##}초 빨라집니다.",
            _ => "동물의 기본 능력치로 싸웁니다."
        };

        public static bool Ready(Seat seat, int tick) => seat.skill switch {
            SkillBuild.Flame => true,
            SkillBuild.Tide => seat.lastImpactTick >= 0 && seat.lastImpactTick >= seat.lastSkillTick &&
                tick - seat.lastImpactTick <= TideWindow,
            SkillBuild.Lightning => seat.travelled - seat.lastDischargeDistance >= ChargeDistance,
            _ => false
        };

        public static string Example(SkillBuild build) => build switch {
            SkillBuild.Flame => "붙어서 방향을 고정하고 예고 공격해",
            SkillBuild.Tide => "가만히 기다리다가 한 대 맞으면 반격해",
            SkillBuild.Lightning => "상대를 왼쪽으로 돌다가 충전되면 붙어서 때려",
            _ => "붙어서 공격해"
        };

        public static string Status(Seat seat, int tick)
        {
            if (seat.skill == SkillBuild.Basic) return "";
            if (tick - seat.lastSkillTick <= 25)
                return seat.skill == SkillBuild.Tide ? $"회복 +{seat.lastHeal}" : "발동!";
            if (seat.skill == SkillBuild.Lightning && !Ready(seat, tick))
                return $"{Mathf.Max(0, seat.travelled - seat.lastDischargeDistance):0.0}/{ChargeDistance}m";
            return Ready(seat,tick) ? "준비" : "피격 대기";
        }
    }
}
