using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Pomapy
{
    public enum Move
    {
        Wait, Approach, BasicAttack, Retreat, StrafeLeft, StrafeRight, AimedStrike, UseSkill,
        DisengageLeft, DisengageRight, AdvanceLeft, AdvanceRight, Intercept, MoveToCenter,
        ExitEnemyField, ReturnToGrove, EvadeProjectile, GoTo
    }

    public sealed partial class Strategy
    {
        sealed class Condition
        {
            public string field, op;
            public double number;
            public bool flag;

            public bool Matches(double hp, double distance, bool hit, bool attackReady)
            {
                if (field == "recentHit" || field == "attackReady")
                {
                    bool observed = field == "recentHit" ? hit : attackReady;
                    return (observed == flag) == (op == "==");
                }
                double value = field == "hpRatio" ? hp : distance;
                switch (op)
                {
                    case "<": return value < number;
                    case "<=": return value <= number;
                    case ">": return value > number;
                    case ">=": return value >= number;
                    case "==": return value == number;
                    default: return value != number;
                }
            }

            public override string ToString()
            {
                if (field == "recentHit") return (flag == (op == "==")) ? "내 적중 후 0.5초 이내" : "최근 0.5초간 내 적중 없음";
                if (field == "attackReady") return (flag == (op == "==")) ? "내 공격 쿨다운 완료" : "내 공격 쿨다운 중";
                return (field == "hpRatio" ? "내 체력 " : "거리 ") + op + " " +
                    (field == "hpRatio" ? number * 100 : number).ToString("0.###", CultureInfo.InvariantCulture) +
                    (field == "hpRatio" ? "%" : "m");
            }
        }

        sealed class Rule
        {
            public Condition[] conditions;
            public Move action;
        }

        readonly List<Rule> rules = new List<Rule>();
        public string Json { get; private set; }
        public string Preview { get; private set; }

        static readonly Dictionary<Move,(string label,string meaning)> actions = new Dictionary<Move,(string,string)>
        {
            { Move.AimedStrike, ("예고 공격", "방향을 고정하고 0.3초 예고 후 부채꼴 범위에 타격. 기본 공격과 쿨다운 공유") },
            { Move.UseSkill, ("스킬 시전", "선택한 빌드의 액티브 스킬을 한 번 사용") },
            { Move.Wait, ("대기", "제자리에서 대기") },
            { Move.Approach, ("접근", "기본 공격 사거리까지 상대에게 접근") },
            { Move.BasicAttack, ("기본 공격", "사거리 안에서 쿨다운이 끝났을 때 한 번 공격") },
            { Move.Retreat, ("후퇴", "상대 반대 방향으로 뛰어 거리 벌리기") },
            { Move.StrafeLeft, ("왼쪽 측면 이동", "상대를 향한 선의 왼쪽으로 돌아 달린다. 열린 공간에서는 정지한 상대를 중심으로 현재 거리에서 시계 방향으로 선회한다") },
            { Move.StrafeRight, ("오른쪽 측면 이동", "상대를 향한 선의 오른쪽으로 돌아 달린다. 열린 공간에서는 정지한 상대를 중심으로 현재 거리에서 반시계 방향으로 선회한다") },
            { Move.DisengageLeft, ("왼쪽 이탈", "왼쪽으로 비스듬히 물러나며 상대와 거리를 벌린다") },
            { Move.DisengageRight, ("오른쪽 이탈", "오른쪽으로 비스듬히 물러나며 상대와 거리를 벌린다") },
            { Move.AdvanceLeft, ("왼쪽으로 파고들기", "상대에게 왼쪽 대각선으로 접근해 사거리에서 멈춘다") },
            { Move.AdvanceRight, ("오른쪽으로 파고들기", "상대에게 오른쪽 대각선으로 접근해 사거리에서 멈춘다") },
            { Move.Intercept, ("앞길 차단", "직전 이동으로 추정한 상대의 앞길을 향해 달린다. 정지한 상대에게는 사거리까지 접근한다") },
            { Move.MoveToCenter, ("중앙으로 이동", "경기장 중앙으로 달려 도착하면 기다린다") },
            { Move.ExitEnemyField, ("적 불장판 벗어나기", "현재 밟고 있는 적 불장판 바깥으로 달린다. 이미 밖이면 기다린다") },
            { Move.ReturnToGrove, ("내 치유 지대로 복귀", "내 활성 치유 지대에 다시 들어간다. 이미 안이거나 지대가 사라졌으면 기다린다") },
            { Move.EvadeProjectile, ("투사체 경로 피하기", "공개된 적 투사체 경로에서 옆으로 비킨다. 경로 밖이면 기다리며 회피 성공은 이동 속도와 남은 시간에 달렸다") },
            { Move.GoTo, ("이동", "goTo 객체로 지정한 지점까지 일반 속도로 이동한다. 목적지와 정지 거리는 작전이 정한다") }
        };

        public static string Label(Move move) => actions[move].label;

        internal static bool Permitted(Move move, FighterBuild build)
        {
            if (move == Move.UseSkill) return SkillBuilds.Active(build.skill);
            if (move == Move.Wait) return true;
            if (move is Move.DisengageLeft or Move.DisengageRight or Move.AdvanceLeft or Move.AdvanceRight)
            {
                var side = move is Move.DisengageLeft or Move.AdvanceLeft ? Move.StrafeLeft : Move.StrafeRight;
                var radial = move is Move.AdvanceLeft or Move.AdvanceRight ? Move.Approach : Move.Retreat;
                return Permitted(radial, build) && Permitted(side, build);
            }
            if (move == Move.ReturnToGrove && build.skill != SkillBuild.Grove) return false;
            if (move is Move.Intercept or Move.MoveToCenter or Move.ExitEnemyField or Move.ReturnToGrove or Move.EvadeProjectile or Move.GoTo)
                return Permitted(Move.Approach, build) && Permitted(Move.Retreat, build) &&
                    Permitted(Move.StrafeLeft, build) && Permitted(Move.StrafeRight, build);
            return Array.IndexOf(build.allowed, move.ToString()) >= 0;
        }

        internal static bool ClosesToRange(Move move) =>
            move is Move.Approach or Move.AdvanceLeft or Move.AdvanceRight or Move.Intercept;

        public static Dictionary<string,string> AvailableActions(FighterBuild build) =>
            actions.Where(pair => Permitted(pair.Key, build)).ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.meaning);

        static void Require(bool valid, string why)
        {
            if (!valid) throw new FormatException(why);
        }

        static void Fields(JToken token, params string[] names)
        {
            if (token is JObject obj && obj.Count == names.Length && names.All(key => obj[key] != null)) return;
            string path = string.IsNullOrEmpty(token?.Path) ? "$" : token.Path;
            throw new FormatException($"규칙 JSON의 필드가 계약과 다릅니다. 위치 {path}, 필요한 필드 {string.Join(", ", names)}.");
        }

        public static JObject ReadRuleJson(string json)
        {
            Require(!string.IsNullOrWhiteSpace(json) && json.Length <= 16384, "규칙 JSON의 크기를 확인하세요.");
            // JSON.NET also accepts JavaScript literals. Restrict its input to JSON tokens.
            const string str = @"""(?:[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*""";
            const string number = @"-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?";
            const string token = @"\G(?:" + str + @"|[{}\[\],: \t\r\n]|(?:true|false|null|" + number + @")(?=[ \t\r\n,\]}]|$))";
            int consumed = 0;
            foreach (Match m in Regex.Matches(json, token)) consumed += m.Length;
            Require(consumed == json.Length && !Regex.IsMatch(Regex.Replace(json, str, "\"\""), @",\s*[\]}]"), "올바른 JSON이 아닙니다.");
            using var reader = new JsonTextReader(new System.IO.StringReader(json)) { DateParseHandling = DateParseHandling.None };
            var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Require(!reader.Read(), "규칙 JSON에는 객체 하나만 들어 있어야 합니다.");
            return root;
        }

        public static Strategy Parse(string json, FighterBuild build)
        {
            var root = ReadRuleJson(json);
            if (root["unsupported"]?.Type == JTokenType.String)
                throw new FormatException((string)root["unsupported"]);
            if (root["version"]?.Type == JTokenType.Integer && (long)root["version"] == 2) return ParsePlan(root, build);
            Fields(root, "version", "rules");
            Require(root["version"].Type == JTokenType.Integer && (long)root["version"] == 1, "지원하지 않는 규칙 버전입니다.");
            var rows = root["rules"] as JArray;
            Require(rows != null && rows.Count >= 1 && rows.Count <= 12, "규칙은 1~12개여야 합니다.");
            var strategy = new Strategy { Json = root.ToString(Formatting.None) };
            var lines = new List<string>();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                Fields(row, "all", "do");
                var all = row["all"] as JArray;
                Require(all != null && all.Count <= 6 && (all.Count == 0) == (i == rows.Count - 1),
                    "마지막 행에만 기본 행동이 한 번 필요합니다.");
                var action = row["do"];
                string id = action.Type == JTokenType.String ? (string)action : "";
                Require(Enum.TryParse(id, out Move move) && move.ToString() == id &&
                    (move is Move.Wait or Move.Approach or Move.BasicAttack or Move.Retreat or Move.StrafeLeft or Move.StrafeRight) &&
                    Permitted(move, build), "사용할 수 없는 행동입니다.");
                var rule = new Rule { action = move, conditions = all.Select(ParseCondition).ToArray() };
                strategy.rules.Add(rule);
                lines.Add((all.Count == 0 ? "그 밖에는" : string.Join(" · ", rule.conditions.Select(c => c.ToString()))) + " → " + Label(rule.action));
            }
            strategy.Preview = string.Join("\n", lines);
            return strategy;
        }

        static Condition ParseCondition(JToken token)
        {
            var t = token as JArray;
            Require(t != null && t.Count == 3 && t[0].Type == JTokenType.String && t[1].Type == JTokenType.String, "조건은 [관측값, 비교, 값] 형식이어야 합니다.");
            var c = new Condition { field = (string)t[0], op = (string)t[1] };
            if (c.field == "recentHit" || c.field == "attackReady")
            {
                Require((c.op == "==" || c.op == "!=") && t[2].Type == JTokenType.Boolean, "적중·공격 준비 상태는 참·거짓으로 비교하세요.");
                c.flag = (bool)t[2];
                return c;
            }
            Require(c.field == "hpRatio" || c.field == "distance", "지원하지 않는 관측값입니다.");
            Require(new[] { "<", "<=", ">", ">=", "==", "!=" }.Contains(c.op) &&
                (t[2].Type == JTokenType.Float || t[2].Type == JTokenType.Integer), "수치 비교 형식을 확인하세요.");
            c.number = (double)t[2];
            Require(c.number >= 0 && c.number <= (c.field == "hpRatio" ? 1 : Math.Sqrt(208)), "체력 비율 또는 거리가 경기 범위를 벗어났습니다.");
            return c;
        }

        public Move Select(double ratio, double distance, bool hit, out int ruleNumber, bool attackReady = true)
        {
            for (int i = 0; i < rules.Count; i++)
            {
                bool matches = true;
                foreach (var c in rules[i].conditions)
                    if (!c.Matches(ratio, distance, hit, attackReady)) { matches = false; break; }
                if (matches) { ruleNumber = i + 1; return rules[i].action; }
            }
            throw new InvalidOperationException("누락된 기본 행동");
        }
    }
}
