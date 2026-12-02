using UnityEngine;

namespace Pomapy
{
    public sealed partial class BattleSimulation
    {
        bool TryTacticalStep(int p, Decision decision, Move other, Vector2 start, Vector2 opponent, Vector2 toward,
            float step, out Vector2 end)
        {
            end = start;
            float gap = Mathf.Max(0, Vector2.Distance(start, opponent) - decision.approachRange);
            float closingStep = Mathf.Min(step, Strategy.ClosesToRange(other) ? gap * .5f : gap);
            var self = State.seats[p];
            var enemy = State.seats[1 - p];
            switch (decision.actual)
            {
                case Move.GoTo:
                    if (decision.waypoint.HasValue)
                    {
                        var target = decision.waypoint.Value;
                        float remaining = Mathf.Max(0f, Vector2.Distance(start, target) - decision.waypointStopDistance);
                        end = Vector2.MoveTowards(start, target, Mathf.Min(step, remaining));
                    }
                    return true;
                case Move.AdvanceLeft:
                case Move.AdvanceRight:
                    if (gap > .00001f)
                    {
                        var left = new Vector2(-toward.y, toward.x);
                        var side = decision.actual == Move.AdvanceLeft ? left : -left;
                        // Equal forward and sideways travel. Reduce both together near the stopping range.
                        float component = closingStep / Mathf.Sqrt(2f);
                        end = InsideCourt(start + (toward + side) * component);
                        // A wall can remove the forward part of a diagonal; still close on the opponent.
                        if ((end - opponent).sqrMagnitude >= (start - opponent).sqrMagnitude)
                            end = Vector2.MoveTowards(start, opponent, closingStep);
                    }
                    return true;
                case Move.Intercept:
                    if (gap > .00001f && step > 0)
                    {
                        // Project only observed velocity, for at most one second. Hold a spot the opponent
                        // is already on course to enter; otherwise approach the predicted crossing point.
                        float ticks = Mathf.Clamp(gap / step, 1f, Hz);
                        var ahead = InsideCourt(opponent + decision.previousEnemyStep * ticks);
                        var crossing = ClosestPointOnPath(start, opponent, ahead);
                        if (Vector2.Distance(start, crossing) > decision.approachRange)
                        {
                            float toCutoff = Mathf.Max(0, Vector2.Distance(start, ahead) - decision.approachRange);
                            // A withdrawing opponent can leave its old position this tick. Close on its
                            // projected position using our own speed; share the gap if both advance.
                            float budget = Strategy.ClosesToRange(other) ? closingStep : step;
                            end = Vector2.MoveTowards(start, ahead, Mathf.Min(budget, toCutoff));
                        }
                    }
                    return true;
                case Move.MoveToCenter:
                    end = Vector2.MoveTowards(start, Vector2.zero, step);
                    return true;
                case Move.ReturnToGrove:
                    if (ZoneActive(self, SkillBuild.Grove))
                    {
                        var grove = new Vector2(self.job.toX, self.job.toZ);
                        if ((start - grove).sqrMagnitude > SkillBuilds.GroveRadius * SkillBuilds.GroveRadius)
                            end = Vector2.MoveTowards(start, grove, step);
                    }
                    return true;
                case Move.ExitEnemyField:
                    if (InsideZone(enemy, self, SkillBuild.FireField))
                    {
                        var field = new Vector2(enemy.job.toX, enemy.job.toZ);
                        var exit = NearestSafePoint(start, field, field, SkillBuilds.FieldRadius);
                        end = Vector2.MoveTowards(start, exit, step);
                    }
                    return true;
                case Move.EvadeProjectile:
                    if (ThreateningPath(enemy, start, out var from, out var to))
                    {
                        var exit = NearestSafePoint(start, from, to, SkillBuilds.BoltRadius);
                        end = Vector2.MoveTowards(start, exit, step);
                    }
                    return true;
                default:
                    return false;
            }
        }

        static Vector2 ClosestPointOnPath(Vector2 position, Vector2 from, Vector2 to)
        {
            var path = to - from;
            if (path.sqrMagnitude == 0) return from;
            float along = Mathf.Clamp01(Vector2.Dot(position - from, path) / path.sqrMagnitude);
            return from + path * along;
        }

