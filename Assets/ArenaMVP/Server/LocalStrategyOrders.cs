using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pomapy
{
    internal static class LocalStrategyOrders
    {
        public static string Normalize(string sentence) =>
            Regex.Replace((sentence ?? "").Trim(), @"[ \t]+", " ").TrimEnd('.', '!', '。', '！').TrimEnd();

        public static Strategy TryCompile(string text, FighterBuild build)
        {
            var actions = Strategy.AvailableActions(build);
            if (actions.ContainsKey("EvadeProjectile") && actions.ContainsKey("GoTo") && Regex.IsMatch(text,
                @"\A(?:서리창|창)(?:을)?\s*(?:피한\s*(?:뒤|후)|피하고)\s*[,，]?\s*(?:방금\s*있던|원래(?:\s*있던)?|회피\s*직전)\s*(?:자리|위치)로\s*(?:돌아와|돌아가|복귀해)(?:\s*줘)?\z"))
                return Strategy.Parse(StrategyCompiler.DodgeAndReturnPlan, build);

            var (move, strike) = text switch {
                "기다려" or "제자리에서 기다려" or "공격하지 말고 제자리에서 기다려" => ("Wait", false),
                "도망" or "도망가" or "도망쳐" or "후퇴" or "후퇴해" => ("Retreat", false),
                "붙어서 공격해" => ("Approach", true),
                Strategy.AmbushExample => ("Wait", true),
                _ => (null, false)
            };
            JToken action = null;
            if (move != null && actions.ContainsKey(move) && (!strike || actions.ContainsKey("BasicAttack")))
                action = new JValue(move);

            const string flee = @"(?:도망(?:가|쳐)?|후퇴(?:해)?|물러나)";
            const string cast = @"스킬(?:을)?\s*(?:사용(?:해)?|써|시전(?:해)?)";
            const string separator = @"\s*[.,，。\r\n]+\s*";
            if (Regex.IsMatch(text, @"\A(?:" + flee + separator + cast + "|" + cast + separator + flee +
                @"|(?:도망가|도망치|후퇴하|물러나)면서\s*" + cast + @")(?: 줘)?\z"))
            {
                if (!actions.ContainsKey("UseSkill"))
                    throw new FormatException("현재 빌드에는 직접 사용할 수 있는 스킬이 없습니다.");
                if (!actions.ContainsKey("Retreat"))
                    throw new FormatException("현재 빌드는 후퇴 행동을 사용할 수 없습니다.");
                var target = SkillBuilds.DefaultTarget(build.skill);
                action = StrategyPlanChoices.ComposeAttack("UseSkill", new JValue(target.ToString()),
                    target == SkillTarget.Self ? null : "Retreat", "Retreat");
            }

            string distanceText = text == Strategy.DistanceExample ? "3m 거리를 유지해" : text;
            var distance = Regex.Match(distanceText, @"\A(?:상대(?:와|랑) )?(?<meters>\d+(?:\.\d+)?)\s*(?:m|미터) (?:간격|거리)(?:를)? 유지해\z");
            if (distance.Success && actions.ContainsKey("Approach") && actions.ContainsKey("Retreat") &&
                double.TryParse(distance.Groups["meters"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var meters) &&
                meters >= build.range && meters + 0.1 <= Math.Sqrt(208))
                action = new JObject { ["min"] = meters - 0.1, ["max"] = meters + 0.1 };

            if (action == null) return null;
            var row = new JObject { ["all"] = new JArray(), ["do"] = action };
            if (strike) row["strike"] = true;
            var plan = new JObject { ["version"] = 2, ["global"] = new JArray(), ["stages"] = new JArray(
                new JObject { ["name"] = "기본 행동", ["next"] = new JArray(), ["rules"] = new JArray(row) }) };
            return Strategy.Parse(plan.ToString(Formatting.None), build);
        }

        // Unknown qualifiers and multi-clause sentences use the full review path.
        public static bool MatchesSimpleChoice(string text, string choice) => choice switch {
            "Wait" => Regex.IsMatch(text, @"\A(?:그냥 |계속 )?(?:가만히 있어|멈춰|대기해|기다려)(?: 줘)?\z"),
            "Retreat" => Regex.IsMatch(text, @"\A(?:그냥 |계속 )?(?:물러나|뒤로 빠져|후퇴해|도망가)(?: 줘)?\z"),
            "Approach" => Regex.IsMatch(text, @"\A(?:상대에게 |상대한테 |상대 쪽으로 )?(?:다가가|접근해)(?: 줘)?\z"),
            _ => false
        };
    }
}
