using System.Globalization;
using UnityEngine;

namespace Pomapy
{
    // The target is private strategy data. Only the point actually cast at goes on the wire.
    internal sealed class OffsetAim
    {
        internal AimAnchor anchor;
        internal AimDirection direction;
        internal float meters;

        internal string Label
        {
            get
            {
                string origin = anchor switch {
                    AimAnchor.Self => "내 위치", AimAnchor.Enemy => "상대 위치", _ => "두 동물의 중간 지점"
                };
                string bearing = direction switch {
                    AimDirection.TowardEnemy => "내가 상대를 바라보는 방향", AimDirection.AwayFromEnemy => "내가 상대를 바라보는 반대 방향",
                    AimDirection.Left => "내가 상대를 볼 때 왼쪽", AimDirection.Right => "내가 상대를 볼 때 오른쪽",
                    AimDirection.EnemyTravel => "상대가 움직인 방향", _ => "상대가 움직인 반대 방향"
                };
                return $"{origin}에서 {bearing}으로 {meters.ToString("0.###", CultureInfo.InvariantCulture)}m";
            }
        }

        bool UsesTravel => direction is AimDirection.EnemyTravel or AimDirection.EnemyTravelBack;

        Vector2 Bearing(Vector2 toward, Vector2 enemyStep) => direction switch {
            AimDirection.TowardEnemy => toward,
            AimDirection.AwayFromEnemy => -toward,
            AimDirection.Left => new Vector2(-toward.y, toward.x),
            AimDirection.Right => new Vector2(toward.y, -toward.x),
            AimDirection.EnemyTravel => enemyStep.normalized,
            _ => -enemyStep.normalized
        };

        internal Vector2 Point(Vector2 from, Vector2 enemy, Vector2 enemyStep)
        {
            var origin = anchor switch {
                AimAnchor.Self => from, AimAnchor.Enemy => enemy, _ => (from + enemy) * .5f
            };
            var toward = (enemy - from).normalized;
            return BattleSimulation.InsideCourt(origin + Bearing(toward, enemyStep) * meters);
        }

        // Find a casting stance for the current observed positions. Walk only to the first reachable
        // part of a candidate path; the next tick evaluates the target again as the enemy moves.
        internal Vector2? ApproachPoint(Vector2 from, Vector2 enemy, Vector2 enemyStep, float range)
        {
            if (anchor == AimAnchor.Self) return null;
            float weight = anchor == AimAnchor.Between ? .5f : 1f;
            bool InRange(Vector2 stance) => Vector2.Distance(stance, Point(stance, enemy, enemyStep)) <= range;

            Vector2? FirstReachable(Vector2 candidate)
            {
                if (!InRange(candidate)) return null;
                var outside = from;
                var inside = candidate;
                // Keep a small margin on the reachable side for float rounding at the motion threshold.
                for (int i = 0; i < 14 && Vector2.Distance(outside, inside) > .0005f; i++)
                {
                    var probe = (outside + inside) * .5f;
                    if (InRange(probe)) inside = probe; else outside = probe;
                }
                var eased = Vector2.MoveTowards(inside, candidate, .001f);
                return InRange(eased) ? eased : inside;
            }

            if (UsesTravel)
            {
                // At this stance the requested point coincides with the caster, even for a midpoint
                // anchor and even when projected onto a wall. A stationary enemy has zero offset.
                var stance = BattleSimulation.InsideCourt(enemy + Bearing(Vector2.zero, enemyStep) * (meters / weight));
                return FirstReachable(stance);
            }

            Vector2? AlongBearing(Vector2 toward)
            {
                // Try the separation that brings this anchor + offset closest on this bearing.
                // A small positive separation keeps left/right defined instead of exploiting overlap.
                float separation = Mathf.Max(.002f, -Vector2.Dot(toward, Bearing(toward, enemyStep)) * meters / weight);
                var stance = BattleSimulation.InsideCourt(enemy - toward * separation);
                if ((stance - enemy).sqrMagnitude < .000001f) return null;
                return FirstReachable(stance);
            }

            var direct = AlongBearing((enemy - from).normalized);
            if (direct.HasValue) return direct;
            // Near a wall, turning around the enemy can bring a projected offset within reach.
            // If no such stance is found, wait instead of circling a target outside skill range.
            Vector2? closest = null;
            foreach (var bearing in alternateBearings)
            {
                var stance = AlongBearing(bearing);
                if (stance.HasValue && (!closest.HasValue ||
                    (stance.Value - from).sqrMagnitude < (closest.Value - from).sqrMagnitude)) closest = stance;
            }
            return closest;
        }

        static readonly Vector2[] alternateBearings = {
            Vector2.right, Vector2.up, Vector2.left, Vector2.down,
            new Vector2(1, 1).normalized, new Vector2(-1, 1).normalized,
            new Vector2(-1, -1).normalized, new Vector2(1, -1).normalized
        };
    }
}