        bool ProjectileOnCourse(Seat caster, Vector2 position) => ThreateningPath(caster, position, out _, out _);

        bool ThreateningPath(Seat caster, Vector2 position, out Vector2 from, out Vector2 to)
        {
            var job = caster.job;
            from = new Vector2(job.fromX, job.fromZ);
            to = new Vector2(job.toX, job.toZ);
            if (!SkillBuilds.Projectile(caster.skill) || caster.lastSkillTick < 0 || job.endFlight >= 0 || job.flightTicks <= 0)
                return false;
            int age = State.combatTick - caster.lastSkillTick - SkillBuilds.ThrowTicks;
            if (age > job.flightTicks) return false;
            // AdvanceBolt sweeps from the end of the previous tick. Before release this is the launch point.
            from = Vector2.Lerp(from, to, (age - 1f) / job.flightTicks);
            var nearest = ClosestPointOnPath(position, from, to);
            return (position - nearest).sqrMagnitude <= SkillBuilds.BoltRadius * SkillBuilds.BoltRadius;
        }

        // A field is a disk. A swept projectile is a segment with the same rounded ends.
        // The nearest walkable exit lies on a straight side, a rounded end, or their intersection with a wall.
        static Vector2 NearestSafePoint(Vector2 position, Vector2 from, Vector2 to, float hitRadius)
        {
            float clearance = hitRadius + .01f;
            var path = to - from;
            var best = position;
            float shortest = float.PositiveInfinity;

            void Consider(Vector2 candidate)
            {
                candidate = InsideCourt(candidate);
                var nearest = ClosestPointOnPath(candidate, from, to);
                if ((candidate - nearest).sqrMagnitude < (clearance - .0001f) * (clearance - .0001f)) return;
                float travel = (candidate - position).sqrMagnitude;
                if (travel >= shortest) return;
                shortest = travel;
                best = candidate;
            }

            void CircleAtWall(Vector2 center, bool vertical, float wall)
            {
                float offset = wall - (vertical ? center.x : center.y);
                float rest = clearance * clearance - offset * offset;
                if (rest < 0) return;
                float tangent = Mathf.Sqrt(rest);
                if (vertical)
                {
                    Consider(new Vector2(wall, center.y + tangent));
                    Consider(new Vector2(wall, center.y - tangent));
                }
                else
                {
                    Consider(new Vector2(center.x + tangent, wall));
                    Consider(new Vector2(center.x - tangent, wall));
                }
            }

            void RoundedEnd(Vector2 center)
            {
                var direction = position - center;
                if (direction.sqrMagnitude < 1e-10f) direction = center.sqrMagnitude < 1e-10f ? Vector2.right : -center;
                Consider(center + direction.normalized * clearance);
                CircleAtWall(center, true, -CourtHalfWidth);
                CircleAtWall(center, true, CourtHalfWidth);
                CircleAtWall(center, false, -CourtHalfDepth);
                CircleAtWall(center, false, CourtHalfDepth);
            }

            void StraightSide(Vector2 offset)
            {
                var a = from + offset;
                Consider(ClosestPointOnPath(position, a, to + offset));
                // Endpoints of the part of this side that is inside the court.
                void AtWall(float t)
                {
                    if (t >= 0 && t <= 1) Consider(a + t * path);
                }
                if (path.x != 0)
                {
                    AtWall((-CourtHalfWidth - a.x) / path.x);
                    AtWall((CourtHalfWidth - a.x) / path.x);
                }
                if (path.y != 0)
                {
                    AtWall((-CourtHalfDepth - a.y) / path.y);
                    AtWall((CourtHalfDepth - a.y) / path.y);
                }
            }

            RoundedEnd(from);
            if (path.sqrMagnitude > 0)
            {
                RoundedEnd(to);
                var normal = new Vector2(-path.y, path.x).normalized * clearance;
                StraightSide(normal);
                StraightSide(-normal);
            }
            return best;
        }
    }
}
