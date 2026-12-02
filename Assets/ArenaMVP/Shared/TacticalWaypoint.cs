using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Pomapy
{
    public sealed partial class Strategy
    {
        internal enum WaypointTarget { SavedPosition, DuelStart, StageStart, Center, Point, Enemy, EnemyLead, StageOffset }
        internal enum WaypointDirection { Left, Right, Forward, Back }
        const string DefaultPositionSlot = "";

        static string PositionSlotName(JToken token)
        {
            string name = token.Type == JTokenType.String ? (string)token : null;
            Require(!string.IsNullOrWhiteSpace(name) && name.Length <= 20 && !name.Any(char.IsControl),
                "기억할 자리 이름은 제어 문자가 없는 1~20자의 문자열입니다.");
            return name;
        }

        static string RememberSlot(JToken option)
        {
            if (option == null) return null;
            if (option.Type == JTokenType.Boolean) return (bool)option ? DefaultPositionSlot : null;
            return PositionSlotName(option);
        }

        public static string[] AvailableWaypoints(FighterBuild build) =>
            Permitted(Move.GoTo, build) ? Enum.GetNames(typeof(WaypointTarget)) : Array.Empty<string>();

        internal sealed class Waypoint
        {
            public WaypointTarget target;
            public string slot = DefaultPositionSlot;
            public Vector2 point;
            public WaypointDirection direction;
            public float meters, stopDistance;

            public Vector2? Resolve(Observation o, Memory memory)
            {
                switch (target)
                {
                    case WaypointTarget.SavedPosition: return memory.SavedPosition(slot);
                    case WaypointTarget.DuelStart: return o.duelStart;
                    case WaypointTarget.StageStart: return memory.stageStart;
                    case WaypointTarget.Center: return Vector2.zero;
                    case WaypointTarget.Point: return point;
                    case WaypointTarget.Enemy: return o.enemyPosition;
                    case WaypointTarget.EnemyLead:
                        return BattleSimulation.InsideCourt(o.enemyPosition + o.previousEnemyStep * MatchController.Hz);
                    case WaypointTarget.StageOffset:
                        var forward = memory.stageForward;
                        if (!memory.stageStart.HasValue || forward == Vector2.zero) return null;
                        var left = new Vector2(-forward.y, forward.x);
                        var offset = direction switch
                        {
                            WaypointDirection.Left => left,
                            WaypointDirection.Right => -left,
                            WaypointDirection.Back => -forward,
                            _ => forward
                        };
                        // Shorten the walk at the first wall so the original bearing stays fixed.
                        var start = memory.stageStart.Value;
                        float length = Mathf.Min(meters, Mathf.Min(
                            DistanceToWall(start.x, offset.x, BattleSimulation.CourtHalfWidth),
                            DistanceToWall(start.y, offset.y, BattleSimulation.CourtHalfDepth)));
                        return BattleSimulation.InsideCourt(start + offset * length);
                    default: throw new InvalidOperationException("알 수 없는 이동 목표입니다.");
                }
            }

            static float DistanceToWall(float origin, float direction, float halfExtent)
            {
                if (direction == 0f) return float.PositiveInfinity;
                float boundary = Mathf.Sign(direction) * halfExtent;
                return Mathf.Max(0f, (boundary - origin) / direction);
            }

            public bool Reached(Observation o, Memory memory)
            {
                Vector2? destination = Resolve(o, memory);
                return destination.HasValue && AtDestination(o.position, destination.Value, stopDistance);
            }

            public Vector2? NextDestination(Observation o, Memory memory)
            {
                var destination = Resolve(o, memory);
                if (destination.HasValue && AtDestination(o.position, destination.Value, stopDistance)) return null;
                return destination;
            }

            static bool AtDestination(Vector2 position, Vector2 destination, float radius)
                => Vector2.Distance(position, destination) <= radius + .00001f;

            public string Description
            {
                get
                {
                    string place = target switch
                    {
                        WaypointTarget.SavedPosition => slot == DefaultPositionSlot ? "기억한 내 자리" : $"기억한 ‘{slot}’ 자리",
                        WaypointTarget.DuelStart => "경기 시작 시 내 자리",
                        WaypointTarget.StageStart => "이 단계 시작 시 내 자리",
                        WaypointTarget.Center => "경기장 중앙",
                        WaypointTarget.Enemy => "상대 현재 위치",
                        WaypointTarget.EnemyLead => "직전 이동으로 예상한 상대의 1초 뒤 위치",
                        WaypointTarget.Point => $"경기장 좌표 ({point.x:0.##}, {point.y:0.##})",
                        _ => $"단계를 시작할 때 상대를 바라본 방향 기준 {DirectionLabel(direction)} {meters:0.##}m 지점"
                    };
                    string stop = stopDistance > 0 ? $" · 목표에서 {stopDistance:0.##}m 이내면 정지" : " · 도착하면 정지";
                    return place + "로 이동" + stop + (target == WaypointTarget.SavedPosition ? " (기억한 자리가 없으면 대기)" : "");
                }
            }

            static string DirectionLabel(WaypointDirection direction) => direction switch
            {
                WaypointDirection.Left => "왼쪽", WaypointDirection.Right => "오른쪽",
                WaypointDirection.Back => "뒤쪽", _ => "앞쪽"
            };
        }

        static float WaypointNumber(JToken token, double min, double max, string error)
        {
            Require(IsNumber(token), error);
            double number = (double)token;
            Require(number >= min && number <= max, error);
            return (float)number;
        }

        static Intent ParseWaypoint(JObject spec, FighterBuild build)
        {
            Require(Permitted(Move.GoTo, build), "이 빌드는 목적지를 지정해 이동할 수 없습니다.");
            var target = ParseChoice<WaypointTarget>(spec["goTo"], "이동할 목적지 이름을 확인하세요.");
            foreach (var field in spec.Properties())
            {
                bool allowed = field.Name is "goTo" or "stopDistance" ||
                    (target == WaypointTarget.SavedPosition && field.Name == "slot") ||
                    (target == WaypointTarget.Point && (field.Name is "x" or "z")) ||
                    (target == WaypointTarget.StageOffset && (field.Name is "direction" or "meters"));
                Require(allowed, "이 이동 목표에 사용할 수 없는 속성입니다.");
            }
            var waypoint = new Waypoint { target = target };
            if (spec["slot"] != null) waypoint.slot = PositionSlotName(spec["slot"]);
            double diameter = 2 * BattleSimulation.CourtRadius;
            waypoint.stopDistance = spec["stopDistance"] != null
                ? WaypointNumber(spec["stopDistance"], 0, diameter, "정지 거리는 경기장 대각선 길이 이내의 0 이상 숫자입니다.")
                : (target is WaypointTarget.Enemy or WaypointTarget.EnemyLead ? build.range : 0f);
            if (target == WaypointTarget.Point)
            {
                waypoint.point = new Vector2(
                    WaypointNumber(spec["x"], -BattleSimulation.CourtHalfWidth, BattleSimulation.CourtHalfWidth, "이동할 x좌표는 -6~6m입니다."),
                    WaypointNumber(spec["z"], -BattleSimulation.CourtHalfDepth, BattleSimulation.CourtHalfDepth, "이동할 z좌표는 -4~4m입니다."));
            }
            if (target == WaypointTarget.StageOffset)
            {
                waypoint.direction = ParseChoice<WaypointDirection>(spec["direction"], "상대 기준 이동 방향을 확인하세요.");
                waypoint.meters = WaypointNumber(spec["meters"], 0, diameter, "단계 시작점에서 이동할 거리를 확인하세요.");
                Require(waypoint.meters > 0, "단계 시작점에서 이동할 거리는 0보다 커야 합니다.");
            }
            return new Intent { move = Move.GoTo, waypoint = waypoint };
        }
    }
}
