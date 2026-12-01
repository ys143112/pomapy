using UnityEngine;

namespace Pomapy
{
    public sealed partial class BattleSimulation
    {
        const float RouteEpsilon = .00001f;
        const float FullTurn = 2f * Mathf.PI;

        Vector2 AvoidEnemyField(int player, Decision decision, Vector2 start, Vector2 intended, Vector2 opponent, float maxStep)
        {
            var enemy = State.seats[1 - player];
            if (!ZoneActive(enemy, SkillBuild.FireField)) return intended;
            var centre = new Vector2(enemy.job.toX, enemy.job.toZ);
            float hitRadius = SkillBuilds.FieldRadius;
            if ((start - centre).sqrMagnitude <= hitRadius * hitRadius)
                return Vector2.MoveTowards(start, NearestSafePoint(start, centre, centre, hitRadius), maxStep);

            var delta = intended - start;
            float budget = Mathf.Min(delta.magnitude, maxStep);
            if (budget <= RouteEpsilon) return start;
            bool alternateArrival = false;
            Vector2 arrivalCentre = default;
            float arrivalRange = 0;
            Vector2 Reach(Vector2 target, float stoppingRange)
            {
                arrivalCentre = target;
                arrivalRange = stoppingRange;
                var near = Vector2.MoveTowards(target, start, stoppingRange);
                if (stoppingRange <= 0 || (near - centre).sqrMagnitude > hitRadius * hitRadius) return near;
                // Another part of the acceptable arrival area may still be safe, e.g. an
                // opponent standing just inside the edge of a field and within melee reach.
                if ((target - centre).sqrMagnitude > hitRadius * hitRadius)
                {
                    alternateArrival = true;
                    return target;
                }
                var outside = NearestSafePoint(target, centre, centre, hitRadius);
                alternateArrival = (outside - target).sqrMagnitude <= stoppingRange * stoppingRange;
                return alternateArrival ? outside : near;
            }
            Vector2 goal;
            if (decision.aimApproach.HasValue)
                goal = decision.aimApproach.Value;
            else if (decision.waypoint.HasValue)
                goal = Reach(decision.waypoint.Value, decision.waypointStopDistance);
            else if (decision.actual == Move.MoveToCenter)
                goal = Vector2.zero;
            else if (decision.actual == Move.ReturnToGrove)
            {
                var grove = State.seats[player].job;
                goal = Reach(new Vector2(grove.toX, grove.toZ), SkillBuilds.GroveRadius);
            }
            else if (decision.actual == Move.Approach)
                goal = Reach(opponent, decision.intent.band ? decision.intent.max : decision.approachRange);
            else
            {
                // Orbit and directional moves have no fixed destination. Look far enough along
                // the current heading to see the far side of a field, then reconsider next tick.
                goal = InsideCourt(start + delta.normalized * (2f * hitRadius + budget));
            }

            if (ClearOfField(start, goal, centre, hitRadius))
                return !alternateArrival && ClearOfField(start, intended, centre, hitRadius) ? intended : Vector2.MoveTowards(start, goal, budget);

            // A destination inside the field may not be entered. Stop on the near side;
            // the unchanged movement command can reach the original goal once the zone expires.
            float radius = RoutingRadius(centre, hitRadius);
            if ((goal - centre).magnitude <= hitRadius + RouteEpsilon)
            {
                if (arrivalRange > 0 && TrySafeArrival(start, arrivalCentre, arrivalRange, centre, radius, budget, out var alternative))
                    return alternative;
                var heading = (goal - start).normalized;
                var offset = centre - start;
                float projection = Vector2.Dot(offset, heading);
                float perpendicularSquared = Mathf.Max(0f, offset.sqrMagnitude - projection * projection);
                float contact = projection - Mathf.Sqrt(Mathf.Max(0f, radius * radius - perpendicularSquared));
                return start + heading * Mathf.Clamp(contact, 0f, budget);
            }

            // Right beside a wall a radial projection onto the walking arc can be outside
            // the court. Rejoin the arc at its nearest walkable point along that wall.
            if ((start - centre).magnitude < radius - RouteEpsilon)
            {
                var exit = NearestSafePoint(start, centre, centre, hitRadius);
                var next = Vector2.MoveTowards(start, exit, budget);
                if (ClearOfField(start, next, centre, hitRadius)) return next;
            }
            if ((goal - centre).magnitude < radius - RouteEpsilon)
                goal = NearestSafePoint(goal, centre, centre, hitRadius);

            var choice = BestDetour(start, goal, centre, radius, budget, delta);
            if (!float.IsInfinity(choice.length)) return choice.end;
            return arrivalRange > 0 && TrySafeArrival(start, arrivalCentre, arrivalRange, centre, radius, budget, out var reachable)
                ? reachable : start;
        }

