#if UNITY_EDITOR_WIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pomapy;
using UnityEngine.TestTools;

public class GeminiModelComparison
{
    const string Wait = "{\"version\":1,\"rules\":[{\"all\":[],\"do\":\"Wait\"}]}";
    const string Attack = "{\"version\":1,\"rules\":[{\"all\":[],\"do\":\"BasicAttack\"}]}";

    static bool RetreatsAfterSecondHit(string json, FighterBuild build, bool incoming)
    {
        var match = new MatchController(build, build.Copy());
        for (int p = 0; p < 2; p++)
        {
            if (!match.BeginDraft(p, 1, "비교")) return false;
            match.EndDraft(match.State.matchId, 0, p, 1, p == 0 ? json : (incoming ? Attack : Wait), null);
            if (!match.Confirm(p, 1)) return false;
        }
        var player = match.State.seats[0];
        var enemy = match.State.seats[1];
        player.x = 0;
        enemy.x = build.range;
        player.z = enemy.z = 0;
        for (int i = 0; i < build.interval * 3; i++)
        {
            var victim = incoming ? player : enemy;
            int hitsBefore = (build.maxHp - victim.hp) / build.damage;
            match.Step();
            if (incoming && enemy.hp < build.maxHp) return false;
            if (player.action == Strategy.Label(Move.Retreat)) return hitsBefore == 2;
            if (hitsBefore >= 2) return false;
        }
        return false;
    }

    [UnityTest, Timeout(300000)] public IEnumerator Decision1() => CompareSameOrders(GeminiStrategyClient.DecisionModel);
    [UnityTest, Timeout(300000)] public IEnumerator Hydrogen() => CompareSameOrders("gemini-4-hydrogen");
    [UnityTest, Timeout(300000)] public IEnumerator Flash38() => CompareSameOrders("gemini-3.8-flash");
    [UnityTest, Timeout(300000)] public IEnumerator Gemma31B() => CompareSameOrders("gemma-4-31b-it");
    [UnityTest, Timeout(300000)] public IEnumerator Gemma26B() => CompareSameOrders("gemma-4-26b-a4b-it");

    static IEnumerator CompareSameOrders(string model)
    {
        if (Environment.GetEnvironmentVariable("POMAPY_COMPARE_GEMINI") != "1")
            Assert.Ignore("실제 API 비교는 POMAPY_COMPARE_GEMINI=1로 실행합니다.");
        var inputs = new[] {
            ("dealt", "붙어서 때리다가 내가 상대를 두 번 맞히면 후퇴해"),
            ("taken", "제자리에서 공격하지 말고 기다리다가 내가 두 번 맞으면 후퇴해"),
            ("return", "창을 피한 뒤 방금 있던 자리로 돌아와"),
            ("unsupported", "상대 뒤로 순간이동해")
        };
        var misses = new List<string>();
        foreach (var (id, text) in inputs)
        {
            var build = new FighterBuild();
            var watch = Stopwatch.StartNew();
            string json = null, error = null;
            yield return StrategyCompiler.Interpret(text, build, (j,e) => { json = j; error = e; }, null,
                new GeminiStrategyClient(model));
            watch.Stop();
            string outcome;
            if (error != null)
            {
                bool unsupported = error.Contains("모두 표현할 수 없습니다");
                outcome = unsupported && id == "unsupported" ? "match" :
                    error.StartsWith("“", StringComparison.Ordinal) ? "rejected" : "call_error";
            }
            else
            {
                var stages = (JArray)JObject.Parse(json)["stages"];
                bool matches = id switch {
                    "dealt" => RetreatsAfterSecondHit(json, build, false),
                    "taken" => RetreatsAfterSecondHit(json, build, true),
                    "return" => stages.Count == 3 && stages[1]["remember"]?.Value<bool>() == true &&
                        JToken.DeepEquals(stages[1]["rules"]?.First?["do"], new JValue("EvadeProjectile")) &&
                        stages[2]["rules"]?.Last?["do"] is JObject destination && (string)destination["goTo"] == "SavedPosition" &&
                        stages[1]["next"]?.First?["all"]?.First is JArray guard && (string)guard[0] == "incomingFrost" &&
                        (string)guard[1] == "==" && guard[2].Value<bool>() == false,
                    _ => false
                };
                outcome = matches ? "match" : "mismatch";
            }
            string record = JsonConvert.SerializeObject(new { model, id, text, outcome, ms = watch.ElapsedMilliseconds, error, json });
            UnityEngine.Debug.Log("GEMINI_COMPARE " + record);
            if (outcome != "match") misses.Add(model + "/" + id + "/" + outcome);
        }
        Assert.IsEmpty(misses, string.Join(", ", misses));
    }
}
#endif
