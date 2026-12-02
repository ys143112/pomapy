using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Pomapy
{
    public sealed partial class Strategy
    {
        internal enum MovementCandidate { EvadeProjectile, ExitEnemyField, BasicAttack, KeepDistance, Approach, Wait }
        internal enum MovementStyle { Balanced, Aggressive, Cautious }

        internal readonly struct MovementDecision
        {
            public readonly MovementCandidate? candidate;
            public readonly Move move;
            public readonly float approachRange;
            public readonly float? retreatRange;
            public readonly float score;

            public MovementDecision(MovementCandidate? candidate, Move move, float approachRange, float? retreatRange, float score)
            {
                this.candidate = candidate;
                this.move = move;
                this.approachRange = approachRange;
                this.retreatRange = retreatRange;
                this.score = score;
            }

            public string Label => candidate.HasValue ? CandidateLabel(candidate.Value) : "실행 가능한 후보 없음";
        }

        internal sealed class MovementUtility
        {
            const float DistanceTolerance = .25f;
            const float ActionPersistence = 2f;
            const float RangedMargin = .5f;
            readonly MovementStyle style;
            readonly MovementCandidate[] candidates;
            readonly float? preferredDistance;

            public MovementUtility(MovementStyle style, MovementCandidate[] candidates, float? preferredDistance)
            {
                this.style = style;
                this.candidates = candidates;
                this.preferredDistance = preferredDistance;
            }

            public bool AllowsBasicAttack => Array.IndexOf(candidates, MovementCandidate.BasicAttack) >= 0;

            public string Description => "상황 판단 · " + (style switch {
                MovementStyle.Aggressive => "공격 지향",
                MovementStyle.Cautious => "안전 지향",
                _ => "균형"
            }) + " · " + string.Join(", ", candidates.Select(CandidateLabel)) +
                (preferredDistance.HasValue ? $" · 선호 거리 {preferredDistance.Value:0.##}m" : "");

            public MovementDecision Choose(FighterBuild build, Observation view, MovementCandidate? previous)
            {
                float ranged = view.activeSkillsAllowed ? SkillBuilds.Range(build.skill) : 0;
                float target = preferredDistance ?? Mathf.Max(build.range, ranged - RangedMargin);
                // The melee target has no lower tolerance. A retreat never increases the target
                // just because an opponent walked into basic attack range.
                float near = target > build.range ? Mathf.Max(build.range, target - DistanceTolerance) : 0;
                float far = target + (target > build.range ? DistanceTolerance : 0);
                float distance = (float)view.distance;
                float adjustment = distance < near ? near - distance : Mathf.Max(0, distance - far);
                bool canHoldDistance = Array.IndexOf(candidates, MovementCandidate.KeepDistance) >= 0;
                bool rangedPosition = canHoldDistance && target > build.range;
                var best = new MovementDecision(null, Move.Wait, build.range, null, float.NegativeInfinity);

                foreach (var candidate in candidates)
                {
                    float score;
                    Move move;
                    float stop = build.range;
                    float? retreatStop = null;
                    switch (candidate)
                    {
                        case MovementCandidate.BasicAttack:
                            if (!view.attackReady || !view.InMeleeRange(build)) continue;
                            move = Move.BasicAttack;
                            score = style == MovementStyle.Aggressive ? 100 : rangedPosition ? 52 : 83;
                            if (view.enemyGuarding) score -= 12;
                            else if (view.enemyHp <= build.damage) score += 8;
                            break;
                        case MovementCandidate.KeepDistance:
                            move = distance < near ? Move.Retreat : distance > far ? Move.Approach : Move.Wait;
                            stop = far;
                            retreatStop = near;
                            score = (rangedPosition ? 66 : 44) + 12 * Mathf.Clamp01(adjustment);
                            break;
                        case MovementCandidate.Approach:
                            if (distance <= build.range + .00001f) continue;
                            // A ranged build with a valid position does not close to melee on every cooldown.
                            if (rangedPosition && distance <= far) continue;
                            move = Move.Approach;
                            score = (rangedPosition ? 48 : 63) + 10 * Mathf.Clamp01(distance - stop);
                            break;
                        default:
                            move = Move.Wait;
                            score = 26;
                            break;
                    }
                    if (previous == candidate && move is (Move.Approach or Move.Retreat or Move.Wait)) score += ActionPersistence;
                    if (score > best.score) best = new MovementDecision(candidate, move, stop, retreatStop, score);
                }
                return best;
            }
        }

        static string CandidateLabel(MovementCandidate candidate) => candidate switch {
            MovementCandidate.KeepDistance => "거리 유지",
            MovementCandidate.BasicAttack => Label(Move.BasicAttack),
            MovementCandidate.Approach => Label(Move.Approach),
            _ => Label(Move.Wait)
        };

        static bool Permitted(MovementCandidate candidate, FighterBuild build) => candidate switch {
            MovementCandidate.KeepDistance => Permitted(Move.Approach, build) && Permitted(Move.Retreat, build),
            MovementCandidate.BasicAttack => Permitted(Move.BasicAttack, build),
            MovementCandidate.Approach => Permitted(Move.Approach, build),
            _ => true
        };

        static readonly MovementCandidate[] movementCandidates = (MovementCandidate[])Enum.GetValues(typeof(MovementCandidate));

        // Keep reading old plans that listed automatic evasion; only explicit rules can evade now.
        static bool IsLegacyEvasion(MovementCandidate candidate) =>
            candidate is MovementCandidate.EvadeProjectile or MovementCandidate.ExitEnemyField;

        public static string[] AvailableUtilityMoves(FighterBuild build) =>
            movementCandidates.Where(candidate => !IsLegacyEvasion(candidate) && Permitted(candidate, build))
                .Select(candidate => candidate.ToString()).ToArray();

        static MovementUtility ParseMovementUtility(JToken token, FighterBuild build)
        {
            var distance = (token as JObject)?["preferredDistance"];
            if (distance == null) Fields(token, "style", "candidates");
            else Fields(token, "style", "candidates", "preferredDistance");
            var style = ParseChoice<MovementStyle>(token["style"], "상황 판단 성향은 Balanced, Aggressive, Cautious 중 하나여야 합니다.");
            var array = token["candidates"] as JArray;
            Require(array != null && array.Count >= 2 && array.Count <= movementCandidates.Length,
                "상황 판단에 사용할 후보를 두 개 이상 지정하세요.");
            var candidates = array.Select(item => ParseChoice<MovementCandidate>(item, "알 수 없는 상황 판단 후보입니다.")).ToArray();
            Require(candidates.Distinct().Count() == candidates.Length,
                "상황 판단 후보가 중복되었습니다.");
            candidates = candidates.Where(candidate => !IsLegacyEvasion(candidate)).ToArray();
            Require(candidates.All(candidate => Permitted(candidate, build)),
                "빌드가 실행할 수 없는 후보가 있습니다.");
            if (candidates.Length == 0) candidates = new[] { MovementCandidate.Wait };
            float? preferred = null;
            if (distance != null)
            {
                Require(candidates.Contains(MovementCandidate.KeepDistance) && IsNumber(distance) &&
                    (double)distance >= build.range && (double)distance <= 2 * BattleSimulation.CourtRadius,
                    "선호 거리는 거리 유지 후보와 함께, 기본 공격 사거리 이상 경기장 최대 거리 이내로 지정하세요.");
                preferred = (float)distance;
            }
            Array.Sort(candidates);
            return new MovementUtility(style, candidates, preferred);
        }
    }
}