        // A field joining two walls can cut off a corner. The target itself can be in
        // that pocket while a different point within the required arrival radius is accessible.
        static bool TrySafeArrival(Vector2 start, Vector2 target, float reach, Vector2 centre, float radius,
            float budget, out Vector2 next)
        {
            float bestLength = float.PositiveInfinity;
            var bestEnd = start;
            void Consider(Vector2 destination)
            {
                destination = InsideCourt(destination);
                float clearance = Vector2.Distance(destination, centre);
                if (clearance <= SkillBuilds.FieldRadius + RouteEpsilon) return;
                float length = Vector2.Distance(start, destination);
                if (length >= bestLength) return;
                var end = Vector2.MoveTowards(start, destination, budget);
                if (!ClearOfField(start, destination, centre, SkillBuilds.FieldRadius))
                {
                    var route = BestDetour(start, destination, centre, Mathf.Min(radius, clearance), budget, destination - start);
                    length = route.length;
                    end = route.end;
                }
                if (length < bestLength) { bestLength = length; bestEnd = end; }
            }
            void AtWall(bool vertical, float wall)
            {
                float offset = wall - (vertical ? target.x : target.y);
                float rest = reach * reach - offset * offset;
                if (rest < 0) return;
                float tangent = Mathf.Sqrt(rest);
                if (vertical)
                {
                    Consider(new Vector2(wall, target.y - tangent));
                    Consider(new Vector2(wall, target.y + tangent));
                }
                else
                {
                    Consider(new Vector2(target.x - tangent, wall));
                    Consider(new Vector2(target.x + tangent, wall));
                }
            }
            var outward = target - centre;
            if (outward.sqrMagnitude < RouteEpsilon * RouteEpsilon) outward = start - centre;
            Consider(target + outward.normalized * reach);
            AtWall(true, -CourtHalfWidth);
            AtWall(true, CourtHalfWidth);
            AtWall(false, -CourtHalfDepth);
            AtWall(false, CourtHalfDepth);
            next = bestEnd;
            return !float.IsInfinity(bestLength);
        }

        static (float length, Vector2 end) BestDetour(Vector2 start, Vector2 goal, Vector2 centre, float radius,
            float budget, Vector2 desired)
        {
            var left = AroundField(start, goal, centre, radius, 1f, budget);
            var right = AroundField(start, goal, centre, radius, -1f, budget);
            if (!ClearOfField(start, left.end, centre, SkillBuilds.FieldRadius)) left.length = float.PositiveInfinity;
            if (!ClearOfField(start, right.end, centre, SkillBuilds.FieldRadius)) right.length = float.PositiveInfinity;
            if (Mathf.Abs(left.length - right.length) <= RouteEpsilon)
                return Vector2.Dot(left.end - start, desired) >= Vector2.Dot(right.end - start, desired) ? left : right;
            return left.length < right.length ? left : right;
        }

        static bool ClearOfField(Vector2 from, Vector2 to, Vector2 centre, float radius) =>
            (ClosestPointOnPath(centre, from, to) - centre).sqrMagnitude > radius * radius;

        static float RoutingRadius(Vector2 centre, float hitRadius)
        {
            // Leave space for rounded floats and the chord walked each tick. Preserve a
            // narrow but genuinely open gap between the disk and a wall.
            float margin = .005f;
            float gapX = CourtHalfWidth - Mathf.Abs(centre.x) - hitRadius;
            float gapZ = CourtHalfDepth - Mathf.Abs(centre.y) - hitRadius;
            if (gapX > 0f) margin = Mathf.Min(margin, gapX * .45f);
            if (gapZ > 0f) margin = Mathf.Min(margin, gapZ * .45f);
            return hitRadius + Mathf.Max(RouteEpsilon, margin);
        }

        static Vector2 OnCircle(Vector2 centre, float radius, float angle) =>
            centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;

        // A shortest walk around a disk consists of an entry tangent, an arc, and an exit
        // tangent. Straight segments lie in the rectangular court if both endpoints do.
        static (float length, Vector2 end) AroundField(Vector2 start, Vector2 goal, Vector2 centre,
            float radius, float turn, float budget)
        {
            var unavailable = (float.PositiveInfinity, start);
            var a = start - centre;
            var b = goal - centre;
            float AngleToTangent(float distance) => distance <= radius + RouteEpsilon ? 0f : Mathf.Acos(radius / distance);
            float entryAngle = Mathf.Atan2(a.y, a.x) + turn * AngleToTangent(a.magnitude);
            float exitAngle = Mathf.Atan2(b.y, b.x) - turn * AngleToTangent(b.magnitude);
            float sweep = Mathf.Repeat(turn * (exitAngle - entryAngle), FullTurn);
            var entry = OnCircle(centre, radius, entryAngle);
            var exit = OnCircle(centre, radius, exitAngle);
            bool InBounds(Vector2 v) => Mathf.Abs(v.x) <= CourtHalfWidth + RouteEpsilon && Mathf.Abs(v.y) <= CourtHalfDepth + RouteEpsilon;
            if (!InBounds(entry) || !InBounds(exit)) return unavailable;
            // The only extrema of x and z on the arc are at these four cardinal angles.
            for (int i = 0; i < 4; i++)
            {
                float angle = i * Mathf.PI * .5f;
                if (Mathf.Repeat(turn * (angle - entryAngle), FullTurn) <= sweep &&
                    !InBounds(OnCircle(centre, radius, angle))) return unavailable;
            }

            float entryDistance = Vector2.Distance(start, entry);
            float length = entryDistance + radius * sweep + Vector2.Distance(exit, goal);
            Vector2 next;
            if (entryDistance > RouteEpsilon * 2f)
                next = Vector2.MoveTowards(start, entry, budget);
            else
            {
                // Endpoints on the arc alone are insufficient: the straight walk between them
                // must also stay outside the damage disk.
                float safeAngle = 1.8f * Mathf.Acos(SkillBuilds.FieldRadius / radius);
                float angle = Mathf.Min(sweep, Mathf.Min(budget / radius, safeAngle));
                next = OnCircle(centre, radius, entryAngle + turn * angle);
            }
            return (length, InsideCourt(Vector2.MoveTowards(start, next, budget)));
        }
    }
}
