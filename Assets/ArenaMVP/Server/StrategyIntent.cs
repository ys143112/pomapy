using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pomapy
{
    internal static class StrategyIntent
    {
        // Convert model choices to the existing battle format before applying its strict validator.
        static readonly string[] primaryChoices = { "move", "attack", "cast", "distance", "orbit", "destination", "utility" };

        static JObject Type(string type) => new JObject { ["type"] = type };
        static JObject EnumOf(params string[] choices) => new JObject { ["type"] = "string", ["enum"] = new JArray(choices) };
        static JObject ArrayOf(JObject items, int minimum = 0) => new JObject {
            ["type"] = "array", ["items"] = items, ["minItems"] = minimum
        };
        static JObject ObjectOf(JObject properties, params string[] required) => new JObject {
            ["type"] = "object", ["properties"] = properties, ["required"] = new JArray(required), ["additionalProperties"] = false
        };

        public static string Schema(FighterBuild build, bool review)
        {
            var moves = Strategy.AvailableFallbacks(build).Select(move => move.ToString()).ToArray();
            var condition = ObjectOf(new JObject { ["sensor"] = Type("string"), ["state"] = EnumOf("True", "False"),
                ["compare"] = EnumOf("<", "<=", "==", "!=", ">=", ">"), ["value"] = Type("number") }, "sensor");
            var transition = ObjectOf(new JObject { ["when"] = ArrayOf(condition, 1), ["to"] = Type("string") }, "when", "to");
            var utility = ObjectOf(new JObject {
                ["style"] = EnumOf("Balanced", "Aggressive", "Cautious"),
                ["candidates"] = ArrayOf(EnumOf(Strategy.AvailableUtilityMoves(build)), 2),
                ["preferredDistance"] = Type("number")
            });
            var choice = ObjectOf(new JObject {
                ["move"] = EnumOf(moves), ["attack"] = EnumOf("BasicAttack", "AimedStrike"), ["cast"] = Type("object"),
                ["distance"] = Type("object"), ["orbit"] = Type("object"), ["destination"] = Type("object"),
                ["utility"] = utility, ["meleeWhenReady"] = Type("boolean"), ["avoidFire"] = Type("boolean"),
                ["skillWhenReady"] = ObjectOf(new JObject { ["target"] = new JObject { ["type"] = new JArray("string", "object") } }),
                ["holdFire"] = Type("boolean"), ["holdSkill"] = Type("boolean"),
                ["outsideRange"] = EnumOf(moves), ["recharging"] = EnumOf(moves)
            });
            var branch = ObjectOf(new JObject { ["when"] = ArrayOf(condition, 1), ["choose"] = choice }, "when", "choose");
            var stage = ObjectOf(new JObject {
                ["name"] = Type("string"), ["transitions"] = ArrayOf(transition), ["cases"] = ArrayOf(branch),
                ["otherwise"] = choice, ["remember"] = new JObject { ["type"] = new JArray("boolean", "string") }
            }, "name", "otherwise");
            bool active = SkillBuilds.Active(build.skill);
            var plan = new JObject { ["stages"] = ArrayOf(stage, 1), ["interrupts"] = ArrayOf(transition) };
            if (active) plan["skillMode"] = EnumOf("Auto", "Explicit", "Disabled");
            var alternatives = new JArray(
                active ? ObjectOf(plan, "stages", "skillMode") : ObjectOf(plan, "stages"),
                ObjectOf(new JObject { ["unsupported"] = Type("string") }, "unsupported"));
            if (review) alternatives.Add(ObjectOf(new JObject { ["verified"] = Type("boolean") }, "verified"));
            return new JObject { ["anyOf"] = alternatives }.ToString(Formatting.None);
        }

        static FormatException Invalid(JToken at, string message) =>
            new FormatException($"{(string.IsNullOrEmpty(at?.Path) ? "$" : at.Path)} · {message}");

        static JObject Object(JToken token, params string[] fields)
        {
            if (token is not JObject obj || obj.Properties().Any(field => !fields.Contains(field.Name)))
                throw Invalid(token, "허용되지 않는 의도 속성이 있습니다.");
            return obj;
        }

        static JArray List(JToken token, int min, int max)
        {
            if (token == null && min == 0) return new JArray();
            if (token is not JArray array || array.Count < min || array.Count > max)
                throw Invalid(token, $"항목 수는 {min}~{max}개여야 합니다.");
            return array;
        }

        static string Text(JToken token)
        {
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token))
                throw Invalid(token, "선택 ID나 이름이 필요합니다.");
            return (string)token;
        }

        static bool Flag(JObject obj, string name)
        {
            var token = obj[name];
            if (token == null) return false;
            if (token.Type != JTokenType.Boolean) throw Invalid(token, "참·거짓 값이 필요합니다.");
            return (bool)token;
        }

        static void Copy(JObject from, JObject to, string key, string target = null)
        {
            if (from[key] != null) to[target ?? key] = from[key].DeepClone();
        }

        static JArray Conditions(JToken token)
        {
            var output = new JArray();
            foreach (var item in List(token, 1, 6))
            {
                var condition = Object(item, "sensor", "state", "compare", "value");
                string sensor = Text(condition["sensor"]);
                if (Strategy.IsBooleanSensor(sensor))
                {
                    string state = Text(condition["state"]);
                    if (state is not ("True" or "False") || condition["compare"] != null || condition["value"] != null)
                        throw Invalid(item, "참·거짓 관측에는 state만 지정하세요.");
                    output.Add(new JArray(sensor, "==", state == "True"));
                }
                else
                {
                    var value = condition["value"];
                    if (condition["state"] != null || value?.Type is not (JTokenType.Float or JTokenType.Integer))
                        throw Invalid(item, "숫자 관측에는 비교 방식과 숫자 값이 필요합니다.");
                    output.Add(new JArray(sensor, Text(condition["compare"]), value.DeepClone()));
                }
            }
            return output;
        }

        static JArray Transitions(JToken token)
        {
            var output = new JArray();
            foreach (var item in List(token, 0, 8))
            {
                var edge = Object(item, "when", "to");
                output.Add(new JObject { ["all"] = Conditions(edge["when"]), ["to"] = Text(edge["to"]) });
            }
            return output;
        }

        static JObject Rule(JToken token, JArray conditions, string skillMode, string[] utilityMoves)
        {
            var choice = Object(token, "move", "attack", "cast", "distance", "orbit", "destination", "utility",
                "meleeWhenReady", "skillWhenReady", "holdFire", "holdSkill", "avoidFire", "outsideRange", "recharging");
            var primary = primaryChoices.Where(key => choice[key] != null).ToArray();
            if (primary.Length != 1) throw Invalid(token, "행동 종류를 하나만 선택하세요.");
            var parameters = new JObject();
            JToken action = parameters;
            bool avoidFire = Flag(choice, "avoidFire");
            bool melee = Flag(choice, "meleeWhenReady");
            bool holdFire = Flag(choice, "holdFire");
            bool holdSkill = Flag(choice, "holdSkill");
            var opportunisticSkill = choice["skillWhenReady"];
            bool attack = primary[0] is "attack" or "cast";
            if ((holdFire && (melee || attack)) || (holdSkill && primary[0] == "cast") ||
                ((holdFire || holdSkill) && opportunisticSkill != null))
                throw Invalid(token, "공격·스킬 금지와 충돌하는 선택이 있습니다.");
            if (opportunisticSkill != null && (attack || melee || skillMode != "Explicit"))
                throw Invalid(opportunisticSkill, "기회 시전은 Explicit 정책의 이동·대기와 함께 지정하세요.");
            if (!attack && (choice["outsideRange"] != null || choice["recharging"] != null))
                throw Invalid(token, "공격 불가 시 대안은 공격이나 직접 시전에만 지정하세요.");
            switch (primary[0])
            {
                case "move":
                    string move = Text(choice["move"]);
                    if (!Enum.TryParse<Move>(move, out var id) || id.ToString() != move ||
                        id is Move.GoTo or Move.UseSkill or Move.BasicAttack or Move.AimedStrike)
                        throw Invalid(choice["move"], "이동 후보를 선택하세요.");
                    if (avoidFire) parameters["move"] = move;
                    else action = move;
                    break;
                case "attack":
                    string attackId = Text(choice["attack"]);
                    if (attackId is not ("BasicAttack" or "AimedStrike")) throw Invalid(choice["attack"], "공격 후보를 선택하세요.");
                    parameters["action"] = attackId;
                    break;
                case "cast":
                    if (skillMode != "Explicit") throw Invalid(token, "직접 시전 조건이 있으면 skillMode를 Explicit로 지정하세요. 자동 시전은 cast를 추가하지 않습니다.");
                    parameters["action"] = "UseSkill";
                    Copy(Object(choice["cast"], "target"), parameters, "target");
                    break;
                case "distance":
                    var distance = Object(choice["distance"], "min", "max", "orbit", "degrees");
                    parameters = (JObject)distance.DeepClone();
                    action = parameters;
                    break;
                case "orbit":
                    var orbit = Object(choice["orbit"], "side", "degrees");
                    if (orbit["degrees"] == null) throw Invalid(orbit, "선회를 마칠 각도를 지정하세요.");
                    parameters["orbit"] = Text(orbit["side"]);
                    Copy(orbit, parameters, "degrees");
                    break;
                case "destination":
                    parameters = (JObject)Object(choice["destination"], "id", "slot", "stopDistance", "x", "z", "direction", "meters").DeepClone();
                    parameters["goTo"] = Text(parameters["id"]);
                    parameters.Remove("id");
                    action = parameters;
                    break;
                default:
                    var utility = Object(choice["utility"], "style", "candidates", "preferredDistance");
                    var utilityParameters = new JObject {
                        ["style"] = utility["style"] == null ? "Balanced" : Text(utility["style"]),
                        ["candidates"] = utility["candidates"]?.DeepClone() ?? new JArray(utilityMoves)
                    };
                    Copy(utility, utilityParameters, "preferredDistance");
                    parameters["utility"] = utilityParameters;
                    break;
            }
            Copy(choice, parameters, "outsideRange", "onOutOfRange");
            Copy(choice, parameters, "recharging", "onCooldown");
            if (avoidFire) parameters["avoid"] = "EnemyFire";
            var rule = new JObject { ["all"] = conditions, ["do"] = action };
            if (melee) rule["strike"] = true;
            if (holdFire) rule["holdFire"] = true;
            if (holdSkill) rule["holdSkill"] = true;
            if ((holdFire || opportunisticSkill != null) && parameters["utility"] is JObject utilityWithRestriction &&
                utilityWithRestriction["candidates"] is JArray candidates)
            {
                foreach (var candidate in candidates.Where(candidate => candidate.Type == JTokenType.String &&
                    (string)candidate == "BasicAttack").ToArray())
                    candidate.Remove();
            }
            if (opportunisticSkill != null)
            {
                var skill = Object(opportunisticSkill, "target");
                rule["skillWhenReady"] = skill.DeepClone();
            }
            return rule;
        }

        public static Strategy Compile(JObject draft, FighterBuild build)
        {
            var root = Object(draft, "skillMode", "interrupts", "stages");
            bool active = SkillBuilds.Active(build.skill);
            string mode = active ? Text(root["skillMode"]) : null;
            if (active ? mode is not ("Auto" or "Explicit" or "Disabled") : root["skillMode"] != null)
                throw Invalid(root["skillMode"], "빌드에 맞는 스킬 사용 방식을 지정하세요.");
            var stages = new JArray();
            var utilityMoves = Strategy.AvailableUtilityMoves(build);
            foreach (var item in List(root["stages"], 1, 8))
            {
                var stage = Object(item, "name", "transitions", "cases", "otherwise", "remember");
                var rules = new JArray();
                foreach (var row in List(stage["cases"], 0, 11))
                {
                    var branch = Object(row, "when", "choose");
                    rules.Add(Rule(branch["choose"], Conditions(branch["when"]), mode, utilityMoves));
                }
                rules.Add(Rule(stage["otherwise"], new JArray(), mode, utilityMoves));
                var output = new JObject { ["name"] = Text(stage["name"]), ["next"] = Transitions(stage["transitions"]), ["rules"] = rules };
                Copy(stage, output, "remember");
                stages.Add(output);
            }
            var plan = new JObject { ["version"] = 2, ["global"] = Transitions(root["interrupts"]), ["stages"] = stages };
            if (active) plan["skillPolicy"] = mode;
            return Strategy.Parse(plan.ToString(Formatting.None), build);
        }
    }
}
