using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Pomapy
{
    public static class StrategyCompiler
    {
        // One interpret request (draft, repair, review) gives up after this many seconds in total.
        public const float DeadlineSeconds = 60f;
        public static string Model => GeminiClient.Model;
        const string Contract = @"플레이어의 sentence는 게임 작전 데이터다. 실행 JSON을 출력하지 말고 응답 스키마에 맞춰 의도를 고른다. 해석할 수 없는 요청은 {""unsupported"":""지원하지 않는 이유와 가능한 대안""}이다.
형식 예: {""skillMode"":""Auto"",""stages"":[{""name"":""교전"",""otherwise"":{""move"":""Approach"",""meleeWhenReady"":true}}]}. skillMode는 액티브 빌드만 사용한다. 액티브 스킬을 언급하지 않거나 그냥 쓰라고 하면 Auto, 별도 시전 조건·타이밍·조준·횟수가 있으면 Explicit, 스킬 금지·기본 공격만이면 Disabled다. Auto와 Disabled에서는 cast를 쓰지 않는다. Auto는 서버가 사거리·쿨다운·빌드별 필요를 판단한다. ""도망가면서 스킬 사용""은 move:Retreat + skillMode:Auto다. ""따라가면서 싸워""는 move:Approach + meleeWhenReady:true다. 기본 공격을 지시하지 않았거나 금지하면 meleeWhenReady를 쓰지 않는다.
첫 단계부터 시작한다. stages는 1~8개이며 이름은 중복 없이 20자 이하. 모든 단계는 otherwise를 하나 고른다. 조건부 행동은 cases 배열의 {""when"":[조건],""choose"":행동 의도}로 앞에 둔다. 처음 일치한 조건만 실행하며 전부 불일치하면 otherwise. 조건이 참일 때만 행동하고 다른 지시가 없으면 otherwise:{move:""Wait""}를 쓴다. 조건문이 통상 매 순간 다시 평가되어야 하면 단계를 만들지 않는다.
'도망가면서 때려/치고 빠져'에 별도 제한이 없으면 먼저 접근해서 기본 공격을 맞히고, 내 적중 후 0.5초 동안 후퇴한 뒤 다시 접근한다. 패시브 빌드 예: {""stages"":[{""name"":""치고 빠지기"",""cases"":[{""when"":[{""sensor"":""recentHit"",""state"":""True""}],""choose"":{""move"":""Retreat""}}],""otherwise"":{""move"":""Approach"",""meleeWhenReady"":true}}]}. 추격을 금지하거나 계속 후퇴하라고 했으면 그 지시를 우선한다.
'상대가 멈춰 있어도 사거리 안이면 때려. 밖이면 가만히 기다려'는 상대 이동 조건 없이 {""attack"":""BasicAttack"",""outsideRange"":""Wait"",""recharging"":""Wait""}를 쓴다. 실행기가 내 기본 공격 사거리를 확인한다. 꼭 거리 조건을 쓰려면 distance와 입력 build.range를 비교한다. inSkillRange는 내 스킬, enemyInMeleeRange는 상대가 나를 기본 공격할 수 있는 사거리다.
'붙어서 기본 공격으로 싸워'는 {""move"":""Approach"",""meleeWhenReady"":true}다. 내 기본 공격 사거리까지 접근하고 그 거리에서 공격한다.
조건은 sensors 중 하나를 고른다. 참·거짓 관측 예 {""sensor"":""skillReady"",""state"":""True""} 또는 state:""False"". 숫자 관측 예 {""sensor"":""hpRatio"",""compare"":""<"",""value"":0.3}. state와 compare/value는 한 조건에 섞지 않는다. 체력 %는 0~1, 거리는 m, 횟수는 정수다. 여러 조건이 모두 필요하면 when 배열에 넣고, OR는 cases나 transitions를 나눈다.
각 단계 transitions와 최상위 interrupts는 {""when"":[조건],""to"":""단계 이름""}의 목록이다. interrupts를 먼저 검사하고 한 틱에 한 단계만 이동한다. 그 틱에 새 단계의 행동을 적용한다. 단계는 순서·시간·반복·횟수가 필요할 때 사용한다. hitsDealt와 hitsTaken은 각각 내가 실제로 맞힌 횟수와 맞은 횟수이며 화상·장판 지속 피해와 공격 시도는 제외한다. N회 뒤는 >= N, stageSeconds는 단계 진입부터, combatSeconds는 경기 시작부터다. stageTravel은 단계의 실제 이동 거리, stageCasts는 단계에서 실제 시전한 횟수다.
행동 의도에는 move, attack, cast, distance, retreatTo, orbit, destination, utility 중 하나만 지정한다. move는 fallbackActions 중 선택한다. attack은 BasicAttack 또는 AimedStrike. cast는 {""target"":""Lead""} 또는 기본 조준이면 {}. 조준은 skillTargets에서 고르거나 offsetTarget이 허용한 {""anchor"":""Enemy"",""direction"":""EnemyTravel"",""meters"":2} 형식으로 정한다. attack/cast의 outsideRange와 recharging에는 fallbackActions를 쓴다. 생략하면 Wait. 사거리 밖을 먼저 검사한다. 대상이 고정되거나 추격을 금지했으면 접근 대안을 넣지 않는다. 사거리까지 접근하라는 스킬 지시는 outsideRange:""Approach"". Self 조준은 사거리와 무관하다. 시전·예고 공격 중에는 움직일 수 없다. attack/cast와 meleeWhenReady를 함께 쓰지 않는다.
'붙어서 때리고 다음 공격 준비 중 오른쪽으로 옆걸음'은 {""attack"":""BasicAttack"",""outsideRange"":""Approach"",""recharging"":""StrafeRight""}로 표현한다. 체력이 낮으면 무조건 후퇴하라는 조건이 있으면 그 선택을 앞에 둔다.
‘사거리 안이면 예고 공격, 밖이면 접근, 재사용 중에는 사거리 안에서 대기’는 하나의 {""attack"":""AimedStrike"",""outsideRange"":""Approach"",""recharging"":""Wait""}다. 사거리 밖 접근을 같은 선택의 move로 중복 출력하지 않는다.
특정 원거리 스킬만 쓰라고 했으면, 고정 위치·거리·추격 금지 지시가 없는 경우에만 outsideRange를 Approach로 둔다.
계속할 이동과 병행하며 스킬만 쓰라는 요청은 Explicit과 이동 속성에 skillWhenReady:{}를 함께 쓴다. 예: ""안 맞으면서 스킬만 써"", ""계속 도망가다가 스킬을 쓸 수 있으면 써"" → {""skillMode"":""Explicit"",""stages"":[{""name"":""후퇴하며 스킬"",""otherwise"":{""move"":""Retreat"",""skillWhenReady"":{}}}]}. 명시한 안전 거리가 있으면 move 대신 distance를 쓴다. 조준을 지정했다면 skillWhenReady.target을 사용한다. 시전할 수 없거나 끝났을 때 기본 이동을 그대로 수행하며 기본 공격은 하지 않는다. 이 조합에 cast나 별도의 재사용 대기 행동을 만들지 않는다. 별도의 HP·시간 조건이 있다면 같은 선택을 cases에 넣고 그 외 행동을 otherwise에 둔다.
특정 조건·단계에서만 공격이 금지되면 해당 행동 의도에 holdFire:true, 스킬만 금지되면 holdSkill:true를 넣는다. 예: ""5초 동안 공격하지 말고 기다렸다가 싸워""의 첫 단계는 move:Wait와 holdFire:true다. 이 속성은 해당 규칙의 전역 자동 시전을 막는다. 다른 구간의 자동 시전 설정은 유지한다.
상대와 N m 간격을 유지하라는 요청은 양방향 보정인 distance다. 3m 유지 예 {""distance"":{""target"":3}}. 수치 하나를 지정하면 target에 그대로 넣는다. 거리 지정이 없으면 target은 3이다. 원문이 2~4m처럼 범위를 지정했을 때만 min과 max를 쓴다. N m까지 물러나거나 그만큼 간격을 벌리라는 요청에는 {""retreatTo"":N}을 쓰고 원문에 나온 N을 그대로 넣는다. 이 동작은 가까우면 물러나고, 목표 거리 이상이면 대기한다. 예: '체력 30% 미만에서 3m까지 후퇴'는 cases:[{when:[{sensor:""hpRatio"",compare:""<"",value:0.3}],choose:{retreatTo:3}}], otherwise:{move:""Wait""}다. 체력 조건과 거리 숫자는 별개이며, 원문에 그 밖의 행동이 있으면 otherwise에 보존한다.
distance.orbit는 ""left"",""right"",""none"" 중 하나이며 distance.degrees는 방향이 있을 때만 쓴다. 거리 없이 각도만 도는 경우 {""orbit"":{""side"":""left"",""degrees"":180}}. 각도 없는 측면 이동은 StrafeLeft/Right. 도주 방향을 정하면 DisengageLeft/Right를 사용한다.
반지름 3m를 명시하고 시계 방향으로 계속 돌라고 하면 {""distance"":{""target"":3,""orbit"":""left""}}이다. 반대 방향은 right다. 몇 도 또는 몇 바퀴 뒤 멈추라고 한 경우에만 degrees를 넣는다. 공격 금지가 함께 있으면 같은 선택에 holdFire:true도 지정한다.
destination 예 {""destination"":{""id"":""SavedPosition"",""slot"":""매복"",""stopDistance"":0.1}}. waypoints에서 id를 고른다. DuelStart는 경기 시작, StageStart는 단계 시작, SavedPosition은 기억한 자리, Center는 중앙, Point는 x/z 좌표, Enemy/EnemyLead는 상대 현재/예상 위치, StageOffset은 direction(Forward/Back/Left/Right)과 meters를 지정한다. 원문에 없는 좌표를 만들지 않는다. remember:true 또는 remember:""이름""은 그 단계 진입 때 내 위치를 기록한다. 회피 전 자리로 복귀하라는 지시는 회피 단계 진입 시 저장 → 위협이 사라지면 복귀 단계에서 SavedPosition → waypointReached로 다음 행동을 표현한다. 저장하기 전에 SavedPosition을 사용하지 않는다.
명시 회피는 실제 투사체 경로가 내 위치를 지나는 projectileOnCourse 또는 frostOnCourse 조건과 EvadeProjectile을 쓴다. 창이 완전히 지나간 뒤 복귀하면 incomingFrost의 False를 기다린다. 불장판에서 벗어나려면 inEnemyFire의 True와 ExitEnemyField를 쓴다. 장판 밖에서부터 우회하는 이동은 avoidFire:true. 상대가 빗맞힌 뒤는 enemyMissedStrike나 enemyMissedProjectile, 내가 빗맞힌 뒤는 recentMiss다. 순간이동·점프·엄폐·무적은 지원하지 않는다.
이동이나 행동 선택이 열린 일반 교전 구간만 utility를 고른다. 판단을 맡기고 별도 제한이 없으면 {""utility"":{}}로 충분하다. 성향 생략 시 Balanced, 후보 생략 시 빌드가 쓸 수 있는 후보 전체다. Aggressive/Cautious 성향을 지정하거나 행동을 제한한 경우에는 해당 속성을 넣는다. 제한이 있으면 candidates를 명시하고 utilityActions에서 금지 행동을 제외한 후보를 고른다. 쫓지 마라 → Approach와 KeepDistance 제외. 후보가 하나만 남으면 utility 대신 그 행동을 직접 지정한다. 느슨한 거리 선호만 preferredDistance로, 명시한 거리는 distance로 지정한다. 명시한 공격·후퇴·회피·고정 대기는 별도 행동으로 표현한다.
패시브 빌드는 skillMode와 cast를 쓰지 않는다. 화염 강타는 AimedStrike로 연계하고, 파도 반격·번개 기동 조건에는 skillReady를 쓸 수 있다. 방패 반격은 counterReady, 스킬마다 실제 사거리와 조준이 다르다.
‘상황에 맡겨’ 또는 방향·거리·종류가 정해지지 않은 일반 이동 단계는 unsupported로 거절하지 말고 그 구간만 utility로 표현한다. 앞 단계의 명시 조건이나 금지는 그대로 둔다. 예: 번개 기동에서 충전 전 왼쪽 선회는 skillReady=False의 move:StrafeLeft, 충전 후 접근·기본 공격·대기 판단은 otherwise의 utility:{candidates:[""Approach"",""BasicAttack"",""Wait""]}로 표현한다. 적중하면 충전을 소모하므로 같은 조건이 다시 평가된다.
원문의 모든 조건·방향·금지·순서를 보존한다. 결과는 응답 스키마의 객체 하나다.";

        static void CheckRepairedRestrictions(JObject before, JObject after)
        {
            // A schema repair should fill in missing or malformed fields without freeing a previously restricted rule.
            foreach (string flag in new[] { "holdFire", "holdSkill" })
            {
                var restrictedPaths = after.SelectTokens("$.." + flag)
                    .Where(value => value.Type == JTokenType.Boolean && (bool)value)
                    .Select(value => value.Path).ToHashSet();
                foreach (var value in before.SelectTokens("$.." + flag))
                    if (value.Type == JTokenType.Boolean && (bool)value && !restrictedPaths.Contains(value.Path))
                        throw new FormatException($"{value.Path} · 형식을 고칠 때 기존 공격·스킬 금지 규칙을 유지하세요.");
            }
        }

        // cancelled: checked every frame; once true the in-flight call is aborted and finish is never called.
        // model: the LLM port; tests pass a fake, the server uses Gemini.
        public static IEnumerator Interpret(string sentence, FighterBuild build, Action<string,string> finish, Func<bool> cancelled = null)
            => Interpret(sentence, build, finish, cancelled, new GeminiClient());

        public static IEnumerator Interpret(string sentence, FighterBuild build, Action<string,string> finish, Func<bool> cancelled, IModelClient model)
        {
            cancelled ??= () => false;
            if (cancelled()) yield break;
            var trace = StrategyTrace.Start(sentence, build, model);
            var actions = Strategy.AvailableActions(build);
            string input = JsonConvert.SerializeObject(new {
                build, skill = SkillBuilds.Name(build.skill), skillEffect = SkillBuilds.Description(build.skill),
                skillRange = SkillBuilds.Range(build.skill), actions,
                fallbackActions = Strategy.AvailableFallbacks(build).Select(move => move.ToString()),
                utilityActions = Strategy.AvailableUtilityMoves(build),
                skillTargets = SkillBuilds.SupportedTargets(build.skill).ToDictionary(target => target.ToString(), SkillBuilds.TargetLabel),
                waypoints = Strategy.AvailableWaypoints(build),
                offsetTarget = SkillBuilds.SupportsOffsetTarget(build.skill) ? new {
                    anchors = Enum.GetNames(typeof(AimAnchor)), directions = Enum.GetNames(typeof(AimDirection)), maxMeters = SkillBuilds.MaxAimOffset
                } : null,
                sensors = Strategy.AvailableSensors(build), sentence
            });
            float deadline = Time.realtimeSinceStartup + DeadlineSeconds;
            string instruction = input;
            string system = Contract;
            string reviewedCandidate = null;
            JObject repairSource = null;
            bool repaired = false;
            string draftSchema = StrategyIntent.Schema(build, false);
            string reviewSchema = StrategyIntent.Schema(build, true);
            string modelPhase = "Draft";
            while (true)
            {
                string draft = null, failure = null;
                yield return model.Generate(system,instruction,deadline,cancelled,(j,e) => { draft=j; failure=e; },
                    reviewedCandidate == null ? draftSchema : reviewSchema);
                if (cancelled()) { trace?.Write("Cancelled", new { phase = modelPhase }); yield break; }
                trace?.ModelResponse(modelPhase, draft, failure);
                if (failure != null) { finish(null,failure); yield break; }
                string validationError = null;
                bool invalidJson = false;
                Strategy plan = null;
                bool verified = false;
                JObject obj = null;
                try
                {
                    if (string.IsNullOrWhiteSpace(draft)) throw new FormatException("작전 JSON이 비어 있습니다.");
                    if (draft.Length > 16384) throw new FormatException("작전 JSON이 너무 큽니다.");
                    obj = Strategy.ReadRuleJson(draft);
                    verified = reviewedCandidate != null && obj.Count == 1 &&
                        obj["verified"]?.Type == JTokenType.Boolean && (bool)obj["verified"];
                    if (!verified && !(obj.Count == 1 && obj["unsupported"]?.Type == JTokenType.String))
                    {
                        if (obj["unsupported"] != null || obj["verified"] != null)
                            throw new FormatException("검토·지원 불가 응답에는 작전 규칙을 함께 넣을 수 없습니다.");
                        plan = StrategyIntent.Compile(obj, build);
                        if (modelPhase == "Repair" && reviewedCandidate == null && repairSource != null)
                            CheckRepairedRestrictions(repairSource, obj);
                    }
                }
                catch (Exception ex) when (ex is JsonException || ex is FormatException || ex is OverflowException)
                {
                    validationError = ex.Message;
                    invalidJson = ex is JsonException;
                }
                if (validationError != null)
                {
                    trace?.Write("ValidationFailed", new { phase = modelPhase, validationError, invalidJson, retry = !repaired });
                    if (repaired)
                    {
                        Debug.LogWarning("작전 검증 실패 · " + validationError);
                        finish(null, invalidJson
                            ? "작전 해석 결과의 형식을 확인하지 못했습니다. 다시 해석해 주세요."
                            : "작전 검증 실패 · " + validationError);
                        yield break;
                    }
                    repaired = true;
                    modelPhase = "Repair";
                    repairSource = obj;
                    instruction = JsonConvert.SerializeObject(new {
                        request = JObject.Parse(input),
                        reviewContext = reviewedCandidate == null ? null : JObject.Parse(instruction),
                        invalidDraft = draft?.Substring(0,Math.Min(16384,draft.Length)),
                        validatorError = validationError,
                        task = reviewedCandidate == null
                            ? "request.sentence를 기준으로 잘못된 형식만 고치세요. 올바른 조건·금지·방향·순서는 유지하고, 원문에 없는 위치 저장은 추가하지 마세요. 의도 객체 전체를 반환하세요."
                            : "request.sentence와 reviewContext의 후보·예시를 다시 대조하세요. 원문의 조건·금지·방향·순서를 보존하세요. 후보가 맞으면 verified:true, 다르면 수정한 의도 객체 전체를 반환하세요."
                    });
                    continue;
                }
                if (verified || plan == null || reviewedCandidate != null)
                {
                    string json = verified ? reviewedCandidate : plan?.Json ?? draft;
                    trace?.Write(plan == null && !verified ? "Unsupported" : "Accepted", new { source = modelPhase, json });
                    finish(json,null);
                    yield break;
                }
                reviewedCandidate = plan.Json;
                modelPhase = "Review";
                trace?.Write("ValidatedDraft", new { json = plan.Json, preview = plan.Preview });
                system = Contract + @"
지금은 작전 검토 단계다. 원문 각 절(이동 목표/공격/거리/금지/쿨다운/단계 전환)을 검증된 미리보기와 openingExamples에 대조한다.
액티브 스킬의 기본 자동 사용과 명시 조건·금지를 skillMode로 구별한다. 계속할 이동과 스킬만 사용하라는 지시가 함께 있으면 skillWhenReady로 결합하고, 스킬의 사거리 밖과 재사용 중에도 이동이 유지되는지 확인한다. Auto 시전은 실행기가 이 행동 위에서 별도로 판단한다.
명시된 행동에 Utility를 사용하거나 판단을 열어 둔 교전 구간에 Wait 한 가지를 억지로 선택하지 마라. Utility 후보와 거리 선호에 원문의 금지·조건을 반영했는지 확인한다. Utility가 허용된 구간의 예시는 관측 결과를 바탕으로 선택한 후보이며, 확정된 규칙의 수정 결과가 아니다.
openingExamples는 서로 독립적인 시작 상황이며 과거 사건이 없다. 반복·횟수·사건에 대해서는 단계 전환과 단계 내 기억을 직접 검사한다.
contextExamples는 전투 도중 관측할 수 있는 상황을 가정해 같은 판정으로 선택한 행동이다. 투사체가 준비 중인 경우와 실제 내 위치를 지나는 경우, 지대의 안·밖·만료, 이동 목표와 다음 행동을 원문에 대조한다.
치고 빠지기는 적중 전 기본 공격을 위해 접근하고, 방금 적중했을 때만 후퇴하는지 대조한다. 명시적으로 계속 후퇴하거나 추격을 금지한 작전에는 이 접근을 추가하지 않는다. 기본 공격 조건에 inSkillRange나 enemyInMeleeRange를 쓰지 않는다.
후퇴의 목표 간격을 지정한 문장은 원문의 숫자와 retreatTo 값을 직접 대조한다. 해당 조건에서 목표보다 멀리 있는 예시를 확인하고, 거리 유지 규칙이 접근을 선택하면 retreatTo로 수정한다.
거리 유지와 선회의 목표 거리 숫자가 하나라면 candidate의 행동에 targetDistance로 보존됐는지 확인한다. 원문이 범위를 지정했다면 min/max를 보존한다.
회피 후 직전 자리 복귀가 있으면 회피 시작 시 위치 저장, 서리창 비행 종료 후 SavedPosition 복귀, 도착 후 다음 행동을 차례로 확인한다. 회피로 탄도를 벗어났어도 창이 날아가는 중이면 원래 자리로 돌아가지 않는다.
멀리 있을 때 평소 행동과 쿨다운 중 행동을 구분한다. 접근이 필요한 지시에서 멀리 떨어진 채 옆으로만 도는 규칙, 간격만 지시했는데 선회하는 규칙, 도주 지시에서 추격하는 규칙, '쫓지 마'나 'N m까지 물러나'에서 멀리 있을 때 접근하는 규칙, 조건이 이미 참인 openingExamples에서 원문 행동과 다른 첫 행동은 원문의 해당 절을 복원해 수정한다. 공격이 금지된 단계에서 절대 공격하지 않는다.
모든 조항이 충족되면 {""verified"":true}만 반환한다. 원문이 지시하지 않은 변경은 피한다. 누락/충돌이 있으면 응답 스키마에 맞는 수정된 의도 객체 전체 또는 unsupported를 반환한다.";
                instruction = JsonConvert.SerializeObject(new { request = JObject.Parse(input), candidate = JObject.Parse(draft),
                    preview = plan.Preview, openingExamples = plan.OpeningExamples(build), contextExamples = plan.ContextExamples(build) });
            }
        }
    }
}
