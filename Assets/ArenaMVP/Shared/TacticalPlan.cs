using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Pomapy
{
    public sealed partial class Strategy
    {
        // Owned by a seat, never by a draft. Counters are relative to the active stage.
        internal sealed class Memory
        {
            public int stage, entered, hits, taken;
            public int casts, damageDealt, damageTaken;
            public readonly int[] visits = new int[8]; // Same bound as the stage schema.
            public double? distanceOnEntry;
            public double orbitLeftDegrees;
            public Vector2? stageStart;
            public readonly Dictionary<string,Vector2> savedPositions = new Dictionary<string,Vector2>(StringComparer.Ordinal);
            public Vector2 stageForward;
            public Waypoint lastWaypoint;
            public MovementUtility lastUtility;
            public MovementCandidate? previousUtilityCandidate;
            public Intent lastBand;
            public Move bandMotion;
            public float? bandTarget;
            public string reason = "작전 시작";
            public void Enter(int next, int tick, double travelled, string why)
            {
                stage = next;
                entered = tick;
                distanceOnEntry = travelled;
                orbitLeftDegrees = 0;
                stageStart = null;
                lastWaypoint = null;
                lastUtility = null;
                previousUtilityCandidate = null;
                lastBand = null;
                bandMotion = Move.Wait;
                bandTarget = null;
                hits = taken = 0;
                casts = damageDealt = damageTaken = 0;
                reason = why;
            }

            public Vector2? SavedPosition(string slot) =>
                savedPositions.TryGetValue(slot, out var position) ? position : (Vector2?)null;

            public void CaptureStageEntry(Observation o, string rememberSlot)
            {
                if (stageStart.HasValue) return;
                visits[stage]++;
                stageStart = o.position;
                stageForward = (o.enemyPosition - o.position).normalized;
                if (rememberSlot != null) savedPositions[rememberSlot] = o.position;
            }
        }

        internal struct Observation
        {
            public Vector2 position, enemyPosition, previousEnemyStep;
            public Vector2 duelStart;
            public double hpRatio, enemyHpRatio, distance, centerDistance, wallDistance, travelled;
            public double attackCooldownSeconds, skillCooldownSeconds;
            public int enemyHp, missingHp;
            public bool activeSkillsAllowed;
            public int tick;
            public bool recentHit, attackReady, enemyClosing, enemyWindingUp, skillReady, inSkillRange, inEnemyFire, inOwnGrove, counterReady, incomingBolt;
            public bool enemyRetreating, enemyInMeleeRange, enemyInOwnFire, ownGroveActive, enemyGuarding, recentMiss, recentDamage, projectileOnCourse;
            public bool enemyMissedStrike, enemyMissedProjectile, projectileInFlight;
            public bool incomingFrost, frostOnCourse;
            public bool InMeleeRange(FighterBuild build) => distance <= build.range + .00001f;
        }

        sealed class Sensor
        {
            public string label, unit;
            readonly double max;
            public Func<Observation,Memory,double> read;
            readonly Func<FighterBuild,double> buildMax;
            public bool Boolean => unit == null;
            public Sensor(string label, string unit, double max, Func<Observation,Memory,double> read, Func<FighterBuild,double> buildMax = null)
            {
                this.label = label;
                this.unit = unit;
                this.max = max;
                this.read = read;
                this.buildMax = buildMax;
            }
            public double Maximum(FighterBuild build) => build != null && buildMax != null ? buildMax(build) : max;
        }
        static readonly Dictionary<string,Sensor> sensors = new Dictionary<string,Sensor>
        {
            ["hpRatio"] = new Sensor("내 체력 비율", "", 1, (o,m) => o.hpRatio),
            ["missingHp"] = new Sensor("최대 체력에서 현재 체력을 뺀 값", "HP", double.PositiveInfinity, (o,m) => o.missingHp),
            ["stageVisits"] = new Sensor("이 작전에서 현재 단계에 진입한 횟수 (첫 진입은 1)", "회", MatchController.Limit + 1, (o,m) => m.visits[m.stage]),
            ["stageCasts"] = new Sensor("이 단계에서 직접 시전을 시작한 횟수", "회", MatchController.Limit, (o,m) => m.casts),
            ["stageDamageDealt"] = new Sensor("이 단계에서 실제로 깎은 상대 체력 (지속 피해 포함)", "HP", double.PositiveInfinity, (o,m) => m.damageDealt),
            ["stageDamageTaken"] = new Sensor("이 단계에서 실제로 잃은 체력 (회복으로 차감하지 않음)", "HP", double.PositiveInfinity, (o,m) => m.damageTaken),
            ["attackCooldownSeconds"] = new Sensor("내 근접 공격 재사용까지 남은 전투 시간", "초", MatchController.Limit / MatchController.Hz, (o,m) => o.attackCooldownSeconds),
            ["skillCooldownSeconds"] = new Sensor("내 액티브 스킬 재사용까지 남은 전투 시간 (패시브는 비교하지 않음)", "초", MatchController.Limit / MatchController.Hz, (o,m) => o.skillCooldownSeconds),
            ["enemyHpRatio"] = new Sensor("상대 체력 비율", "", 1, (o,m) => o.enemyHpRatio),
            ["stageOrbitLeft"] = new Sensor("이 단계에서 상대 주위를 왼쪽으로 돈 각도 (반대로 돌면 차감)", "도", MaxOrbitDegrees, (o,m) => Math.Max(0, m.orbitLeftDegrees)),
            ["stageOrbitRight"] = new Sensor("이 단계에서 상대 주위를 오른쪽으로 돈 각도 (반대로 돌면 차감)", "도", MaxOrbitDegrees, (o,m) => Math.Max(0, -m.orbitLeftDegrees)),
            ["distance"] = new Sensor("상대와 거리", "m", Math.Sqrt(208), (o,m) => o.distance),
            ["hasSavedPosition"] = new Sensor("이름 없이 기억한 내 기본 자리가 있음", null, 1, (o,m) => m.savedPositions.ContainsKey(DefaultPositionSlot) ? 1 : 0),
            ["savedDistance"] = new Sensor("이름 없이 기억한 기본 자리까지 거리 (저장 전에는 모든 비교가 거짓)", "m", 2 * BattleSimulation.CourtRadius,
                (o,m) => m.savedPositions.TryGetValue(DefaultPositionSlot, out var position) ? Vector2.Distance(o.position, position) : double.NaN),
            ["stageStartDistance"] = new Sensor("이 단계 시작 때 내 자리까지 직선거리", "m", 2 * BattleSimulation.CourtRadius,
                (o,m) => Vector2.Distance(o.position, m.stageStart ?? o.position)),
            ["duelStartDistance"] = new Sensor("경기 시작 때 내 자리까지 직선거리", "m", 2 * BattleSimulation.CourtRadius,
                (o,m) => Vector2.Distance(o.position, o.duelStart)),
            ["waypointReached"] = new Sensor("현재 단계에서 직전에 지정한 이동 목적지의 정지 범위에 도착", null, 1,
                (o,m) => m.lastWaypoint != null && m.lastWaypoint.Reached(o,m) ? 1 : 0),
            ["centerDistance"] = new Sensor("내 위치에서 경기장 중앙까지 직선거리", "m", BattleSimulation.CourtRadius, (o,m) => o.centerDistance),
            ["wallDistance"] = new Sensor("내 위치에서 가장 가까운 경기장 벽까지 거리", "m", BattleSimulation.CourtHalfDepth, (o,m) => o.wallDistance),
            ["stageTravel"] = new Sensor("현재 단계에서 실제로 걸어온 누적 거리", "m", double.PositiveInfinity,
                (o,m) => Math.Max(0, o.travelled - (m.distanceOnEntry ?? o.travelled)),
                b => Math.Round((double)b.moveSpeed * MatchController.Limit / MatchController.Hz, 3)),
            ["combatSeconds"] = new Sensor("경기 전투 시간", "초", MatchController.Limit / MatchController.Hz, (o,m) => o.tick / (double)MatchController.Hz),
            ["stageSeconds"] = new Sensor("현재 단계 경과", "초", MatchController.Limit / MatchController.Hz, (o,m) => (o.tick - m.entered) / (double)MatchController.Hz),
            ["hitsDealt"] = new Sensor("이 단계에서 직접 맞힌 횟수 (화상·장판 제외)", "회", MatchController.Limit, (o,m) => m.hits),
            ["hitsTaken"] = new Sensor("이 단계에서 직접 맞은 횟수 (화상·장판 제외)", "회", MatchController.Limit, (o,m) => m.taken),
            ["attackReady"] = new Sensor("내 공격 준비 완료", null, 1, (o,m) => o.attackReady ? 1 : 0),
            ["skillReady"] = new Sensor("선택 빌드의 발동 조건 준비", null, 1, (o,m) => o.skillReady ? 1 : 0),
            ["inSkillRange"] = new Sensor("상대가 스킬 사거리 안 (자기 전용 스킬은 항상 참)", null, 1, (o,m) => o.inSkillRange ? 1 : 0),
            ["incomingBolt"] = new Sensor("상대 투사체 준비 또는 비행 중", null, 1, (o,m) => o.incomingBolt ? 1 : 0),
            ["incomingFrost"] = new Sensor("상대 서리창 준비 또는 비행 중", null, 1, (o,m) => o.incomingFrost ? 1 : 0),
            ["frostOnCourse"] = new Sensor("상대 서리창의 남은 경로에 내 위치가 들어감 (투척 준비 포함)", null, 1, (o,m) => o.frostOnCourse ? 1 : 0),
            ["projectileOnCourse"] = new Sensor("지금 멈춰 있으면 상대 투사체의 남은 경로에 들어감 (투척 준비 포함)", null, 1, (o,m) => o.projectileOnCourse ? 1 : 0),
            ["inEnemyFire"] = new Sensor("상대 불장판 안", null, 1, (o,m) => o.inEnemyFire ? 1 : 0),
            ["enemyInOwnFire"] = new Sensor("상대가 내가 깐 불장판 안에 있음", null, 1, (o,m) => o.enemyInOwnFire ? 1 : 0),
            ["inOwnGrove"] = new Sensor("내 치유 지대 안", null, 1, (o,m) => o.inOwnGrove ? 1 : 0),
            ["ownGroveActive"] = new Sensor("내가 깐 치유 지대가 경기장에 있음 (첫 회복 전 포함)", null, 1, (o,m) => o.ownGroveActive ? 1 : 0),
            ["counterReady"] = new Sensor("방패로 막아 강화된 검격 준비", null, 1, (o,m) => o.counterReady ? 1 : 0),
            ["recentHit"] = new Sensor("최근 0.5초 내 내 적중", null, 1, (o,m) => o.recentHit ? 1 : 0),
            ["recentDamage"] = new Sensor("최근 0.5초 내 내가 피해를 받음 (화상·장판 포함)", null, 1, (o,m) => o.recentDamage ? 1 : 0),
            ["recentMiss"] = new Sensor("최근 0.5초 내 내 예고 공격이 빗나감", null, 1, (o,m) => o.recentMiss ? 1 : 0),
            ["enemyMissedStrike"] = new Sensor("최근 0.5초 내 상대 예고 공격이 빗나감", null, 1, (o,m) => o.enemyMissedStrike ? 1 : 0),
            ["enemyMissedProjectile"] = new Sensor("최근 0.5초 내 상대 투사체가 명중 없이 비행을 끝냄", null, 1, (o,m) => o.enemyMissedProjectile ? 1 : 0),
            ["enemyClosing"] = new Sensor("직전 틱 상대가 나를 향해 이동", null, 1, (o,m) => o.enemyClosing ? 1 : 0),
            ["enemyRetreating"] = new Sensor("직전 틱 상대가 내 위치에서 멀어지게 이동", null, 1, (o,m) => o.enemyRetreating ? 1 : 0),
            ["enemyInMeleeRange"] = new Sensor("내가 상대 기본 공격 사거리 안에 있음", null, 1, (o,m) => o.enemyInMeleeRange ? 1 : 0),
            ["enemyGuarding"] = new Sensor("상대 방패의 피해 감소 효과가 켜져 있음", null, 1, (o,m) => o.enemyGuarding ? 1 : 0),
            ["enemyWindingUp"] = new Sensor("상대가 예고 공격 준비 중", null, 1, (o,m) => o.enemyWindingUp ? 1 : 0)
        };
        public static bool IsBooleanSensor(string id) => sensors.TryGetValue(id, out var sensor) && sensor.Boolean;

        public static Dictionary<string,string> AvailableSensors(FighterBuild build = null) =>
            sensors.ToDictionary(p => p.Key, p => {
                var sensor = p.Value;
                if (sensor.Boolean) return sensor.label + " (bool)";
                double max = sensor.Maximum(build);
                string range = double.IsPositiveInfinity(max) ? "0 이상" : "0~" + max.ToString("0.###", CultureInfo.InvariantCulture);
                return sensor.label + " (" + sensor.unit + ", " + range + ")";
            });

        sealed class Guard
        {
            public Sensor sensor;
            public string op;
            public double value;
            public bool Matches(Observation o, Memory m)
            {
                var n = sensor.read(o,m);
                if (double.IsNaN(n)) return false;
                switch (op)
                {
                    case "<": return n < value;
                    case "<=": return n <= value;
                    case ">": return n > value;
                    case ">=": return n >= value;
                    case "==": return n == value;
                    default: return n != value;
                }
            }
            public override string ToString() => sensor.Boolean
                ? sensor.label + ((value == 1) == (op == "==") ? "" : " 아님")
                : sensor.label + " " + op + " " + value.ToString("0.###",CultureInfo.InvariantCulture) + sensor.unit;
        }

        internal sealed class Intent
        {
            public Waypoint waypoint;
            public MovementUtility utility;
            public Intent skillWhenReady;
            public Move move;
            public bool band, strike, holdFire, holdSkill;
            public bool avoidEnemyFire;
            public double orbitDegrees;
            public float min, max;
            public float? targetDistance;
            public float? retreatTo;
            public bool configuredAttack;
            public SkillTarget target;
            public OffsetAim offsetAim;
            public string TargetLabel => offsetAim?.Label ?? SkillBuilds.TargetLabel(target);
            public Move onOutOfRange = Move.Wait, onCooldown = Move.Wait;

            public double RemainingOrbit(double accumulatedLeft) => orbitDegrees - (move == Move.StrafeLeft ? accumulatedLeft : -accumulatedLeft);

            void UpdateBand(double distance, Memory memory)
            {
                var currentBand = band ? this : null;
                if (memory.lastBand != currentBand) memory.bandMotion = Move.Wait;
                memory.lastBand = currentBand;
                memory.bandTarget = null;
                if (!band) return;

                // Legacy bands ignore boundary drift. Single targets already include a movement tolerance.
                const float stopTolerance = .001f;
                float startMargin = targetDistance.HasValue ? 0f : .01f;
                float inset = Mathf.Min(.04f, (max - min) * .25f);
                float retreatStop = targetDistance ?? min + inset;
                float approachStop = targetDistance ?? max - inset;
                if (distance < min - startMargin) memory.bandMotion = Move.Retreat;
                else if (distance > max + startMargin) memory.bandMotion = Move.Approach;

                if (memory.bandMotion == Move.Retreat && distance < retreatStop - stopTolerance)
                    memory.bandTarget = retreatStop;
                else if (memory.bandMotion == Move.Approach && distance > approachStop + stopTolerance)
                    memory.bandTarget = approachStop;
                else memory.bandMotion = Move.Wait;
            }

            Move Choose(Observation observation, Memory memory, bool canAttack)
            {
                if (orbitDegrees > 0 && RemainingOrbit(memory.orbitLeftDegrees) <= 0) return Move.Wait;
                if (strike && canAttack) return Move.BasicAttack;
                if (retreatTo.HasValue) return observation.distance < retreatTo.Value ? Move.Retreat : Move.Wait;
                return band && move == Move.Wait ? memory.bandMotion : move;
            }

            public Move SelectMove(FighterBuild build, Observation observation, Memory memory, out MovementDecision? flexible)
            {
                bool canAttack = observation.attackReady && observation.InMeleeRange(build);
                UpdateBand(observation.distance, memory);
                flexible = null;
                if (utility == null || (strike && canAttack))
                {
                    memory.lastUtility = null;
                    memory.previousUtilityCandidate = null;
                    return Choose(observation, memory, canAttack);
                }

                var previous = memory.lastUtility == utility ? memory.previousUtilityCandidate : null;
                var choice = utility.Choose(build, observation, previous);
                memory.lastUtility = utility;
                memory.previousUtilityCandidate = choice.candidate;
                flexible = choice;
                return choice.move;
            }

            // Range takes priority when both range and cooldown block the selected attack.
            public Move ResolveAttack(Move selected, bool inRange, bool ready)
            {
                if (!inRange) return onOutOfRange;
                return ready ? selected : onCooldown;
            }

            public string Description => (utility?.Description ?? (band ? (targetDistance.HasValue
                ? $"{targetDistance.Value:0.###}m 유지" : $"{min:0.##}~{max:0.##}m 유지") +
                (move == Move.Wait ? "" : " + " + Label(move)) :
                retreatTo.HasValue ? $"{retreatTo.Value:0.##}m까지 후퇴 · 도착하면 대기" : waypoint?.Description ?? Label(move))) +
                (orbitDegrees > 0 ? $" · 이 단계에서 {orbitDegrees:0.###}도 돌면 정지" : "") +
                (strike ? " · 사거리와 쿨다운 충족 시 기본 공격 우선" : "") +
                (holdFire ? " · 공격과 액티브 스킬 사용 금지" : holdSkill ? " · 액티브 스킬 사용 금지" : "");

            public string PreviewFor(FighterBuild build)
            {
                if (skillWhenReady != null)
                    return $"{Description} · 준비되고 닿을 때만 {SkillBuilds.ActionLabel(build.skill)} ({skillWhenReady.TargetLabel}) · 시전 불가 또는 종료 후 {Description} 계속";
                bool skill = move == Move.UseSkill;
                string action = skill ? SkillBuilds.ActionLabel(build.skill) : Description;
                if (!configuredAttack) return action;
                if (skill) action += " · " + TargetLabel;

                string cooldown = ClosesToRange(onCooldown)
                    ? (skill ? $"{Label(onCooldown)} (근접 {build.range:0.##}m까지)" : "대기 (이미 기본 공격 사거리 안)")
                    : Label(onCooldown);
                if (skill && (offsetAim == null ? target == SkillTarget.Self :
                    offsetAim.anchor == AimAnchor.Self && offsetAim.meters <= SkillBuilds.Range(build.skill)))
                    return $"{action} · 상대와 거리 무관 · 재사용 중이면 {cooldown}";

                if (offsetAim != null)
                {
                    string fallback = Label(onOutOfRange);
                    if (ClosesToRange(onOutOfRange)) fallback += " (조준점이 닿는 자리로 이동, 자리를 찾지 못하면 대기)";
                    return $"{action} · 조준점까지 {SkillBuilds.Range(build.skill):0.##}m를 넘으면 {fallback}, 사거리 안에서 재사용 중이면 {cooldown}";
                }
                float range = skill ? SkillBuilds.MaxEnemyDistance(build.skill, target) : build.range;
                string outside = ClosesToRange(onOutOfRange) ? $"{Label(onOutOfRange)} (상대와 {range:0.##}m까지)" : Label(onOutOfRange);
                return $"{action} · 사거리 {range:0.##}m 밖이면 {outside}, 사거리 안에서 재사용 중이면 {cooldown}";
            }
        }

        // Shared by the battle tick and the strategy reviewer's independent opening examples.
        // A caster closes only to casting range to start a skill. While it recharges, Approach uses melee range.
        internal static Move ResolveMove(Intent intent, Move selected, FighterBuild build, Observation observation,
            out float approachRange, out Vector2? aimApproach, MovementDecision? flexible = null)
        {
            approachRange = flexible?.approachRange ?? build.range;
            aimApproach = null;
            bool mustAvoidFire = intent?.avoidEnemyFire == true && observation.inEnemyFire;
            if (mustAvoidFire && selected == Move.Wait) return Move.ExitEnemyField;
            if (intent?.skillWhenReady != null && !mustAvoidFire && selected is not (Move.EvadeProjectile or Move.ExitEnemyField) &&
                ResolveMove(intent.skillWhenReady, Move.UseSkill, build, observation, out _, out _) == Move.UseSkill)
                return Move.UseSkill;
            Move actual = selected;
            if (selected is Move.BasicAttack or Move.AimedStrike or Move.UseSkill)
            {
                bool casting = selected == Move.UseSkill;
                var target = intent?.target ?? SkillBuilds.DefaultTarget(build.skill);
                float castRange = casting ? SkillBuilds.MaxEnemyDistance(build.skill, target) : 0f;
                bool inRange = casting ? target == SkillTarget.Self || observation.distance <= castRange + .00001 : observation.InMeleeRange(build);
                var offset = casting ? intent?.offsetAim : null;
                if (offset != null)
                {
                    var point = offset.Point(observation.position, observation.enemyPosition, observation.previousEnemyStep);
                    inRange = Vector2.Distance(observation.position, point) <= SkillBuilds.Range(build.skill) + .00001f;
                }
                bool ready = casting ? observation.skillReady : observation.attackReady;
                actual = intent?.ResolveAttack(selected, inRange, ready) ?? (inRange && ready ? selected : Move.Wait);
                if (casting && !inRange && ClosesToRange(actual))
                {
                    if (offset != null)
                    {
                        approachRange = 0;
                        aimApproach = offset.ApproachPoint(observation.position, observation.enemyPosition, observation.previousEnemyStep, SkillBuilds.Range(build.skill));
                        return aimApproach.HasValue ? actual : Move.Wait;
                    }
                    approachRange = castRange;
                }
            }
            if (ClosesToRange(actual) && observation.distance <= approachRange) return Move.Wait;
            if (actual == Move.EvadeProjectile && !observation.projectileOnCourse) return Move.Wait;
            if (actual == Move.ExitEnemyField && !observation.inEnemyFire) return Move.Wait;
            if (actual == Move.ReturnToGrove && (!observation.ownGroveActive || observation.inOwnGrove)) return Move.Wait;
            if (actual == Move.MoveToCenter && observation.centerDistance <= .00001) return Move.Wait;
            return actual;
        }

        sealed class PlanRule { public Guard[] all; public Intent intent; }
        sealed class Edge { public Guard[] all; public int next; public string why; }
        sealed class Stage { public string name, rememberSlot; public Edge[] edges; public PlanRule[] rules; }
        Stage[] stages;
        Edge[] interrupts;
        public bool HasStages => stages != null;

        internal enum SkillPolicy { Explicit, Auto, Disabled }
        internal SkillPolicy ActiveSkillPolicy { get; private set; } = SkillPolicy.Explicit;

        internal bool TryAutomaticSkill(Intent intent, FighterBuild build, Observation observation, Move action, out Vector2 target)
        {
            target = observation.position;
            if (ActiveSkillPolicy != SkillPolicy.Auto || intent?.holdFire == true || intent?.holdSkill == true) return false;
            if (intent?.avoidEnemyFire == true && observation.inEnemyFire) return false;
            bool explicitAttack = intent != null && (intent.move is (Move.BasicAttack or Move.AimedStrike) || intent.strike);
            if (explicitAttack && action is (Move.BasicAttack or Move.AimedStrike)) return false;
            return BattleSimulation.TryChooseAutomaticSkill(build.skill, observation, action, out target);
        }

        static bool IsNumber(JToken t) => t != null && (t.Type == JTokenType.Float || t.Type == JTokenType.Integer);
        static string Describe(Guard[] all) => all.Length == 0 ? "그 밖에는" : string.Join(" · ", all.Select(g => g.ToString()));
        static Guard[] Guards(JToken token, bool allowEmpty, FighterBuild build)
        {
            var a = token as JArray;
            Require(a != null && a.Count <= 6 && (allowEmpty || a.Count > 0), "조건 개수를 확인하세요.");
            return a.Select(item => {
                var t = item as JArray;
                Require(t != null && t.Count == 3 && t[0].Type == JTokenType.String && t[1].Type == JTokenType.String, "조건은 [관측값, 비교, 값]입니다.");
                Require(sensors.TryGetValue((string)t[0],out var sensor), "알 수 없는 전술 관측값입니다.");
                string op = (string)t[1];
                double value;
                if (sensor.Boolean)
                {
                    Require((op == "==" || op == "!=") && t[2].Type == JTokenType.Boolean, "참·거짓 비교를 확인하세요.");
                    value = (bool)t[2] ? 1 : 0;
                }
                else
                {
                    Require(IsNumber(t[2]) && new[]{"<","<=",">",">=","==","!="}.Contains(op), "숫자 비교를 확인하세요.");
                    value = (double)t[2];
                    Require(value >= 0 && !double.IsInfinity(value) && value <= sensor.Maximum(build) &&
                        (sensor.unit != "회" || value == Math.Truncate(value)), "전술 조건 값이 범위를 벗어났습니다.");
                }
                return new Guard { sensor = sensor, op = op, value = value };
            }).ToArray();
        }

        static readonly Move[] fallbackMoves =
        {
            Move.Wait, Move.Approach, Move.Retreat, Move.StrafeLeft, Move.StrafeRight,
            Move.DisengageLeft, Move.DisengageRight, Move.AdvanceLeft, Move.AdvanceRight, Move.Intercept,
            Move.MoveToCenter, Move.ExitEnemyField, Move.ReturnToGrove, Move.EvadeProjectile
        };

        public static Move[] AvailableFallbacks(FighterBuild build) =>
            fallbackMoves.Where(move => Permitted(move, build)).ToArray();

        static T ParseChoice<T>(JToken token, string error) where T : struct, Enum
        {
            Require(token?.Type == JTokenType.String, error);
            string id = (string)token;
            Require(Enum.TryParse(id, out T value) && value.ToString() == id && Enum.IsDefined(typeof(T), value), error);
            return value;
        }

        static Move ParseFallback(JToken token, Move[] allowed)
        {
            if (token == null) return Move.Wait;
            var fallback = ParseChoice<Move>(token, "대체 행동 이름을 확인하세요.");
            Require(Array.IndexOf(allowed, fallback) >= 0, "이 빌드로 실행할 수 없는 대체 행동입니다.");
            return fallback;
        }

        static Intent ParseAttack(JObject spec, FighterBuild build)
        {
            foreach (var field in spec.Properties())
                Require(field.Name is "action" or "target" or "onOutOfRange" or "onCooldown", "공격 행동에 알 수 없는 속성이 있습니다.");

            var move = ParseChoice<Move>(spec["action"], "공격 행동 이름을 확인하세요.");
            Require((move is Move.BasicAttack or Move.AimedStrike or Move.UseSkill) && Permitted(move, build),
                "공격 설정은 이 빌드가 실행할 수 있는 공격이나 스킬에만 지정하세요.");
            var result = new Intent { move = move, configuredAttack = true };
            if (move == Move.UseSkill) result.target = SkillBuilds.DefaultTarget(build.skill);
            if (spec["target"] != null)
            {
                Require(move == Move.UseSkill, "조준 지점은 스킬 시전에만 지정할 수 있습니다.");
                if (spec["target"] is JObject offset)
                {
                    Require(SkillBuilds.SupportsOffsetTarget(build.skill), "거리와 방향 조준은 불장판·화염탄·서리창에서 쓸 수 있습니다.");
                    Fields(offset, "anchor", "direction", "meters");
                    Require(IsNumber(offset["meters"]) && (double)offset["meters"] >= 0 &&
                        (double)offset["meters"] <= SkillBuilds.MaxAimOffset, "조준 거리(m)는 0 이상, 경기장 대각선 길이 이하여야 합니다.");
                    result.offsetAim = new OffsetAim {
                        anchor = ParseChoice<AimAnchor>(offset["anchor"], "조준 기준 위치를 확인하세요."),
                        direction = ParseChoice<AimDirection>(offset["direction"], "조준 방향을 확인하세요."),
                        meters = (float)(double)offset["meters"]
                    };
                }
                else
                {
                    result.target = ParseChoice<SkillTarget>(spec["target"], "조준 지점 이름을 확인하세요.");
                    Require(Array.IndexOf(SkillBuilds.SupportedTargets(build.skill), result.target) >= 0, "이 스킬이 지원하지 않는 조준 지점입니다.");
                }
            }
            var allowed = AvailableFallbacks(build);
            result.onOutOfRange = ParseFallback(spec["onOutOfRange"], allowed);
            result.onCooldown = ParseFallback(spec["onCooldown"], allowed);
            if (result.offsetAim?.anchor == AimAnchor.Self)
            {
                if (result.offsetAim.meters <= SkillBuilds.Range(build.skill))
                    Require(result.onOutOfRange == Move.Wait, "내 위치 기준으로 지정한 이 지점은 항상 시전 사거리 안입니다. 사거리 밖 대안을 생략하세요.");
                else
                    Require(!ClosesToRange(result.onOutOfRange), "내 위치를 따라 움직이는 사거리 밖 조준점으로는 접근할 수 없습니다. 거리를 줄이거나 다른 대안을 지정하세요.");
            }
            Require(move != Move.UseSkill || result.target != SkillTarget.Self || result.onOutOfRange == Move.Wait,
                "자기 위치를 조준하는 스킬은 상대와 거리가 멀어도 사용할 수 있습니다. 상대와 거리에 따라 움직이려면 distance 조건을 쓰세요.");
            return result;
        }

        // Less than a half-turn can be measured in a single combat tick.
        const double MaxOrbitDegrees = 180d * MatchController.Limit;

        static Intent ParseIntent(JToken token, FighterBuild build)
        {
            if (token is not JObject spec) return ParseCoreIntent(token, build);
            var body = (JObject)spec.DeepClone();
            var avoid = body["avoid"];
            var degrees = body["degrees"];
            body.Remove("avoid");
            body.Remove("degrees");
            Intent intent;
            if (body["utility"] != null)
            {
                Fields(body, "utility");
                intent = new Intent { move = Move.Wait, utility = ParseMovementUtility(body["utility"], build) };
            }
            else if (body["move"] != null)
            {
                Fields(body, "move");
                Require(body["move"].Type == JTokenType.String, "move에는 이동 행동 이름을 쓰세요.");
                intent = ParseCoreIntent(body["move"], build);
                Require(fallbackMoves.Contains(intent.move), "move에는 대기 또는 보유한 이동 행동 이름을 쓰세요.");
            }
            else if (degrees != null && body.Count == 1 && body["orbit"] != null)
            {
                string side = body["orbit"].Type == JTokenType.String ? (string)body["orbit"] : null;
                Require(side == "left" || side == "right", "각도 선회 방향은 left 또는 right입니다.");
                var move = side == "left" ? Move.StrafeLeft : Move.StrafeRight;
                Require(Permitted(move, build), "이 빌드로 선회할 수 없는 방향입니다.");
                intent = new Intent { move = move };
            }
            else intent = ParseCoreIntent(body, build);
            if (degrees != null)
            {
                Require(body["orbit"] != null && (intent.move is Move.StrafeLeft or Move.StrafeRight) &&
                    IsNumber(degrees) && (double)degrees > 0 && (double)degrees <= MaxOrbitDegrees,
                    "degrees에는 방향이 있는 선회를 마칠 각도를 양수로 지정하세요.");
                intent.orbitDegrees = (double)degrees;
            }
            if (avoid != null)
            {
                bool canWalk = intent.band || intent.waypoint != null || intent.utility != null ||
                    (fallbackMoves.Contains(intent.move) && intent.move != Move.Wait) ||
                    (intent.configuredAttack && (intent.onOutOfRange != Move.Wait || intent.onCooldown != Move.Wait));
                Require(avoid.Type == JTokenType.String && (string)avoid == "EnemyFire" && canWalk && Permitted(Move.GoTo, build),
                    "avoid는 우회 이동이 가능한 작전에 EnemyFire로 지정하세요.");
                intent.avoidEnemyFire = true;
            }
            return intent;
        }

        static Intent ParseCoreIntent(JToken token, FighterBuild build)
        {
            var result = new Intent();
            if (token.Type == JTokenType.String)
            {
                result.move = ParseChoice<Move>(token, "빌드가 실행할 수 없는 행동입니다.");
                Require(result.move != Move.GoTo, "목적지 이동에는 goTo 객체로 목적지를 지정하세요.");
                Require(actions.ContainsKey(result.move) && Permitted(result.move,build), "빌드가 실행할 수 없는 행동입니다.");
                if (result.move == Move.UseSkill) result.target = SkillBuilds.DefaultTarget(build.skill);
                return result;
            }
            var band = token as JObject;
            if (band?["goTo"] != null) return ParseWaypoint(band, build);
            if (band?["action"] != null) return ParseAttack(band, build);
            if (band?["retreatTo"] != null)
            {
                Fields(band, "retreatTo");
                Require(Permitted(Move.Retreat, build), "이 빌드는 후퇴할 수 없습니다.");
                result.move = Move.Retreat;
                result.retreatTo = WaypointNumber(band["retreatTo"], .001, 2 * BattleSimulation.CourtRadius,
                    "후퇴 목표는 경기장 대각선 길이 이내의 양수 거리입니다.");
                return result;
            }
            Require(band != null, "목표 거리 또는 거리 범위를 확인하세요.");
            bool hasOrbit = band["orbit"] != null;
            bool hasTarget = band["targetDistance"] != null;
            var fields = hasTarget ? new List<string> { "targetDistance" } : new List<string> { "min", "max" };
            if (hasOrbit) fields.Add("orbit");
            Fields(band, fields.ToArray());
            Require(!hasOrbit || band["orbit"].Type == JTokenType.String, "거리·방향 형식을 확인하세요.");
            if (hasTarget)
            {
                const float tolerance = .1f;
                float target = WaypointNumber(band["targetDistance"], build.range, 2 * BattleSimulation.CourtRadius,
                    "유지할 거리는 기본 공격 사거리부터 경기장 대각선 길이까지입니다.");
                result.targetDistance = target;
                result.min = Mathf.Max(0, target - tolerance);
                result.max = Mathf.Min((float)(2 * BattleSimulation.CourtRadius), target + tolerance);
            }
            else
            {
                Require(IsNumber(band["min"]) && IsNumber(band["max"]), "거리 범위는 숫자로 지정하세요.");
                var min = (double)band["min"];
                var max = (double)band["max"];
                Require(min >= 0 && min <= max && max >= build.range && max <= 2 * BattleSimulation.CourtRadius,
                    "목표 거리 범위가 잘못되었거나 접근 한계보다 가깝습니다.");
                result.min = (float)min;
                result.max = (float)max;
            }
            string orbit = hasOrbit ? (string)band["orbit"] : "none";
            Require(orbit == "none" || orbit == "left" || orbit == "right", "선회 방향은 left, right, none입니다.");
            result.move = orbit == "left" ? Move.StrafeLeft : orbit == "right" ? Move.StrafeRight : Move.Wait;
            Require(Permitted(Move.Approach,build) && Permitted(Move.Retreat,build) && Permitted(result.move,build), "거리 유지에 필요한 빌드 행동이 없습니다.");
            result.band = true;
            return result;
        }

        static Edge[] ParseEdges(JToken token, List<string> names, FighterBuild build)
        {
            var a = token as JArray;
            Require(a != null && a.Count <= 8, "전환은 최대 8개입니다.");
            return a.Select(row => {
                Fields(row,"all","to");
                var all = Guards(row["all"],false,build);
                int next = row["to"].Type == JTokenType.String ? names.IndexOf((string)row["to"]) : -1;
                Require(next >= 0,"전환할 단계가 없습니다.");
                return new Edge { all = all, next = next, why = Describe(all) };
            }).ToArray();
        }

        internal static Strategy AutomaticPlan(FighterBuild build)
        {
            var rule = new JObject {
                ["all"] = new JArray(),
                ["do"] = new JObject { ["utility"] = new JObject {
                    ["style"] = "Balanced",
                    ["candidates"] = new JArray(AvailableUtilityMoves(build))
                } }
            };
            var root = new JObject {
                ["version"] = 2, ["global"] = new JArray(),
                ["stages"] = new JArray(new JObject {
                    ["name"] = "자동 작전", ["next"] = new JArray(), ["rules"] = new JArray(rule)
                })
            };
            if (SkillBuilds.Active(build.skill)) root["skillPolicy"] = "Auto";
            return ParsePlan(root, build);
        }

        static Strategy ParsePlan(JObject root, FighterBuild build)
        {
            bool hasSkillPolicy = root["skillPolicy"] != null;
            if (hasSkillPolicy) Fields(root,"version","global","stages","skillPolicy");
            else Fields(root,"version","global","stages");
            // Older plans cannot express a prohibition separately from omission.
            // Keep running only their authored actions until a new plan is interpreted.
            var skillPolicy = hasSkillPolicy
                ? ParseChoice<SkillPolicy>(root["skillPolicy"], "스킬 사용 방식은 Auto, Explicit, Disabled 중 하나여야 합니다.")
                : SkillPolicy.Explicit;
            Require(skillPolicy != SkillPolicy.Auto || SkillBuilds.Active(build.skill), "자동 시전은 액티브 스킬 빌드에서만 사용할 수 있습니다.");
            var rows = root["stages"] as JArray;
            Require(rows != null && rows.Count >= 1 && rows.Count <= 8, "작전은 1~8단계입니다.");
            var names = new List<string>();
            foreach (var row in rows)
            {
                if (row is JObject stageSpec && stageSpec["remember"] != null)
                {
                    Fields(row,"name","next","rules","remember");
                }
                else Fields(row,"name","next","rules");
                string name = row["name"].Type == JTokenType.String ? (string)row["name"] : null;
                Require(!string.IsNullOrWhiteSpace(name) && name.Length <= 20 && !name.Any(char.IsControl) && !names.Contains(name), "단계 이름은 중복 없이 1~20자로 정하세요.");
                names.Add(name);
            }
            var plan = new Strategy { Json = root.ToString(Formatting.None), interrupts = ParseEdges(root["global"], names,build), stages = new Stage[rows.Count] };
            plan.ActiveSkillPolicy = skillPolicy;
            var preview = new List<string>();
            if (hasSkillPolicy && SkillBuilds.Active(build.skill))
            {
                preview.Add(skillPolicy switch {
                    SkillPolicy.Auto => "액티브 스킬 · 준비되고 상황이 맞으면 자동 사용. 투척·설치 중에는 잠시 멈춤",
                    SkillPolicy.Disabled => "액티브 스킬 · 사용 안 함",
                    _ => "액티브 스킬 · 아래 조건에서만 사용"
                });
            }
            foreach (var edge in plan.interrupts) preview.Add($"최우선 · {edge.why} → {names[edge.next]}");
            for (int i = 0; i < rows.Count; i++)
            {
                var rules = rows[i]["rules"] as JArray;
                Require(rules != null && rules.Count >= 1 && rules.Count <= 12,
                    $"{i + 1}번째 단계의 행동 목록(stages[{i}].rules)은 1~12개여야 합니다.");
                var stage = plan.stages[i] = new Stage { name = names[i], rememberSlot = RememberSlot(rows[i]["remember"]),
                    edges = ParseEdges(rows[i]["next"],names,build), rules = new PlanRule[rules.Count] };
                string heading = (i == 0 ? "시작 · " : "단계 · ") + stage.name;
                if (stage.rememberSlot != null) heading += stage.rememberSlot == DefaultPositionSlot
                    ? " · 단계에 들어갈 때 내 위치를 기억" : $" · 단계에 들어갈 때 내 위치를 ‘{stage.rememberSlot}’ 자리로 기억";
                preview.Add(heading);
                foreach (var edge in stage.edges) preview.Add($"  {edge.why} → {names[edge.next]} 단계");
                for (int j = 0; j < rules.Count; j++)
                {
                    var row = rules[j];
                    bool hasStrike = row is JObject obj && obj["strike"] != null;
                    bool hasSkill = row is JObject skillRow && skillRow["skillWhenReady"] != null;
                    bool hasHoldFire = row is JObject guardedRow && guardedRow["holdFire"] != null;
                    bool hasHoldSkill = row is JObject skillBanRow && skillBanRow["holdSkill"] != null;
                    var fields = new List<string> { "all", "do" };
                    if (hasSkill) fields.Add("skillWhenReady");
                    if (hasStrike) fields.Add("strike");
                    if (hasHoldFire) fields.Add("holdFire");
                    if (hasHoldSkill) fields.Add("holdSkill");
                    Fields(row, fields.ToArray());
                    var all = Guards(row["all"],true,build);
                    Require((all.Length == 0) == (j == rules.Count - 1), "단계 마지막에만 기본 행동이 한 번 필요합니다.");
                    var intent = ParseIntent(row["do"], build);
                    Require(intent.move != Move.UseSkill || skillPolicy == SkillPolicy.Explicit,
                        "스킬 시전 규칙을 직접 지정할 때는 Explicit 스킬 사용 방식을 선택하세요.");
                    if (hasSkill)
                    {
                        Require(skillPolicy == SkillPolicy.Explicit && SkillBuilds.Active(build.skill) &&
                            !intent.configuredAttack && intent.utility?.AllowsBasicAttack != true &&
                            (fallbackMoves.Contains(intent.move) || intent.waypoint != null),
                            "기회 시전은 Explicit 정책으로 이동 또는 대기와 함께 지정하세요.");
                        Require(row["skillWhenReady"] is JObject cast && cast.Properties().All(field => field.Name == "target"),
                            "기회 시전 설정에는 조준 지점만 지정할 수 있습니다.");
                        var attack = (JObject)row["skillWhenReady"].DeepClone();
                        attack["action"] = "UseSkill";
                        intent.skillWhenReady = ParseAttack(attack, build);
                    }
                    if (hasStrike)
                    {
                        Require(row["strike"].Type == JTokenType.Boolean, "공격 우선 여부를 확인하세요.");
                        intent.strike = (bool)row["strike"];
                        Require(!intent.strike || (!hasSkill && !intent.configuredAttack && Permitted(Move.BasicAttack,build) && intent.move != Move.AimedStrike && intent.move != Move.UseSkill), "기본 공격 우선을 사용할 수 없습니다.");
                    }
                    if (hasHoldFire)
                    {
                        Require(row["holdFire"].Type == JTokenType.Boolean, "공격 금지 여부를 확인하세요.");
                        intent.holdFire = (bool)row["holdFire"];
                        Require(!intent.holdFire || (!intent.strike && !hasSkill && intent.utility?.AllowsBasicAttack != true &&
                            intent.move is not (Move.BasicAttack or Move.AimedStrike or Move.UseSkill)),
                            "공격 금지 규칙에 공격이나 시전을 함께 지정할 수 없습니다.");
                    }
                    if (hasHoldSkill)
                    {
                        Require(row["holdSkill"].Type == JTokenType.Boolean, "스킬 금지 여부를 확인하세요.");
                        intent.holdSkill = (bool)row["holdSkill"];
                        Require(!intent.holdSkill || (!hasSkill && intent.move != Move.UseSkill),
                            "스킬 금지 규칙에 직접 시전을 함께 지정할 수 없습니다.");
                    }
                    stage.rules[j] = new PlanRule { all = all, intent = intent };
                    preview.Add($"  {Describe(all)} → {intent.PreviewFor(build)}" + (intent.avoidEnemyFire ? " · 이동 중 적 불장판 우회" : ""));
                }
            }
            var savedGoals = plan.stages.SelectMany(stage => stage.rules).Select(rule => rule.intent.waypoint)
                .Where(waypoint => waypoint?.target == WaypointTarget.SavedPosition);
            foreach (var goal in savedGoals)
                Require(plan.stages.Any(stage => stage.rememberSlot == goal.slot),
                    goal.slot == DefaultPositionSlot ? "기본 자리로 돌아가려면 저장할 단계에 remember:true를 지정하세요."
                        : $"‘{goal.slot}’ 자리를 기억하도록 지정한 단계가 없습니다.");
            if (hasSkillPolicy && skillPolicy == SkillPolicy.Explicit && SkillBuilds.Active(build.skill))
                Require(plan.stages.Any(stage => stage.rules.Any(rule => rule.intent.move == Move.UseSkill || rule.intent.skillWhenReady != null)),
                    "조건부 스킬 사용에는 스킬을 시전하는 규칙이 필요합니다. 전혀 쓰지 않으면 Disabled를 선택하세요.");
            plan.Preview = string.Join("\n",preview);
            return plan;
        }

        // Both fighters are the same animal, on opposite sides of the centre along the court diagonal.
        static Observation ExampleDuel(FighterBuild build, double hp, double distance, bool attackReady, bool skillReady)
        {
            double centerDistance = distance / 2;
            var diagonal = new Vector2(BattleSimulation.CourtHalfWidth, BattleSimulation.CourtHalfDepth).normalized;
            var position = -diagonal * (float)centerDistance;
            return new Observation {
                position = position, enemyPosition = -position,
                duelStart = new Vector2(-3, 0),
                hpRatio = hp, enemyHpRatio = 1, distance = distance, centerDistance = centerDistance,
                wallDistance = Math.Max(0, BattleSimulation.CourtHalfDepth * (1 - centerDistance / BattleSimulation.CourtRadius)),
                enemyHp = build.maxHp, missingHp = build.maxHp - (int)Math.Ceiling(build.maxHp * hp),
                enemyInMeleeRange = distance <= build.range + .00001f,
                attackReady = attackReady, skillReady = skillReady,
                attackCooldownSeconds = attackReady ? 0 : Math.Max(1, build.interval / 2) / (double)MatchController.Hz,
                skillCooldownSeconds = SkillBuilds.Active(build.skill) ? (skillReady ? 0 : SkillBuilds.Cooldown(build.skill) / (2d * MatchController.Hz)) : double.NaN,
                inSkillRange = SkillBuilds.InRange(build.skill,distance)
            };
        }

        string ExampleDecision(FighterBuild build, Observation o, Memory memory)
        {
            var intent = Evaluate(o, memory, out var name, out _);
            o.activeSkillsAllowed = ActiveSkillPolicy != SkillPolicy.Disabled && !intent.holdFire && !intent.holdSkill;
            var selected = intent.SelectMove(build, o, memory, out var flexible);
            var actual = ResolveMove(intent, selected, build, o, out float approachRange, out var aimApproach, flexible);
            if (TryAutomaticSkill(intent, build, o, actual, out _))
                return $"{name} · {SkillBuilds.ActionLabel(build.skill)} · 자동 시전 (그 외에는 {intent.Description})";
            if (actual == Move.GoTo && !intent.waypoint.NextDestination(o, memory).HasValue) actual = Move.Wait;
            string action = actual == Move.UseSkill ? SkillBuilds.ActionLabel(build.skill) : Label(actual);
            if (actual == Move.GoTo) action = intent.waypoint.Description;
            var skill = intent.skillWhenReady ?? intent;
            if (actual == Move.UseSkill && skill.configuredAttack) action += " · " + skill.TargetLabel;
            if (actual == Move.UseSkill && skill.offsetAim != null)
            {
                var point = skill.offsetAim.Point(o.position, o.enemyPosition, o.previousEnemyStep);
                action += $" (실제 조준 X {point.x:0.##}, Z {point.y:0.##}, 내 위치에서 {Vector2.Distance(o.position, point):0.##}m)";
            }
            if (aimApproach.HasValue) action += " (조준점이 닿는 자리까지)";
            else if (ClosesToRange(actual) && intent.configuredAttack) action += $" (상대와 {approachRange:0.##}m까지)";
            if (flexible.HasValue) action += " · 상황 판단 · " + flexible.Value.Label;
            if (intent.band && (actual == Move.StrafeLeft || actual == Move.StrafeRight)) action += " + " + intent.Description;
            if (intent.orbitDegrees > 0 && !intent.band && actual == intent.move) action += $" (목표 {intent.orbitDegrees:0.###}도)";
            if (intent.avoidEnemyFire && actual != Move.Wait && actual != Move.UseSkill && actual != Move.BasicAttack && actual != Move.AimedStrike)
                action += " · 이동 중 적 불장판 우회 (통과할 곳이 없으면 대기)";
            return $"{name} · {action}";
        }

        // Independent first-tick probes. Stage history remains visible in Preview.
        public List<string> OpeningExamples(FighterBuild build)
        {
            var results = new List<string>();
            if (!HasStages) return results;
            bool activeSkill = SkillBuilds.Active(build.skill);
            double skillRange = SkillBuilds.Range(build.skill);
            var distances = new List<double> { build.range };
            if (skillRange > build.range) distances.Add((build.range + skillRange) / 2);
            distances.Add(Math.Min(Math.Sqrt(208), Math.Max(build.range + 3, skillRange + 1)));
            var skillStates = activeSkill ? new[]{true,false} : new[]{build.skill == SkillBuild.Flame};
            foreach (double hp in new[]{1d,.25d})
            foreach (double distance in distances)
            foreach (bool ready in new[]{true,false})
            foreach (bool skillReady in skillStates)
            {
                var o = ExampleDuel(build, hp, distance, ready, skillReady);
                string skillState = activeSkill ? (skillReady ? ", 스킬 준비" : ", 스킬 재사용 중") : "";
                results.Add($"HP {hp:P0}, {distance:0.##}m, 쿨다운 {(ready ? "완료" : "중")}{skillState} → {ExampleDecision(build, o, new Memory())}");
            }
            if (stages.Any(stage => stage.rules.Any(rule => rule.intent.move == Move.UseSkill && rule.intent.target == SkillTarget.Between)))
            {
                double far = SkillBuilds.MaxEnemyDistance(build.skill, SkillTarget.Between) + 1;
                var o = ExampleDuel(build, 1, far, true, true);
                results.Add($"HP 100%, {far:0.##}m, 중간 지점도 사거리 밖, 스킬 준비 → {ExampleDecision(build, o, new Memory())}");
            }
            return results;
        }

        int ContextStage(Move move, params string[] sensorIds)
        {
            var watched = sensorIds.Select(id => sensors[id]).ToArray();
            bool Uses(Guard[] guards) => guards.Any(guard => watched.Contains(guard.sensor));
            if (interrupts.Any(edge => Uses(edge.all))) return 0;
            return Array.FindIndex(stages, stage => stage.edges.Any(edge => Uses(edge.all)) || stage.rules.Any(rule =>
                Uses(rule.all) || rule.intent.move == move || rule.intent.onCooldown == move || rule.intent.onOutOfRange == move));
        }

        // Independent mid-fight examples: 3m apart, self free to act, no stage history.
        public List<string> ContextExamples(FighterBuild build)
        {
            var results = new List<string>(8);
            if (!HasStages) return results;
            var neutral = ExampleDuel(build, 1, 3, true, SkillBuilds.Active(build.skill) || build.skill == SkillBuild.Flame);
            neutral.tick = 15 * MatchController.Hz;
            void Add(int stage, string situation, Observation observation)
            {
                if (results.Count == 8) return;
                var memory = new Memory();
                memory.Enter(stage, observation.tick, observation.travelled, "상황 예시");
                results.Add($"{stages[stage].name}에서 {situation} → {ExampleDecision(build, observation, memory)}");
            }

            int hitRun = ContextStage(Move.Retreat, "recentHit");
            if (hitRun >= 0)
            {
                var o = ExampleDuel(build, 1, build.range, true, neutral.skillReady);
                o.tick = neutral.tick;
                Add(hitRun, "기본 공격 사거리 안, 아직 적중 기록 없음", o);
                o.recentHit = true;
                Add(hitRun, "같은 위치에서 방금 내 공격을 적중시킴", o);
            }

            int offsetStage = Array.FindIndex(stages, stage => stage.rules.Any(rule => rule.intent.offsetAim != null));
            if (offsetStage >= 0)
            {
                var o = neutral;
                Add(offsetStage, "상대가 멈춰 있고 스킬 재사용 준비 완료", o);
                var toward = (o.enemyPosition - o.position).normalized;
                o.previousEnemyStep = new Vector2(-toward.y, toward.x) * (build.moveSpeed / MatchController.Hz);
                Add(offsetStage, "같은 거리에서 상대가 내 시야의 왼쪽으로 이동, 스킬 재사용 준비 완료", o);
            }
            int bolt = ContextStage(Move.EvadeProjectile, "incomingBolt", "projectileOnCourse", "incomingFrost", "frostOnCourse");
            if (bolt >= 0)
            {
                var o = neutral;
                o.incomingBolt = o.projectileOnCourse = true;
                o.incomingFrost = o.frostOnCourse = true;
                Add(bolt, "상대 서리창의 남은 탄도가 내 위치를 지남", o);
                o.projectileOnCourse = false;
                o.frostOnCourse = false;
                Add(bolt, "같은 서리창이 내 옆으로 빗겨 가는 탄도", o);
            }
            int field = ContextStage(Move.ExitEnemyField, "inEnemyFire");
            if (field >= 0)
            {
                var o = neutral;
                o.inEnemyFire = true;
                Add(field, "내 발밑에 상대 불장판이 깔려 첫 피해를 앞둠", o);
            }
            int grove = ContextStage(Move.ReturnToGrove, "ownGroveActive", "inOwnGrove");
            if (grove >= 0 && build.skill == SkillBuild.Grove)
            {
                var o = neutral;
                o.hpRatio = (build.maxHp / 2) / (double)build.maxHp;
                o.skillReady = false; // All three snapshots fit within this skill's cooldown, after the cast lock.
                o.skillCooldownSeconds = (SkillBuilds.Cooldown(build.skill) - MatchController.Hz) / (double)MatchController.Hz;
                o.ownGroveActive = o.inOwnGrove = true;
                Add(grove, "내 HP가 절반 이하이고 치유 지대 안, 스킬 재사용 중", o);
                o.inOwnGrove = false;
                Add(grove, "같은 체력으로 내 치유 지대 밖, 지대가 아직 남아 있음", o);
                o.ownGroveActive = false;
                o.skillCooldownSeconds = .7;
                Add(grove, "같은 체력에서 내 치유 지대가 사라짐, 스킬은 아직 재사용 중", o);
            }
            int fleeing = ContextStage(Move.Intercept, "enemyRetreating");
            if (fleeing >= 0)
            {
                var o = neutral;
                o.enemyRetreating = true;
                o.previousEnemyStep = (o.enemyPosition - o.position).normalized * (build.moveSpeed / MatchController.Hz);
                Add(fleeing, "직전 틱에 상대가 내게서 멀어짐", o);
            }
            int wall = ContextStage(Move.MoveToCenter, "wallDistance", "centerDistance");
            if (wall >= 0)
            {
                var o = neutral;
                o.wallDistance = .25;
                o.position = new Vector2(5.75f, 0);
                o.enemyPosition = new Vector2(2.75f, 0);
                o.centerDistance = 5.75; // At (5.75, 0); opponent 3m toward the centre.
                Add(wall, "내가 벽에서 0.25m, 중앙에서 5.75m", o);
            }
            return results;
        }

        static bool MatchesAll(Guard[] all, Observation observation, Memory memory)
        {
            foreach (var guard in all) if (!guard.Matches(observation,memory)) return false;
            return true;
        }
        static Edge FirstEdge(Edge[] edges, Observation o, Memory m)
        {
            foreach (var edge in edges) if (MatchesAll(edge.all,o,m)) return edge;
            return null;
        }

        internal Intent Evaluate(Observation o, Memory m, out string name, out int rule)
        {
            m.distanceOnEntry ??= o.travelled;
            m.CaptureStageEntry(o, stages[m.stage].rememberSlot);
            var global = FirstEdge(interrupts,o,m);
            var edge = global ?? FirstEdge(stages[m.stage].edges,o,m);
            if (edge != null && (edge.next != m.stage || global == null))
            {
                m.Enter(edge.next,o.tick,o.travelled,edge.why);
                m.CaptureStageEntry(o, stages[m.stage].rememberSlot);
            }
            var stage = stages[m.stage];
            name = stage.name;
            for (int i = 0; i < stage.rules.Length; i++)
            {
                if (!MatchesAll(stage.rules[i].all,o,m)) continue;
                rule = i + 1;
                if (stage.rules[i].intent.waypoint != null) m.lastWaypoint = stage.rules[i].intent.waypoint;
                return stage.rules[i].intent;
            }
            throw new InvalidOperationException("단계에 기본 행동이 없습니다.");
        }
    }
}
