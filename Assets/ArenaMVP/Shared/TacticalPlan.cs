using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pomapy
{
    public sealed partial class Strategy
    {
        // Owned by a seat, never by a draft. Counters are relative to the active stage.
        internal sealed class Memory
        {
            public int stage, entered, hits, taken;
            public string reason = "작전 시작";
            public void Enter(int next, int tick, string why)
            {
                stage = next;
                entered = tick;
                hits = taken = 0;
                reason = why;
            }
        }

        internal struct Observation
        {
            public double hpRatio, distance;
            public int tick;
            public bool recentHit, attackReady, enemyClosing, enemyWindingUp, skillReady, inSkillRange, inEnemyFire, inOwnGrove, counterReady, incomingBolt;
        }

        sealed class Sensor
        {
            public string label, unit;
            public double max;
            public Func<Observation,Memory,double> read;
            public bool Boolean => unit == null;
            public Sensor(string label, string unit, double max, Func<Observation,Memory,double> read)
            {
                this.label = label;
                this.unit = unit;
                this.max = max;
                this.read = read;
            }
        }
        static readonly Dictionary<string,Sensor> sensors = new Dictionary<string,Sensor>
        {
            ["hpRatio"] = new Sensor("내 체력 비율", "", 1, (o,m) => o.hpRatio),
            ["distance"] = new Sensor("상대와 거리", "m", Math.Sqrt(208), (o,m) => o.distance),
            ["combatSeconds"] = new Sensor("경기 전투 시간", "초", MatchController.Limit / MatchController.Hz, (o,m) => o.tick / (double)MatchController.Hz),
            ["stageSeconds"] = new Sensor("현재 단계 경과", "초", MatchController.Limit / MatchController.Hz, (o,m) => (o.tick - m.entered) / (double)MatchController.Hz),
            ["hitsDealt"] = new Sensor("이 단계에서 직접 맞힌 횟수 (화상·장판 제외)", "회", MatchController.Limit, (o,m) => m.hits),
            ["hitsTaken"] = new Sensor("이 단계에서 직접 맞은 횟수 (화상·장판 제외)", "회", MatchController.Limit, (o,m) => m.taken),
            ["attackReady"] = new Sensor("내 공격 준비 완료", null, 1, (o,m) => o.attackReady ? 1 : 0),
            ["skillReady"] = new Sensor("선택 빌드의 발동 조건 준비", null, 1, (o,m) => o.skillReady ? 1 : 0),
            ["inSkillRange"] = new Sensor("선택한 액티브 스킬의 사거리 안", null, 1, (o,m) => o.inSkillRange ? 1 : 0),
            ["incomingBolt"] = new Sensor("상대 투사체 준비 또는 비행 중", null, 1, (o,m) => o.incomingBolt ? 1 : 0),
            ["inEnemyFire"] = new Sensor("상대 불장판 안", null, 1, (o,m) => o.inEnemyFire ? 1 : 0),
            ["inOwnGrove"] = new Sensor("내 치유 지대 안", null, 1, (o,m) => o.inOwnGrove ? 1 : 0),
            ["counterReady"] = new Sensor("방패로 막아 강화된 검격 준비", null, 1, (o,m) => o.counterReady ? 1 : 0),
            ["recentHit"] = new Sensor("최근 0.5초 내 내 적중", null, 1, (o,m) => o.recentHit ? 1 : 0),
            ["enemyClosing"] = new Sensor("직전 틱 상대가 나를 향해 이동", null, 1, (o,m) => o.enemyClosing ? 1 : 0),
            ["enemyWindingUp"] = new Sensor("상대가 예고 공격 준비 중", null, 1, (o,m) => o.enemyWindingUp ? 1 : 0)
        };
        public static Dictionary<string,string> AvailableSensors() =>
            sensors.ToDictionary(p => p.Key, p => p.Value.label + (p.Value.Boolean ? " (bool)" : " (" + p.Value.unit + ", 0~" + p.Value.max.ToString("0.###", CultureInfo.InvariantCulture) + ")"));

        sealed class Guard
        {
            public Sensor sensor;
            public string op;
            public double value;
            public bool Matches(Observation o, Memory m)
            {
                var n = sensor.read(o,m);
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
            public Move move;
            public bool band, strike;
            public float min, max;
            public Move Choose(double distance, bool canAttack)
            {
                if (strike && canAttack) return Move.BasicAttack;
                if (!band || move != Move.Wait) return move;
                return distance < min ? Move.Retreat : distance > max ? Move.Approach : Move.Wait;
            }
            public string Description => (band ? $"{min:0.##}~{max:0.##}m 유지" +
                (move == Move.Wait ? "" : " + " + Label(move)) : Label(move)) +
                (strike ? " · 사거리와 쿨다운 충족 시 기본 공격 우선" : "");
        }
        sealed class PlanRule { public Guard[] all; public Intent intent; }
        sealed class Edge { public Guard[] all; public int next; public string why; }
        sealed class Stage { public string name; public Edge[] edges; public PlanRule[] rules; }
        Stage[] stages;
        Edge[] interrupts;
        public bool HasStages => stages != null;

        static bool IsNumber(JToken t) => t != null && (t.Type == JTokenType.Float || t.Type == JTokenType.Integer);
        static string Describe(Guard[] all) => all.Length == 0 ? "그 밖에는" : string.Join(" · ", all.Select(g => g.ToString()));
        static Guard[] Guards(JToken token, bool allowEmpty)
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
                    Require(value >= 0 && value <= sensor.max && (sensor.unit != "회" || value == Math.Truncate(value)), "전술 조건 값이 범위를 벗어났습니다.");
                }
                return new Guard { sensor = sensor, op = op, value = value };
            }).ToArray();
        }

        static Intent ParseIntent(JToken token, FighterBuild build)
        {
            var result = new Intent();
            if (token.Type == JTokenType.String)
            {
                string id = (string)token;
                Require(Enum.TryParse(id, out result.move) && result.move.ToString() == id &&
                    actions.ContainsKey(result.move) && Permitted(result.move,build), "빌드가 실행할 수 없는 행동입니다.");
                return result;
            }
            var band = token as JObject;
            Require(band != null, "목표 거리는 min, max 형식입니다.");
            bool hasOrbit = band["orbit"] != null;
            if (hasOrbit) Fields(band,"min","max","orbit"); else Fields(band,"min","max");
            Require(IsNumber(token["min"]) && IsNumber(token["max"]) && (!hasOrbit || band["orbit"].Type == JTokenType.String), "거리·방향 형식을 확인하세요.");
            var min = (double)token["min"];
            var max = (double)token["max"];
            Require(min >= 0 && min <= max && max >= build.range && max <= Math.Sqrt(208), "목표 거리 범위가 잘못되었거나 접근 한계보다 가깝습니다.");
            string orbit = hasOrbit ? (string)band["orbit"] : "none";
            Require(orbit == "none" || orbit == "left" || orbit == "right", "선회 방향은 left, right, none입니다.");
            result.move = orbit == "left" ? Move.StrafeLeft : orbit == "right" ? Move.StrafeRight : Move.Wait;
            Require(Permitted(Move.Approach,build) && Permitted(Move.Retreat,build) && Permitted(result.move,build), "거리 유지에 필요한 빌드 행동이 없습니다.");
            result.band = true;
            result.min = (float)min;
            result.max = (float)max;
            return result;
        }

        static Edge[] ParseEdges(JToken token, List<string> names)
        {
            var a = token as JArray;
            Require(a != null && a.Count <= 8, "전환은 최대 8개입니다.");
            return a.Select(row => {
                Fields(row,"all","to");
                var all = Guards(row["all"],false);
                int next = row["to"].Type == JTokenType.String ? names.IndexOf((string)row["to"]) : -1;
                Require(next >= 0,"전환할 단계가 없습니다.");
                return new Edge { all = all, next = next, why = Describe(all) };
            }).ToArray();
        }

        static Strategy ParsePlan(JObject root, FighterBuild build)
        {
            Fields(root,"version","global","stages");
            var rows = root["stages"] as JArray;
            Require(rows != null && rows.Count >= 1 && rows.Count <= 8, "작전은 1~8단계입니다.");
            var names = new List<string>();
            foreach (var row in rows)
            {
                Fields(row,"name","next","rules");
                string name = row["name"].Type == JTokenType.String ? (string)row["name"] : null;
                Require(!string.IsNullOrWhiteSpace(name) && name.Length <= 20 && !name.Any(char.IsControl) && !names.Contains(name), "단계 이름은 중복 없이 1~20자로 정하세요.");
                names.Add(name);
            }
            var plan = new Strategy { Json = root.ToString(Formatting.None), interrupts = ParseEdges(root["global"], names), stages = new Stage[rows.Count] };
            var preview = new List<string>();
            foreach (var edge in plan.interrupts) preview.Add($"최우선 · {edge.why} → {names[edge.next]}");
            for (int i = 0; i < rows.Count; i++)
            {
                var rules = rows[i]["rules"] as JArray;
                Require(rules != null && rules.Count >= 1 && rules.Count <= 12, "단계 행동은 1~12개입니다.");
                var stage = plan.stages[i] = new Stage { name = names[i], edges = ParseEdges(rows[i]["next"],names), rules = new PlanRule[rules.Count] };
                preview.Add((i == 0 ? "시작 · " : "단계 · ") + stage.name);
                foreach (var edge in stage.edges) preview.Add($"  {edge.why} → {names[edge.next]} 단계");
                for (int j = 0; j < rules.Count; j++)
                {
                    var row = rules[j];
                    bool hasStrike = row is JObject obj && obj["strike"] != null;
                    if (hasStrike) Fields(row,"all","do","strike"); else Fields(row,"all","do");
                    var all = Guards(row["all"],true);
                    Require((all.Length == 0) == (j == rules.Count - 1), "단계 마지막에만 기본 행동이 한 번 필요합니다.");
                    var intent = ParseIntent(row["do"], build);
                    if (hasStrike)
                    {
                        Require(row["strike"].Type == JTokenType.Boolean, "공격 우선 여부를 확인하세요.");
                        intent.strike = (bool)row["strike"];
                        Require(!intent.strike || (Permitted(Move.BasicAttack,build) && intent.move != Move.AimedStrike && intent.move != Move.UseSkill), "기본 공격 우선을 사용할 수 없습니다.");
                    }
                    stage.rules[j] = new PlanRule { all = all, intent = intent };
                    string action = intent.move == Move.UseSkill ? SkillBuilds.ActionLabel(build.skill) : intent.Description;
                    preview.Add($"  {Describe(all)} → {action}");
                }
            }
            plan.Preview = string.Join("\n",preview);
            return plan;
        }

        // Independent first-tick probes. Stage history remains visible in Preview.
        public List<string> OpeningExamples(FighterBuild build)
        {
            var results = new List<string>();
            bool activeSkill = SkillBuilds.Active(build.skill);
            double far = Math.Max(build.range + 3, SkillBuilds.Range(build.skill) + 1);
            var skillStates = activeSkill ? new[]{true,false} : new[]{build.skill == SkillBuild.Flame};
            foreach (double hp in new[]{1d,.25d})
            foreach (double distance in new[]{(double)build.range, Math.Min(Math.Sqrt(208),far)})
            foreach (bool ready in new[]{true,false})
            foreach (bool skillReady in skillStates)
            {
                var o = new Observation { hpRatio = hp, distance = distance, attackReady = ready, skillReady = skillReady, inSkillRange = SkillBuilds.InRange(build.skill,distance) };
                var intent = Evaluate(o,new Memory(),out var name,out _);
                bool canAttack = ready && distance <= build.range;
                var selected = intent.Choose(distance,canAttack);
                var actual = selected;
                if (((selected == Move.BasicAttack || selected == Move.AimedStrike) && !canAttack) ||
                    (selected == Move.UseSkill && !(o.inSkillRange && o.skillReady)) || (selected == Move.Approach && distance <= build.range)) actual = Move.Wait;
                string movement = intent.band && (actual == Move.StrafeLeft || actual == Move.StrafeRight)
                    ? " + " + intent.Description : "";
                string skillState = activeSkill ? (skillReady ? ", 스킬 준비" : ", 스킬 재사용 중") : "";
                string action = actual == Move.UseSkill ? SkillBuilds.ActionLabel(build.skill) : Label(actual);
                results.Add($"HP {hp:P0}, {distance:0.##}m, 쿨다운 {(ready ? "완료" : "중")}{skillState} → {name} · {action}{movement}");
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
            var global = FirstEdge(interrupts,o,m);
            var edge = global ?? FirstEdge(stages[m.stage].edges,o,m);
            if (edge != null && (edge.next != m.stage || global == null)) m.Enter(edge.next,o.tick,edge.why);
            var stage = stages[m.stage];
            name = stage.name;
            for (int i = 0; i < stage.rules.Length; i++)
            {
                if (!MatchesAll(stage.rules[i].all,o,m)) continue;
                rule = i + 1;
                return stage.rules[i].intent;
            }
            throw new InvalidOperationException("단계에 기본 행동이 없습니다.");
        }
    }
}
