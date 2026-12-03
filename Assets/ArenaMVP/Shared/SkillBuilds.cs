using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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
        public static string Recommendation(string animalId, SkillBuild build) => RecommendedPlan(animalId, build).Text;

        internal static (string Text, string Json) RecommendedPlan(string animalId, SkillBuild build)
        {
            var rules = new JArray();
            var sentences = new List<string>();
            bool cat = animalId == "cat";
            bool aimed = build == SkillBuild.Flame;
            bool rangedCat = cat && Range(build) > 0;
            string attack = aimed ? "예고 공격해" : "기본 공격해";

            void Add(string sentence, JToken action, params JArray[] guards)
            {
                sentences.Add(sentence);
                var conditions = new JArray();
                foreach (var guard in guards) conditions.Add(guard);
                rules.Add(new JObject { ["all"] = conditions, ["do"] = action });
            }

            JArray When(string sensor, bool value = true) => new JArray(sensor, "==", value);
            JObject Attack(bool approach) => new JObject {
                ["action"] = aimed ? "AimedStrike" : "BasicAttack",
                ["onOutOfRange"] = approach ? "Approach" : "Wait"
            };
            JObject Cast(SkillTarget target) => new JObject { ["action"] = "UseSkill", ["target"] = target.ToString() };
            JObject Utility(string style, params string[] candidates) => new JObject {
                ["utility"] = new JObject { ["style"] = style, ["candidates"] = new JArray(candidates) }
            };

            if (rangedCat)
            {
                Add("상대가 예고 공격을 준비하면 후퇴해.", "Retreat", When("enemyWindingUp"));
                Add("그 밖에는 안전을 우선해 거리 조절과 기본 공격을 상황에 맡겨. 스킬은 쓸 수 있을 때 써.",
                    Utility("Cautious", "KeepDistance", "BasicAttack", "Approach", "Wait"));
            }
            else
            {
                switch (build)
                {
                    case SkillBuild.Tide:
                        Add("피격 후 반격 회복이 가능하면 물러나지 말고 기본 공격으로 반격해.", Attack(true), When("skillReady"));
                        break;
                    case SkillBuild.Pyromancer:
                    case SkillBuild.Frost:
                        Add($"{ActionLabel(build)}은 스킬이 준비되고 상대가 스킬 사거리 안에 있을 때 예상 진로에 시전해.",
                            Cast(SkillTarget.Lead), When("skillReady"), When("inSkillRange"));
                        break;
                    case SkillBuild.FireField:
                        Add("불장판이 준비됐고 상대가 스킬 사거리 안에 있으면 나와 상대 사이에 깔아.",
                            Cast(SkillTarget.Between), When("skillReady"), When("inSkillRange"));
                        break;
                    case SkillBuild.Grove:
                        Add($"체력이 {GroveAutoMissingHp} 이상 줄고 스킬이 준비되면 발밑에 치유 지대를 깔아.",
                            Cast(SkillTarget.Self), When("skillReady"), new JArray("missingHp", ">=", GroveAutoMissingHp));
                        Add("치유 지대가 남아 있는데 밖에 있으면 안으로 돌아와.", "ReturnToGrove",
                            When("ownGroveActive"), When("inOwnGrove", false));
                        Add("치유 지대 안에서는 기본 공격 사거리에 들어온 상대만 때려.", Attack(false), When("inOwnGrove"));
                        break;
                    case SkillBuild.Knight:
                        Add("방패가 준비됐고 상대가 나를 기본 공격으로 때릴 수 있는 거리에 들어오면 방패를 들어.",
                            Cast(SkillTarget.Self), When("skillReady"), When("enemyInMeleeRange"));
                        break;
                }

                if (cat) Add("내 공격이 적중한 직후에는 잠깐 후퇴해.", "Retreat", When("recentHit"));
                if (build == SkillBuild.Lightning)
                {
                    Add("충전이 안 됐으면 상대 주위를 왼쪽으로 돌아.", "StrafeLeft", When("skillReady", false));
                    Add("충전됐으면 접근, 기본 공격, 대기 중 무엇을 할지 상황에 맡겨.",
                        Utility("Balanced", "Approach", "BasicAttack", "Wait"));
                }
                else
                {
                    var engage = animalId switch {
                        "cat" => $"내 기본 공격 사거리 안이면 {attack}. 사거리 밖이면 접근해.",
                        "chicken" => $"내 기본 공격 사거리 안이면 {attack}. 사거리 밖이면 접근해. 재사용 중이면 기다려.",
                        "llama" => $"내 기본 공격이 닿는 거리까지만 접근해서 {attack}.",
                        "pig" => $"내 기본 공격 사거리까지 접근해서 {attack}. 상대가 사거리 밖으로 나가면 다시 접근해.",
                        "cow" => $"내 기본 공격 사거리까지 접근해. 공격이 준비되면 {attack}. 재사용 중이면 기다려.",
                        "elephant" => $"내 기본 공격이 닿자마자 멈추고 {attack}. 상대가 사거리 안에 있으면 더 쫓지 마.",
                        _ => $"내 기본 공격 사거리까지 접근해서 {attack}."
                    };
                    Add(sentences.Count == 0 ? engage : $"그 밖에는 {engage}", Attack(true));
                }
            }

            var plan = new JObject {
                ["version"] = 2, ["global"] = new JArray(),
                ["stages"] = new JArray(new JObject {
                    ["name"] = "추천 전략", ["next"] = new JArray(), ["rules"] = rules
                })
            };
            if (Active(build)) plan["skillPolicy"] = rangedCat ? "Auto" : "Explicit";
            return (string.Join(" ", sentences), plan.ToString(Formatting.None));
        }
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
