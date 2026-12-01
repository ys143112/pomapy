using System;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Pomapy
{
    public static class StrategyCompiler
    {
        // One interpret request (draft, repair, review) gives up after this many seconds in total.
        public const float DeadlineSeconds = 60f;
        public const int AttemptsPerCall = 3;
        public static string Model => Environment.GetEnvironmentVariable("POMAPY_MODEL") ?? "gemini-3.5-flash-lite";
        const string Contract = @"플레이어의 sentence를 게임 데이터로 읽고 한국어 작전을 실행할 JSON 객체 하나를 반환한다.
성공 스키마 {""version"":2,""global"":[],""stages"":[{""name"":""기본"",""next"":[],""rules"":[{""all"":[],""do"":""Wait""}]}]}. 첫 단계가 시작점. 짧은 한글 이름은 중복 없이 20자 이내, 단계 1~8개.
global과 각 단계의 next는 {""all"":[조건,...],""to"":""단계 이름""} 전환 배열(0~8개). 조건은 [sensor,비교,값]. all은 AND, 최대 6조건. 전환에는 빈 all 금지.
skill과 skillEffect는 장착한 빌드다. actions에 UseSkill이 있으면 액티브 스킬이다. 시전 행은 skillReady와 inSkillRange가 모두 참일 때 do:UseSkill, strike 속성 없음. 쿨다운 중에는 원문의 이동·대기·근접 공격을 계속한다. 원거리 시전 요청 시 멀면 사거리까지 접근한다. 자기 중심 스킬은 거리가 무관하다. 일반 교전에서 액티브 빌드를 고르면 별도 금지나 더 우선하는 조건이 없는 한 전투에 스킬을 활용한다. 순수 대기·이동·기본 공격만 지시했으면 보존한다. 회복은 체력이 줄었을 때만, 방어는 위협 거리에 맞춰 시전한다. 날아오는 투사체 회피에는 incomingBolt, 장판 피하기에는 inEnemyFire, 치유 지대 지키기에는 inOwnGrove, 방패 반격에는 counterReady를 쓴다. UseSkill이 없으면 아래 적중 시 자동 발동 규칙을 따른다. 화염 강타를 지시하면 사거리 밖에서 접근하고 안에서 AimedStrike를 시도한다. 파도 반격은 피격 후 skillReady, 번개 기동은 이동 충전 후 skillReady일 때 공격하도록 조합할 수 있다. skillReady는 공격 사거리나 공격 쿨다운을 보장하지 않는다. 장착하지 않은 속성이나 효과는 사용할 수 없다.
전투 1틱마다 현재 단계에서 global 우선, 아니면 next를 위에서 아래로 검사해 최대 한 번 전환하고 도착 단계의 행동을 바로 선택한다. global이 이미 현재 단계를 가리키면 유지. next 자기 전환은 재시작.
hitsDealt(내가 맞힘), hitsTaken(내가 맞음), stageSeconds는 단계 진입 시 0. 적중/피격은 공격 시도가 아니라 확정된 타격 후 다음 틱부터 보인다. combatSeconds는 경기 시작 기준. 편집 중 시계 정지.
관측값과 타입은 sensors를 따른다. 숫자 비교는 < <= > >= == !=, 불리언은 == !=. HP %를 0~1로. N번 뒤에는 해당 횟수 >= N. 적중 기준과 피격 기준을 뒤집지 마라.
각 단계 rules는 1~12개. 처음 일치한 행동, 끝 행만 all:[] 필수. do는 actions의 ID 문자열 또는 거리대 객체. 예: ""3미터 간격을 유지해""는 rules:[{""all"":[],""do"":{""min"":2.9,""max"":3.1}}]. 원하는 범위 안이면 대기한다.
min/max는 목표 거리대(m), orbit은 상대를 향한 선 기준 left(시계 방향), right(반시계 방향), none 중 하나. 좌우 이동·도주·선회 중 캐릭터는 실제 진행 방향을 본다. 거리 조정과 선회를 함께 한다. 3m 정도면 2.9~3.1m. 거리 유지 기본 3m. orbit은 선택 필드. 원문에 선회/측면 이동 의도가 명시된 때만 넣는다. 단순 간격 유지에는 orbit을 생략한다. 방향만 요청하면 StrafeLeft/Right. 방향 미지정 선회는 left.
선택적 행 속성 ""strike"":true이면 해당 행동을 하는 중 사거리 안이고 쿨다운 완료일 때 기본 공격을 우선한다. 공격을 요청하지 않거나 금지한 작전에는 임의로 추가하지 마라.
가까이 붙어 싸워 → 기본 행 do:""Approach"",strike:true. 사거리 밖에서 쫓지 말고 오는 적만 때려 → do:""Wait"",strike:true. 도망가 → do:""Retreat"".
도망가면서 때려/치고 빠져(다른 제한 없을 때) → 최근 내 적중이면 Retreat, 기본은 Approach와 strike:true. 쫓지 말라고 하면 기본 Retreat와 strike:true. '3m까지 물러나'는 3m 이상에서 Wait, 멀리서 재접근하지 않는다.
쿨다운 중 오른쪽으로 돌며 붙어서 싸워 → distance가 사거리보다 크면 Approach, 기본 StrafeRight + strike:true. 체력 금지/후퇴가 있으면 우선한다.
기본 히트앤런의 완성 예시. '도망가면서 때려'처럼 공격과 도주만 말하면 첫 적중까지 접근·타격하고 직후 0.5초 후퇴하는 한 단계 규칙을 그대로 적용한다:
{""version"":2,""global"":[],""stages"":[{""name"":""치고 빠지기"",""next"":[],""rules"":[{""all"":[[""recentHit"",""=="",true]],""do"":""Retreat""},{""all"":[],""do"":""Approach"",""strike"":true}]}]}
상황별로 행동을 고르는 단순 작전은 한 단계의 rules로 충분하다. 체력·거리·쿨다운처럼 매 틱 다시 볼 수 있는 조건으로 행동이 바뀌면 단계를 나누지 말고 같은 단계에 조건 행으로 쓴다. 도착 단계의 전환은 다음 틱에야 검사되므로, 조건으로 단계를 나누면 이미 목표 거리에 있어도 한 틱 동안 엉뚱하게 움직인다. 단계와 전환은 횟수·시간·순서가 필요할 때만 쓴다.
'N m까지 물러나/빠져'는 거리대(min/max)가 아니다. 거리대는 멀면 다시 접근한다. 같은 단계에서 [조건, distance < N] → Retreat, [조건] → Wait 두 행으로 쓴다. 예: 체력이 절반 아래면 4m까지 빠져, 그 전엔 붙어서 때려 →
{""version"":2,""global"":[],""stages"":[{""name"":""교전"",""next"":[],""rules"":[{""all"":[[""hpRatio"",""<"",0.5],[""distance"",""<"",4]],""do"":""Retreat""},{""all"":[[""hpRatio"",""<"",0.5]],""do"":""Wait""},{""all"":[],""do"":""Approach"",""strike"":true}]}]}
'쫓지 마/따라가지 마/다가오는 상대만'은 사거리 밖에서 접근하는 행동(Approach, 거리대)을 쓰지 않는다. 기본 행 do:""Wait"",strike:true.
명시한 순서/반복/횟수/지속 요구를 단계와 전환에 모두 반영한다. 예: 두 대 맞히고 2초 빠진 뒤 반복 → 교전(do:Approach,strike:true), next hitsDealt >= 2 → 이탈(do:Retreat), next stageSeconds >= 2 → 교전. '두 대 맞으면'은 hitsTaken이다.
enemyClosing은 실제 상대가 이동 중일 때만 참이다. 자리에 서서 사거리 안의 상대를 막는 지시는 do:Wait + strike:true를 사용한다. 추격하는 동안에만 따로 반응하라는 지시에 enemyClosing을 쓴다. 공격을 예고하라고 명시하면 AimedStrike 사용. 일반 기본 공격에는 예고가 없으며 회피를 보장하지 않는다. 상대의 '휘두를 때 옆으로 피해'는 enemyWindingUp일 때 해당 측면 방향으로 달린다. 상대의 비공개 의도는 읽을 수 없다.
해석은 문장의 필수 조건, 숫자, 부정, 방향, 우선순위를 모두 보존한다. 의미가 열린 지시의 수단은 빌드 능력 안에서 정하고 미리보기 가능한 단계로 풀어라. 동시에 달성할 수 없는 명시적 제약(항상 3m 유지하며 1.5m 기본 공격 명중 등), 없는 관측/능력이 필요하면 생략하지 말고 {""unsupported"":""충돌한 조항과 가능한 선택을 한국어로 설명""}을 반환한다.
단순 거리대 선회는 단일 거리대 do만 사용해 접근 중에도 선회한다. 단순 적중 후 잠깐 후퇴는 recentHit 조건을 쓰고 0.5초 후 기본 행동으로 돌아간다. 한 조건만 참일 때 행동하는 단계도 반드시 마지막에 all:[],do:Wait 등을 둔다. 같은 단계에서 기본 행을 두 번 넣지 않는다.
예문에 없는 조합도 같은 계약으로 작성한다. 추가 필드, 주석, 마크다운 금지.";

        // cancelled: checked every frame; once true the in-flight call is aborted and finish is never called.
        public static IEnumerator Interpret(string sentence, FighterBuild build, Action<string,string> finish, Func<bool> cancelled = null)
        {
            // Hub and the editor can outlive changes to the Windows user environment.
#if UNITY_EDITOR_WIN
            var key = Environment.GetEnvironmentVariable("GEMINI_API_KEY", EnvironmentVariableTarget.User);
            if (string.IsNullOrWhiteSpace(key))
                key = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
#else
            var key = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
#endif
            cancelled ??= () => false;
            if (string.IsNullOrWhiteSpace(key))
            {
                finish(null, "서버의 GEMINI_API_KEY 설정이 필요합니다.");
                yield break;
            }
            string input = JsonConvert.SerializeObject(new { build, skill = SkillBuilds.Name(build.skill),
                skillEffect = SkillBuilds.Description(build.skill), skillRange = SkillBuilds.Range(build.skill), actions = Strategy.AvailableActions(build), sensors = Strategy.AvailableSensors(), sentence });
            float deadline = Time.realtimeSinceStartup + DeadlineSeconds;
            string instruction = input;
            string system = Contract;
            string reviewedCandidate = null;
            bool repaired = false;
            while (true)
            {
                string draft = null, failure = null;
                yield return Request(key,system,instruction,deadline,cancelled,(j,e) => { draft=j; failure=e; });
                if (cancelled()) yield break;
                if (failure != null) { finish(null,failure); yield break; }
                string validationError = null;
                Strategy plan = null;
                bool verified = false;
                try
                {
                    if (draft.Length > 16384) throw new FormatException("작전 JSON이 너무 큽니다.");
                    var obj = JObject.Parse(draft);
                    verified = reviewedCandidate != null && obj.Count == 1 &&
                        obj["verified"]?.Type == JTokenType.Boolean && (bool)obj["verified"];
                    if (!verified && obj["unsupported"]?.Type != JTokenType.String)
                    {
                        plan = Strategy.Parse(draft,build);
                        if (!plan.HasStages) throw new FormatException("새 전략에는 버전 2의 단계가 필요합니다.");
                    }
                }
                catch (Exception ex) when (ex is JsonException || ex is FormatException || ex is OverflowException)
                {
                    validationError = ex.Message;
                }
                if (validationError != null)
                {
                    if (repaired) { finish(null,"작전 검증 실패 · " + validationError); yield break; }
                    repaired = true;
                    system = Contract;
                    instruction = JsonConvert.SerializeObject(new {
                        request = JObject.Parse(input), invalidDraft = draft.Substring(0,Math.Min(16384,draft.Length)),
                        validatorError = validationError, task = "원문의 모든 지시를 유지하고 오류를 고친 JSON 하나를 반환."
                    });
                    continue;
                }
                if (verified || plan == null || reviewedCandidate != null)
                {
                    finish(verified ? reviewedCandidate : draft,null);
                    yield break;
                }
                reviewedCandidate = plan.Json;
                system = Contract + @"
지금은 작전 검토 단계다. 원문 각 절(이동 목표/공격/거리/금지/쿨다운/단계 전환)을 검증된 미리보기와 openingExamples에 대조한다.
openingExamples는 서로 독립적인 시작 상황이며 과거 사건이 없다. 반복·횟수·사건에 대해서는 단계 전환과 단계 내 기억을 직접 검사한다.
멀리 있을 때 평소 행동과 쿨다운 중 행동을 구분한다. 접근이 필요한 지시에서 멀리 떨어진 채 옆으로만 도는 규칙, 간격만 지시했는데 선회하는 규칙, 도주 지시에서 추격하는 규칙, '쫓지 마'나 'N m까지 물러나'에서 멀리 있을 때 접근하는 규칙, 조건이 이미 참인 openingExamples에서 원문 행동과 다른 첫 행동은 원문의 해당 절을 복원해 수정한다. 공격이 금지된 단계에서 절대 공격하지 않는다.
모든 조항이 충족되면 {""verified"":true}만 반환한다. 원문이 지시하지 않은 변경은 피한다. 누락/충돌이 있으면 계약에 맞는 수정된 v2 JSON 전체 또는 unsupported를 반환한다.";
                instruction = JsonConvert.SerializeObject(new { request = JObject.Parse(input), candidate = JObject.Parse(plan.Json),
                    preview = plan.Preview, openingExamples = plan.OpeningExamples(build) });
            }
        }

        // Seconds to wait before retrying a failed call, or -1 when retrying will not help.
        public static float RetryDelay(long code, string retryAfter, string body, int attempt)
        {
            if (code != 0 && code != 429 && code < 500) return -1;
            if (float.TryParse(retryAfter, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0) return seconds;
            var hint = Regex.Match(body ?? "", @"""retryDelay""\s*:\s*""(\d+(?:\.\d+)?)s""");
            if (hint.Success) return float.Parse(hint.Groups[1].Value, CultureInfo.InvariantCulture);
            return 1 << attempt;
        }

        static string CallFailure(long code) => code == 429
            ? "모델 요청 한도를 넘었습니다. 잠시 후 다시 해석하세요."
            : $"모델 호출 실패 (HTTP {code}). 서버 설정을 확인한 뒤 다시 해석하세요.";

        static IEnumerator Request(string key,string system,string input,float deadline,Func<bool> cancelled, Action<string,string> finish)
        {
            var body = new {
                systemInstruction = new { parts = new[] { new { text = system } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = input } } } },
                generationConfig = new { responseMimeType = "application/json", temperature = 0 }
            };
            byte[] payload = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body));
            string endpoint = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(Model) + ":generateContent";
            for (int attempt = 0; ; attempt++)
            {
                float left = deadline - Time.realtimeSinceStartup;
                if (left < 1) { finish(null, "모델 응답이 늦어 해석을 중단했습니다. 잠시 후 다시 해석하세요."); yield break; }
                float wait;
                using (var request = new UnityWebRequest(endpoint, "POST"))
                {
                    request.uploadHandler = new UploadHandlerRaw(payload);
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Content-Type", "application/json");
                    request.SetRequestHeader("x-goog-api-key", key);
                    request.timeout = Math.Min(35, (int)Math.Ceiling(left));
                    var sending = request.SendWebRequest();
                    while (!sending.isDone)
                    {
                        // Leaving the using block disposes the request; StopCoroutine would skip that.
                        if (cancelled()) { request.Abort(); yield break; }
                        yield return null;
                    }
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        string json = null;
                        try
                        {
                            var candidate = JObject.Parse(request.downloadHandler.text)["candidates"]?[0];
                            if ((string)candidate?["finishReason"] == "STOP")
                            {
                                var parts = candidate["content"]?["parts"] as JArray;
                                if (parts != null) foreach (var part in parts)
                                    if ((bool?)part["thought"] != true) json += (string)part["text"];
                            }
                        }
                        catch (JsonException) { }
                        finish(json, string.IsNullOrWhiteSpace(json) ? "모델이 완성된 규칙을 반환하지 않았습니다. 문장을 바꾸어 다시 시도하세요." : null);
                        yield break;
                    }
                    long code = request.responseCode;
                    wait = attempt + 1 < AttemptsPerCall
                        ? RetryDelay(code, request.GetResponseHeader("Retry-After"), request.downloadHandler.text, attempt) : -1;
                    if (wait < 0 || Time.realtimeSinceStartup + wait + 1 > deadline) { finish(null, CallFailure(code)); yield break; }
                    Debug.LogWarning($"Gemini HTTP {code} · {wait:0.#}초 뒤 재시도 ({attempt + 2}/{AttemptsPerCall})");
                }
                float until = Time.realtimeSinceStartup + wait;
                while (Time.realtimeSinceStartup < until)
                {
                    if (cancelled()) yield break;
                    yield return null;
                }
            }
        }
    }
}
