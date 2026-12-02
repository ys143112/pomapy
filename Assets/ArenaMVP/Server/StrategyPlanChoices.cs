using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Pomapy
{
    // Keys point to server-owned rows and predicates. Model output never becomes executable JSON.
    internal sealed class StrategyPlanChoices
    {
        readonly JObject actionLabels = new JObject(), guardLabels = new JObject();
        readonly Dictionary<string,JArray> rows = new Dictionary<string,JArray>();
        readonly Dictionary<string,(string sensor, JToken value)> guards = new Dictionary<string,(string,JToken)>();
        readonly JObject excerpts = new JObject();
        readonly string sentence;
        readonly FighterBuild build;
        internal readonly JObject Questions;

        public StrategyPlanChoices(string sentence, FighterBuild build)
        {
            this.sentence = sentence;
            this.build = build;
            var available = Strategy.AvailableActions(build);
            bool canDodgeReturn = available.ContainsKey("EvadeProjectile") && available.ContainsKey("GoTo");
            foreach (var action in available)
            {
                if (action.Key == "GoTo" || action.Key == "UseSkill") continue;
                AddAction(action.Key, action.Value, action.Key);
                if (available.ContainsKey("BasicAttack") && action.Key != "BasicAttack" && action.Key != "AimedStrike")
                    AddAction(action.Key + "Strike", action.Value + ". 사거리 안에서 기본 공격 우선", action.Key, true);
            }
            if (available.ContainsKey("GoTo"))
                AddAction("DuelStart", "경기 시작 때 내 자리로 이동", new JObject { ["goTo"] = "DuelStart" });
            if (available.ContainsKey("Approach") && available.ContainsKey("AimedStrike"))
                AddAction("ApproachAimed", "예고 공격 사거리까지 접근한 뒤 방향을 고정하고 공격",
                    new JObject { ["action"] = "AimedStrike", ["onOutOfRange"] = "Approach" });
            if (available.ContainsKey("Approach") && available.ContainsKey("BasicAttack"))
                foreach (var side in new[] { "StrafeLeft", "StrafeRight" }.Where(available.ContainsKey))
                    AddAction("Fight" + side, "붙어서 기본 공격, 재사용 대기 중 " + available[side],
                        new JObject { ["action"] = "BasicAttack", ["onOutOfRange"] = "Approach", ["onCooldown"] = side });
            void AddCast(string id, string where, JToken target, bool canChase)
            {
                if (rows.ContainsKey("Cast" + id)) return;
                var cast = new JObject { ["action"] = "UseSkill", ["target"] = target };
                string label = SkillBuilds.ActionLabel(build.skill) + " · " + where;
                AddAction("Cast" + id, label + ". 사거리 밖에서 대기", cast);
                if (canChase && available.ContainsKey("Approach"))
                {
                    var chase = (JObject)cast.DeepClone();
                    chase["onOutOfRange"] = "Approach";
                    AddAction("ChaseCast" + id, label + ". 사거리 밖이면 접근", chase);
                }
            }
            foreach (var target in SkillBuilds.SupportedTargets(build.skill))
                AddCast(target.ToString(), SkillBuilds.TargetLabel(target), target.ToString(), target != SkillTarget.Self);

            var sensors = Strategy.AvailableSensors(build);
            foreach (string id in new[] { "enemyClosing", "enemyRetreating", "attackReady", "skillReady", "recentHit",
                "enemyWindingUp", "projectileOnCourse", "frostOnCourse", "incomingFrost", "inEnemyFire",
                "inOwnGrove", "enemyGuarding", "inSkillRange", "enemyInMeleeRange", "recentDamage" })
                AddGuard(id, true, sensors[id]);
            AddGuard("hitsDealt", 1, "내가 상대에게 첫 직접 공격을 맞혔을 때");
            AddGuard("hitsTaken", 1, "내가 상대의 직접 공격에 처음 맞았을 때");

            foreach (Match m in Regex.Matches(sentence,
                @"(?<half>절반|반피)|(?<n>-?\d+(?:\.\d+)?|다섯|여섯|일곱|여덟|아홉|한|두|세|네|열)\s*(?<unit>퍼센트|프로|%|미터|m|초|번째|번|회|대)", RegexOptions.IgnoreCase))
            {
                string unit = m.Groups["unit"].Value.ToLowerInvariant();
                double n = m.Groups["half"].Success ? 50 : Number(m.Groups["n"].Value);
                if (n < 0 || double.IsInfinity(n)) continue;
                if (m.Groups["half"].Success || unit is "%" or "퍼센트" or "프로")
                {
                    if (n <= 100) foreach (string id in new[] { "hpRatio", "enemyHpRatio" })
                        AddGuard(id, n / 100, sensors[id] + " · " + m.Value);
                }
                else if (unit is "m" or "미터")
                {
                    if (SkillBuilds.SupportsOffsetTarget(build.skill) && n > 0 && n <= SkillBuilds.MaxAimOffset)
                    {
                        string id = "Forward" + n.ToString("R", CultureInfo.InvariantCulture);
                        AddCast(id, "상대가 움직이는 방향으로 현재 위치보다 " + m.Value + " 앞",
                            new JObject { ["anchor"] = "Enemy", ["direction"] = "EnemyTravel", ["meters"] = n }, true);
                    }
                    foreach (string id in new[] { "distance", "stageTravel", "wallDistance", "centerDistance" })
                        AddGuard(id, n, sensors[id] + " · " + m.Value);
                    if (n >= build.range && n + 0.1 <= Math.Sqrt(208) && available.ContainsKey("Approach") && available.ContainsKey("Retreat"))
                    {
                        string key = "Keep" + n.ToString("R", CultureInfo.InvariantCulture);
                        if (!rows.ContainsKey(key))
                        {
                            AddAction(key, m.Value + " 간격 유지. 가까우면 물러나고 멀면 접근",
                                new JObject { ["min"] = n - 0.1, ["max"] = n + 0.1 });
                            foreach (var side in new[] { "left", "right" })
                            {
                                var move = side == "left" ? Move.StrafeLeft : Move.StrafeRight;
                                if (available.ContainsKey(move.ToString()))
                                    AddAction(key + side, m.Value + " 반지름으로 " + Strategy.Label(move),
                                        new JObject { ["min"] = n - 0.1, ["max"] = n + 0.1, ["orbit"] = side });
                            }
                            AddAction(key + "Retreat", m.Value + "까지 물러나고 그 이상이면 제자리. 접근하지 않음", "Wait");
                            rows[key + "Retreat"].AddFirst(new JObject {
                                ["all"] = new JArray { new JArray("distance", "<", n) }, ["do"] = "Retreat"
                            });
                        }
                    }
                }
                else if (unit == "초")
                {
                    foreach (string id in new[] { "stageSeconds", "combatSeconds" })
                        AddGuard(id, n, sensors[id] + " · " + m.Value);
                }
                else if (n >= 1 && n == Math.Floor(n))
                {
                    foreach (string id in new[] { "hitsDealt", "hitsTaken", "stageCasts" })
                        AddGuard(id, n, sensors[id] + " · " + m.Value);
                }
            }

            foreach (string fragment in Regex.Split(sentence, @"(?:[,，;；!?\n]|(?<!\d)\.|\.(?!\d)|(?<=뒤)\s+|(?<=다음)\s+|(?<=하고)\s+)"))
            {
                var trimmed = fragment.Trim();
                if (trimmed.Length > 0 && excerpts.Count < 32) excerpts["part" + excerpts.Count] = trimmed;
            }
            if (excerpts.Count == 1 && (string)excerpts["part0"] == sentence) excerpts.RemoveAll();
            excerpts["whole"] = sentence;
            var shapes = new JObject {
                ["single"] = "지속 행동 하나. 접근하며 기본 공격처럼 선택지 하나로 표현되는 조합 포함",
                ["conditional"] = "한 조건이 참인 동안 행동을 바꾸고 거짓이면 평소 행동. 매 순간 다시 판단",
                ["sequence"] = "평소 행동을 하다가 한 조건을 충족한 뒤 다음 행동으로 영구 전환. 직접 명중·피격 횟수 포함",
                ["repeat"] = "첫 조건에서 두 번째 행동으로, 두 번째 조건에서 첫 행동으로 돌아가 반복",
                ["unsupported"] = "장착 빌드에 없거나 가능한 행동·조건·순서만으로 전체 지시를 보존할 수 없음"
            };
            if (canDodgeReturn) shapes["dodgeReturn"] = "서리창 경로 회피, 비행이 끝나면 직전 자리 복귀, 다음 창을 기다림. 추가 행동 없음";
            actionLabels["unsupported"] = "이 중 원문이 요구한 행동을 표현할 수 없음";
            guardLabels["unsupported"] = "해당하는 관측과 원문 수치가 없음";
            Questions = new JObject {
                ["shape"] = GeminiStrategyClient.Choice("원문 전체의 실행 구조는 무엇인가? 금지·횟수·순서·주체·단위까지 모두 보존해야 한다.", shapes),
                ["normal"] = GeminiStrategyClient.Choice("조건 전 또는 조건이 거짓일 때 내 행동은? 단일 행동이면 그 행동. '두 번 맞히면'은 먼저 접근해 기본 공격, '맞으면'은 별도 지시 없으면 대기. 금지된 공격·추격을 추가하지 않는다.", actionLabels),
                ["changed"] = GeminiStrategyClient.Choice("조건 충족 시 내 행동은 무엇인가? 공격 지시와 공격 금지를 구별한다.", actionLabels)
            };
            if (excerpts.Count > 1)
                Questions["problem"] = GeminiStrategyClient.Choice("실행하기 가장 어려운 지시의 원문 구절은? 문장 전체의 관계가 원인이면 whole.", excerpts);
            var comparisons = new JObject { ["lt"]="미만", ["le"]="이하", ["gt"]="초과", ["ge"]="이상", ["eq"]="정확히 같음 또는 참", ["ne"]="같지 않음 또는 거짓" };
            void AskGuard(string prefix, string purpose)
            {
                Questions[prefix + "Guard"] = GeminiStrategyClient.Choice(purpose + " 관측값과 원문의 양은? 맞히면 직접 가한 명중, 맞으면 받은 명중이다.", guardLabels);
                Questions[prefix + "Comparison"] = GeminiStrategyClient.Choice(purpose + " 비교는? N번 달성하거나 N초가 지나면 이상.", comparisons);
            }
            AskGuard("enter", "평소 행동에서 다음 행동으로 바뀌는 조건의");
            AskGuard("return", "반복 시 두 번째 행동을 마치고 처음으로 돌아가는 조건의");
            if (SkillBuilds.Active(build.skill))
            {
                var fallback = new JObject();
                foreach (var move in Strategy.AvailableFallbacks(build)) fallback[move.ToString()] = Strategy.Label(move);
                fallback["unsupported"] = "원문이 요구한 스킬 재사용 중 행동을 표현할 수 없음";
                foreach (var id in new[] { "normal", "changed" })
                {
                    string when = id == "normal" ? "평소 행동" : "조건 달성 후 행동";
                    Questions[id + "Cooldown"] = GeminiStrategyClient.Choice(when + "에서 내 스킬을 다시 쓸 때까지 어떻게 움직이는가? 별도 지시가 없으면 Wait.", fallback);
                    Questions[id + "Route"] = GeminiStrategyClient.Choice(when + "에서 스킬 사거리 접근이나 재사용 대기 중 적 불장판을 우회하라고 했는가?",
                        new JObject { ["direct"] = "별도 우회 지시 없음", ["avoid"] = "적 불장판을 피해 이동" });
                }
            }
        }

        static double Number(string text) => text switch {
            "한" => 1, "두" => 2, "세" => 3, "네" => 4, "다섯" => 5, "여섯" => 6,
            "일곱" => 7, "여덟" => 8, "아홉" => 9, "열" => 10,
            _ => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.PositiveInfinity
        };

        void AddAction(string key, string label, JToken action, bool strike = false)
        {
            if (actionLabels.Count >= 254) throw new FormatException("행동의 거리 지정이 너무 많습니다. 작전을 나눠 주세요.");
            actionLabels[key] = label;
            var row = new JObject { ["all"] = new JArray(), ["do"] = action };
            if (strike) row["strike"] = true;
            rows.Add(key, new JArray(row));
        }

        void AddGuard(string sensor, JToken value, string description)
        {
            string key = sensor + "_" + value.ToString(Newtonsoft.Json.Formatting.None).Replace('.', '_');
            if (guards.ContainsKey(key)) return;
            if (guardLabels.Count >= 254) throw new FormatException("비교할 수치가 너무 많습니다. 조건을 줄여 주세요.");
            guardLabels[key] = description;
            guards.Add(key, (sensor, value));
        }

        internal string Excerpt(JObject answers)
        {
            if (Questions["problem"] == null) return sentence;
            try { return (string)excerpts[GeminiStrategyClient.Read(answers, Questions, "problem")]; }
            catch (FormatException) { return sentence; }
        }

        internal JObject ReviewQuestions()
        {
            var choices = (JObject)excerpts.DeepClone();
            choices["ok"] = "모든 지시와 수치, 주체, 순서, 금지를 보존했고 임의 행동도 없음";
            return new JObject { ["coverage"] = GeminiStrategyClient.Choice(
                "원문과 서버의 실행 미리보기를 대조해 처음 누락되거나 달라진 구절을 선택한다. " +
                "두 번 맞히기 전에는 교전이 가능한지, 피격과 명중을 구분하는지, 금지한 추격·공격을 하는지도 본다. 모두 맞을 때만 ok.",
                choices) };
        }

        internal Strategy Compile(JObject answers)
        {
            string Pick(string id) => GeminiStrategyClient.Read(answers, Questions, id);
            string shape = Pick("shape");
            if (shape == "unsupported") throw new FormatException("현재 빌드와 지원하는 행동·조건으로 이 지시를 모두 표현할 수 없습니다.");
            if (shape == "dodgeReturn") return Strategy.Parse(StrategyCompiler.DodgeAndReturnPlan, build);
            JArray Rows(string id)
            {
                if (!rows.TryGetValue(Pick(id), out var selected)) throw new FormatException("빌드에서 실행할 행동을 정할 수 없습니다.");
                var result = (JArray)selected.DeepClone();
                if (result[0]["do"] is JObject attack && (string)attack["action"] == "UseSkill")
                {
                    var fallback = Pick(id + "Cooldown");
                    if (fallback == "unsupported") throw new FormatException("스킬 재사용 중 행동을 표현할 수 없습니다.");
                    attack["onCooldown"] = fallback;
                    if (Pick(id + "Route") == "avoid") attack["avoid"] = "EnemyFire";
                }
                return result;
            }
            JArray Guard(string prefix)
            {
                if (!guards.TryGetValue(Pick(prefix + "Guard"), out var guard)) throw new FormatException("조건의 주체·수치·단위를 확인해 주세요.");
                var op = Pick(prefix + "Comparison") switch { "lt" => "<", "le" => "<=", "gt" => ">", "ge" => ">=", "eq" => "==", _ => "!=" };
                return new JArray(guard.sensor, op, guard.value);
            }
            var rules = Rows("normal");
            var next = new JArray();
            var stages = new JArray(new JObject { ["name"] = "기본 행동", ["rules"] = rules, ["next"] = next });
            if (shape != "single")
            {
                var guard = Guard("enter");
                var changed = Rows("changed");
                if (shape == "conditional")
                {
                    foreach (var row in changed.Children<JObject>().Reverse())
                    {
                        ((JArray)row["all"]).AddFirst(guard.DeepClone());
                        rules.AddFirst(row.DeepClone());
                    }
                }
                else
                {
                    next.Add(new JObject { ["all"] = new JArray { guard }, ["to"] = "조건 달성 후" });
                    var restart = new JArray();
                    if (shape == "repeat") restart.Add(new JObject { ["all"] = new JArray { Guard("return") }, ["to"] = "기본 행동" });
                    stages.Add(new JObject { ["name"] = "조건 달성 후", ["next"] = restart, ["rules"] = changed });
                }
            }
            var plan = new JObject { ["version"] = 2, ["global"] = new JArray(), ["stages"] = stages };
            return Strategy.Parse(plan.ToString(Newtonsoft.Json.Formatting.None), build);
        }
    }
}
