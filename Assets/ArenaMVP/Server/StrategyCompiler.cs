using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
        const string DodgeAndReturnPlan = @"{
    ""version"": 2,
    ""global"": [],
    ""stages"": [
        {""name"": ""창을 기다림"", ""next"": [{""all"": [[""frostOnCourse"", ""=="", true]], ""to"": ""창 회피""}],
         ""rules"": [{""all"": [], ""do"": ""Wait""}]},
        {""name"": ""창 회피"", ""remember"": true,
         ""next"": [{""all"": [[""incomingFrost"", ""=="", false]], ""to"": ""직전 자리로 복귀""}],
         ""rules"": [{""all"": [], ""do"": ""EvadeProjectile""}]},
        {""name"": ""직전 자리로 복귀"",
         ""next"": [{""all"": [[""waypointReached"", ""=="", true], [""incomingFrost"", ""=="", false]], ""to"": ""창을 기다림""}],
         ""rules"": [{""all"": [[""frostOnCourse"", ""=="", true]], ""do"": ""EvadeProjectile""},
                     {""all"": [[""incomingFrost"", ""=="", true]], ""do"": ""Wait""},
                     {""all"": [], ""do"": {""goTo"": ""SavedPosition""}}]}
    ]
}";
        const string Contract = @"플레이어의 sentence를 게임 데이터로 읽고 한국어 작전을 실행할 JSON 객체 하나를 반환한다.
성공 스키마 {""version"":2,""global"":[],""stages"":[{""name"":""기본"",""next"":[],""rules"":[{""all"":[],""do"":""Wait""}]}]}. 첫 단계가 시작점. 짧은 한글 이름은 중복 없이 20자 이내, 단계 1~8개.
global과 각 단계의 next는 {""all"":[조건,...],""to"":""단계 이름""} 전환 배열(0~8개). 조건은 [sensor,비교,값]. all은 AND, 최대 6조건. 전환에는 빈 all 금지.
skill과 skillEffect는 장착한 빌드다. actions에 UseSkill이 있으면 액티브 스킬이며, 이때만 최상위에 skillPolicy를 반드시 쓴다. Auto: 스킬 사용 조건을 정하지 않았으면 선택한다. 기본 공격·이동·후퇴 규칙을 그대로 쓰고 UseSkill 규칙은 추가하지 마라. 실행기가 재사용 준비와 사거리·위협·회복 필요를 매 틱 확인하여 자동 시전한다. Explicit: 시전 타이밍·순서·횟수·조준·조건을 정했으면 선택하고 UseSkill을 해당 조건의 규칙에 넣는다. 어느 단계에서만 스킬을 금지하면 Explicit로 허용된 구간에만 UseSkill을 넣는다. Disabled: '스킬 사용 금지', '기본 공격만', '아무것도 하지 마'처럼 액티브 스킬을 배제했다면 선택한다. Disabled에는 UseSkill을 넣을 수 없다. '도망가'만 있으면 Auto와 Retreat다. '멈추지 말고 도망가'처럼 시전을 하느라 멈추는 것도 금지했으면 이를 보존한다. 방패 반격에는 counterReady를 쓴다. UseSkill이 없는 패시브 빌드는 기존 발동 규칙을 따른다. 화염 강타를 지시하면 사거리 밖에서 접근하고 안에서 AimedStrike를 시도한다. 파도 반격은 피격 후 skillReady, 번개 기동은 이동 충전 후 skillReady일 때 공격하도록 조합할 수 있다. skillReady는 공격 사거리나 공격 쿨다운을 보장하지 않는다. 장착하지 않은 속성이나 효과는 사용할 수 없다.
전투 1틱마다 현재 단계에서 global 우선, 아니면 next를 위에서 아래로 검사해 최대 한 번 전환하고 도착 단계의 행동을 바로 선택한다. global이 이미 현재 단계를 가리키면 유지. next 자기 전환은 재시작.
액티브 스킬의 정책은 규칙을 쓰기 전에 결정한다. '스킬 써', '스킬을 쓸 수 있으면 써', '쿨타임마다 스킬'은 별도 수치·시전 순서·조준이 없으면 모두 Auto다. 이런 문장에 UseSkill 행이나 skillReady 조건을 추가하지 않는다. 'HP가 30% 미만일 때만', '한 번 던진 뒤 후퇴', '상대 예상 진로로 조준'처럼 자동 사용과 다른 조건이 있으면 Explicit로 그 차이를 규칙에 넣는다.
hitsDealt(내가 맞힘), hitsTaken(내가 맞음), stageSeconds는 단계 진입 시 0. 적중/피격은 공격 시도가 아니라 확정된 타격 후 다음 틱부터 보인다. combatSeconds는 경기 시작 기준. 편집 중 시계 정지.
관측값과 타입은 sensors를 따른다. 숫자 비교는 < <= > >= == !=, 불리언은 == !=. HP %를 0~1로. N번 뒤에는 해당 횟수 >= N. 적중 기준과 피격 기준을 뒤집지 마라.
각 단계 rules는 1~12개. 처음 일치한 행동, 끝 행만 all:[] 필수. do는 행동 ID 또는 아래 이동·조준·거리 설정 객체다. 객체 필드명은 예시의 대소문자를 지킨다. 예: ""3미터 간격을 유지해""는 rules:[{""all"":[],""do"":{""min"":2.9,""max"":3.1}}]. 원하는 범위 안이면 대기한다.
원문에서 행동을 정하지 않은 교전 구간은 do:{""utility"":{""style"":""Balanced"",""candidates"":[...]}}로 남긴다. '상황 봐서 싸워', '잘 싸워'는 Balanced, '공격적으로 싸워'는 Aggressive, '안전하게 싸워'는 Cautious. 후보는 utilityActions의 ID 중 서로 다른 두 개 이상. 제한이 없으면 가능한 후보를 모두 넣어라. Approach 접근, KeepDistance 거리 조절, BasicAttack 기본 공격, Wait 대기다. 상대 스킬을 피하라는 명시 지시는 조건 행에 EvadeProjectile 또는 ExitEnemyField로 쓴다. 공격 제한이 있으면 BasicAttack을 제외한다. 다가가지 말라는 제한에는 접근할 수 있는 Approach와 KeepDistance를 제외한다. 선호 거리만 '가능하면 3m'처럼 느슨하게 요청한 경우에만 KeepDistance와 함께 preferredDistance:3을 넣는다. 거리·방향·대기·후퇴·복귀·공격 등의 행동이나 조건을 정한 행은 원래 do 형식으로 쓴다. 예: 'HP 30% 아래면 후퇴, 평소엔 상황 봐서 싸워'는 조건 행 Retreat와 기본 Utility 행. '공격할 때까지 기다려', '후퇴만 해', '항상 3m 유지'처럼 행동을 정한 구간을 Utility로 바꾸지 마라. 별도 행동 없이 스킬 조건만 지정했다면 그 조건은 UseSkill 행, 다른 상황은 Utility 행으로 두되 대기·이동·공격 금지 같은 제한을 지켜라. '조건에서만 공격'의 그 밖 구간에는 기본 공격과 스킬을 임의로 허용하지 마라.
공격 설정 예: ""오는 길에 장판을 깔고, 안 닿으면 기다리고, 다시 쓸 수 있을 때까지 오른쪽으로 빠져"" → do:{""action"":""UseSkill"",""target"":""Lead"",""onOutOfRange"":""Wait"",""onCooldown"":""DisengageRight""}. action은 보유한 BasicAttack, AimedStrike, UseSkill 중 하나. target은 UseSkill에서만 skillTargets의 ID 또는 지원되는 offsetTarget 객체를 쓴다. Enemy는 현재 위치, Lead는 관측된 이동에 따른 예상 위치, Self는 내 발밑으로 상대 거리와 무관하다. “내 발밑”에는 inSkillRange 조건을 붙이지 않는다.
onOutOfRange와 onCooldown은 fallbackActions의 이동 또는 대기다. 생략하면 Wait. 사거리 밖을 먼저 판단하고, 사거리 안에서만 재사용 여부를 본다. 시전·예고 준비가 끝나야 움직인다. 명시한 대체 행동을 수행하려면 같은 행의 all에 그 분기를 막는 거리·준비 조건을 넣지 않는다. “쫓지 마”에는 접근 대안을 넣지 않는다. “스킬이 닿을 때까지 접근”은 onOutOfRange:Approach. 재사용 중에 다른 공격을 지시하면 별도 rules로 표현한다. 공격 설정 객체에는 strike:true를 붙이지 않는다.
“화염탄을 던져”처럼 상대에게 스킬을 쓰라고만 했으면, 위치 고정·추격 금지·목표 거리 지시가 없는 한 스킬 사거리까지 접근하게 한다. 자기 위치 시전에는 onOutOfRange를 생략한다. 조준 방식을 지정하지 않았으면 그 빌드의 기본 조준을 사용한다.
min/max는 목표 거리대(m), orbit은 상대를 향한 선 기준 left(시계 방향), right(반시계 방향), none 중 하나. 좌우 이동·도주·선회 중 캐릭터는 실제 진행 방향을 본다. 거리 조정과 선회를 함께 한다. 3m 정도면 2.9~3.1m. 거리 유지 기본 3m. orbit은 선택 필드. 원문에 선회/측면 이동 의도가 명시된 때만 넣는다. 단순 간격 유지에는 orbit을 생략한다. 방향만 요청하면 StrafeLeft/Right. 방향 미지정 선회는 left.
“오른쪽으로 돌아”는 StrafeRight, “오른쪽으로 빠지며 거리를 벌려”는 DisengageRight. 왼쪽도 같은 방식이다. 해당 빌드의 actions에서 가능한 ID만 사용한다.
“오른쪽으로 파고들어”는 AdvanceRight, “도망치는 적 앞길을 막아”는 enemyRetreating일 때 Intercept. MoveToCenter는 경기장 중앙까지 일반 속도로 달린다. 위치 목표에 도착하면 대기한다. 상대의 퇴로를 막는 이동은 앞길로 달려가는 것이고 상대의 이동 자체를 막는 효과는 없다.
“화염탄이 나를 향하면 피하고 다시 3m를 유지해”는 projectileOnCourse가 참인 행에 EvadeProjectile, 마지막 행에 거리대를 넣는다. 투척 준비만 보고 먼저 움직이라는 지시에 incomingBolt를 쓴다. 불장판 안에서 ExitEnemyField, 내 치유 지대 밖에서 ReturnToGrove를 쓸 수 있다. 회피에는 점프·순간이동·무적이 없다. 숲지기가 지대를 설치해야 복귀할 수 있다.
“피해”처럼 수단이 열려 있으면 걸어서 피할 수 있다. “점프해서 피해”나 “순간이동해”처럼 미지원 동작을 명시하면 그 동작과 가능한 이동 대안을 unsupported에 설명한다. 경기장 장식은 엄폐나 충돌 판정 대상으로 사용할 수 없다.
“상대가 빗맞히면 반격”은 상대 예고 공격의 실제 빗나감(enemyMissedStrike)이나 상대 투사체의 빗나감(enemyMissedProjectile)을 사용한다. 내 예고 공격의 빗나감(recentMiss), 단순히 내 위치가 탄도 밖에 있는 상태와 구분한다. 예고 공격과 투사체 중 어느 쪽이든에 반응할 때는 각 조건을 별도 규칙 행으로 쓴다.
“상대를 왼쪽으로 2m 돌아간 뒤 멈춰”는 처음 단계에서 StrafeLeft, next stageTravel >= 2 때 Wait 단계로 전환한다. stageTravel은 현재 단계에서 실제로 이동한 길이(m)다. “벽에서 1m 이내면”은 wallDistance <= 1. centerDistance는 경기장 중앙까지 거리, enemyInMeleeRange는 내가 상대의 기본 공격 사거리 안에 있다는 뜻이다. StrafeLeft/Right는 상대 기준 선회다. 처음 본 상대 방향을 기준으로 왼쪽 2m 직진은 {""goTo"":""StageOffset"",""direction"":""Left"",""meters"":2}로 지정한다.
불장판으로 “둘 사이를 막아”는 target:Between, “내가 볼 때 상대 왼쪽 옆에 깔아”는 EnemyLeft다. 중간 지점은 그 지점까지의 거리로 판정하므로 Between 행의 all에 inSkillRange를 넣지 않는다. 장판을 까는 것은 자리를 위협하는 행동이며 적을 붙들어 놓는 효과는 없다.
GoTo는 문자열 대신 do:{""goTo"":목적지}로 쓴다. waypoints의 DuelStart=경기 시작 자리, StageStart=단계 시작 자리, SavedPosition=마지막으로 기억한 자리, Center, Point(x,z), Enemy, EnemyLead(직전 속도로 1초 뒤), StageOffset(direction:Forward/Back/Left/Right,meters). stopDistance(m)는 목적지에 얼마나 가까워지면 멈출지다. Point의 x는 -6~6, z는 -4~4. 원문에 좌표가 없으면 만들지 마라. 도착 조건은 waypointReached. GoTo는 공격 대안 ID 문자열로 쓸 수 없으므로 준비 여부에 따른 별도 규칙으로 나눈다.
“회피 직전 자리로 돌아와”는 보통 단계 → 위협이 생기면 회피 단계(단계 속성 ""remember"":true, 들어간 틱의 내 좌표를 한 번 저장, do:EvadeProjectile) → 위협이 사라지면 복귀 단계(do:{""goTo"":""SavedPosition""}, 도착 후 원래 단계). 두 자리를 따로 기억하라고 하면 각 단계에 ""remember"":""매복""처럼 이름을 붙이고 {""goTo"":""SavedPosition"",""slot"":""매복""}으로 그 자리를 선택한다. 같은 이름의 다음 저장은 그 자리만 갱신한다. 새 작전은 기억을 비우므로 모든 복귀 지시에 먼저 저장할 단계가 있어야 한다.
“반 바퀴 돌고 멈춰”는 do:{""orbit"":""left"",""degrees"":180}. 반 바퀴 뒤 공격은 next:[{""all"":[[""stageOrbitLeft"","">="",180]],""to"":""공격""}]. 원문에 간격도 있으면 같은 객체에 min,max. degrees는 현재 단계의 누적 각도, stageTravel은 보행 길이다. 새 각도로 다시 시작하려면 단계를 전환한다. stageVisits는 한 작전에서 이 단계에 들어온 횟수, stageCasts는 현재 단계의 실제 시전 횟수, stageDamageTaken/Dealt는 실제 HP 피해량이다.
“불장판을 밟지 말고 접근해”는 do:{""move"":""Approach"",""avoid"":""EnemyFire""}. goTo, 선회·거리대, 이동 대안이 있는 공격 객체에도 avoid를 붙일 수 있다. 장판 밖에서부터 우회하되 도착 가능 구역 전체가 막히면 기다린다. 대기 중 내 발밑에 장판이 깔려도 탈출하라는 지시는 inEnemyFire → ExitEnemyField를 높은 우선순위로 둔다.
offsetTarget이 있으면 target:{""anchor"":""Enemy"",""direction"":""EnemyTravel"",""meters"":2}는 상대가 직전에 움직인 방향으로 2m 앞이다. Self/Enemy/Between 기준점과 제공된 방향을 사용한다. EnemyTravelBack은 진행 반대, Left/Right는 내가 상대를 볼 때의 좌우. 상대가 멈춰 진행 방향을 알 수 없으면 기준점을 쓴다. 코트 안으로 제한한 최종 지점까지의 거리로 시전 여부를 판단하므로 inSkillRange로 해당 행을 막지 마라. 거리·방향이 없는 일반 예측 조준에는 기존 Lead를 쓴다.
선택적 행 속성 ""strike"":true이면 이동·대기 중 사거리 안이고 쿨다운 완료일 때 기본 공격을 우선한다. 공격을 요청하지 않거나 금지한 작전에는 임의로 추가하지 마라.
가까이 붙어 싸워 → 기본 행 do:""Approach"",strike:true. 사거리 밖에서 쫓지 말고 오는 적만 때려 → do:""Wait"",strike:true. 도망가 → do:""Retreat"".
도망가면서 때려/치고 빠져(다른 제한 없을 때) → 최근 내 적중이면 Retreat, 기본은 Approach와 strike:true. 쫓지 말라고 하면 기본 Retreat와 strike:true. '3m까지 물러나'는 3m 이상에서 Wait, 멀리서 재접근하지 않는다.
쿨다운 중 오른쪽으로 돌며 붙어서 싸워 → distance가 사거리보다 크면 Approach, 기본 StrafeRight + strike:true. 체력 금지/후퇴가 있으면 우선한다.
기본 히트앤런의 완성 예시. '도망가면서 때려'처럼 공격과 도주만 말하면 첫 적중까지 접근·타격하고 직후 0.5초 후퇴하는 한 단계 규칙을 그대로 적용한다:
{""version"":2,""global"":[],""stages"":[{""name"":""치고 빠지기"",""next"":[],""rules"":[{""all"":[[""recentHit"",""=="",true]],""do"":""Retreat""},{""all"":[],""do"":""Approach"",""strike"":true}]}]}
상황별로 행동을 고르는 단순 작전은 한 단계의 rules로 충분하다. 체력·거리·쿨다운처럼 매 틱 다시 볼 수 있는 조건으로 행동이 바뀌면 단계를 나누지 말고 같은 단계에 조건 행으로 쓴다. 도착 단계의 전환은 다음 틱에야 검사되므로, 조건으로 단계를 나누면 이미 목표 거리에 있어도 한 틱 동안 엉뚱하게 움직인다. 단계와 전환은 횟수·시간·순서가 필요할 때만 쓴다.
'N m까지 물러나/빠져'는 거리대(min/max)가 아니다. 거리대는 멀면 다시 접근한다. 같은 단계에서 [조건, distance < N] → Retreat, [조건] → Wait 두 행으로 쓴다. 예: 체력이 절반 아래면 4m까지 빠져, 그 전엔 붙어서 때려 →
{""version"":2,""global"":[],""stages"":[{""name"":""교전"",""next"":[],""rules"":[{""all"":[[""hpRatio"",""<"",0.5],[""distance"",""<"",4]],""do"":""Retreat""},{""all"":[[""hpRatio"",""<"",0.5]],""do"":""Wait""},{""all"":[],""do"":""Approach"",""strike"":true}]}]}
'쫓지 마/따라가지 마/다가오는 상대만'이면 사거리 밖에서 추격하는 Approach, AdvanceLeft/Right, Intercept나 재접근하는 거리대를 피한다. '오는 적만 기본 공격'이면 do:""Wait"",strike:true. '제자리에서 스킬만'이면 그 스킬을 시도하고 대안은 Wait, 기본 공격은 넣지 않는다.
명시한 순서/반복/횟수/지속 요구를 단계와 전환에 모두 반영한다. 예: 두 대 맞히고 2초 빠진 뒤 반복 → 교전(do:Approach,strike:true), next hitsDealt >= 2 → 이탈(do:Retreat), next stageSeconds >= 2 → 교전. '두 대 맞으면'은 hitsTaken이다.
enemyClosing은 실제 상대가 이동 중일 때만 참이다. 자리에 서서 사거리 안의 상대를 막는 지시는 do:Wait + strike:true를 사용한다. 추격하는 동안에만 따로 반응하라는 지시에 enemyClosing을 쓴다. 공격을 예고하라고 명시하면 AimedStrike 사용. 일반 기본 공격에는 예고가 없으며 회피를 보장하지 않는다. 상대의 '휘두를 때 옆으로 피해'는 enemyWindingUp일 때 해당 측면 방향으로 달린다. 상대의 비공개 의도는 읽을 수 없다.
해석은 문장의 필수 조건, 숫자, 부정, 방향, 우선순위를 모두 보존한다. 의미가 열린 지시의 수단은 빌드 능력 안에서 정하고 미리보기 가능한 단계로 풀어라. 동시에 달성할 수 없는 명시적 제약(항상 3m 유지하며 1.5m 기본 공격 명중 등), 없는 관측/능력이 필요하면 생략하지 말고 {""unsupported"":""충돌한 조항과 가능한 선택을 한국어로 설명""}을 반환한다.
단순 거리대 선회는 단일 거리대 do만 사용해 접근 중에도 선회한다. 단순 적중 후 잠깐 후퇴는 recentHit 조건을 쓰고 0.5초 후 기본 행동으로 돌아간다. 한 조건만 참일 때 행동하는 단계도 반드시 마지막에 all:[],do:Wait 등을 둔다. 같은 단계에서 기본 행을 두 번 넣지 않는다.
예문에 없는 조합도 같은 계약으로 작성한다. 추가 필드, 주석, 마크다운 금지.";

        static bool IsSpearDodgeAndReturn(string sentence) => Regex.IsMatch(sentence?.Trim() ?? "",
            @"\A(?:서리창|창)(?:을)?\s*(?:피한\s*(?:뒤|후)|피하고)\s*[,，]?\s*(?:방금\s*있던|원래(?:\s*있던)?|회피\s*직전)\s*(?:자리|위치)로\s*(?:돌아와|돌아가|복귀해)(?:\s*줘)?[.!?。！]*\z");

        // Only consume complete, unqualified orders. Conditions, counts and directions stay in the model path.
        static readonly Regex SimpleOrder = new Regex(
            @"\A(?<move>따라가|쫓아가|붙어|도망가|물러나|후퇴하)\s*면서\s*(?<order>싸움|싸워|때려|공격(?:해)?|스킬\s*(?:을\s*)?사용(?:해)?|스킬\s*(?:을\s*)?써)(?:\s*줘)?[.!?。！]*\z");

        static Strategy SimpleOrderPlan(string sentence, FighterBuild build, bool activeSkill,
            Dictionary<string,string> actions)
        {
            var match = SimpleOrder.Match(sentence?.Trim() ?? "");
            if (!match.Success) return null;
            bool useSkill = match.Groups["order"].Value.StartsWith("스킬", StringComparison.Ordinal);
            string move = match.Groups["move"].Value switch {
                "따라가" or "쫓아가" or "붙어" => "Approach",
                _ => "Retreat"
            };
            // Retreat plus melee can mean taking turns attacking and withdrawing; keep that interpretation open.
            if (move == "Retreat" && !useSkill) return null;
            if (!actions.ContainsKey(move) || (useSkill ? !activeSkill : !actions.ContainsKey("BasicAttack"))) return null;

            var rule = new JObject { ["all"] = new JArray(), ["do"] = move };
            if (!useSkill) rule["strike"] = true;
            var plan = new JObject {
                ["version"] = 2, ["global"] = new JArray(),
                ["stages"] = new JArray(new JObject {
                    ["name"] = move == "Approach" ? "추격" : "후퇴", ["next"] = new JArray(), ["rules"] = new JArray(rule)
                })
            };
            if (activeSkill) plan["skillPolicy"] = "Auto";
            return Strategy.Parse(plan.ToString(Formatting.None), build);
        }

        static JObject OutputObject(JObject properties, params string[] required) => new JObject {
            ["type"] = "object", ["properties"] = properties, ["required"] = new JArray(required),
            ["additionalProperties"] = false
        };

        static JObject OutputArray(JObject items, int minimum = 0) => new JObject {
            ["type"] = "array", ["items"] = items, ["minItems"] = minimum
        };

        static JObject ResponseSchema(bool activeSkill, bool reviewing)
        {
            // Constrain stage, rule and transition shape. The game validator owns action parameters and sensor semantics.
            var condition = new JObject { ["type"] = "array" };
            var edge = OutputObject(new JObject {
                ["all"] = OutputArray(condition, 1),
                ["to"] = new JObject { ["type"] = "string" }
            }, "all", "to");
            var rule = OutputObject(new JObject {
                ["all"] = OutputArray(condition),
                ["do"] = new JObject { ["type"] = new JArray("string", "object") },
                ["strike"] = new JObject { ["type"] = "boolean" }
            }, "all", "do");
            var stage = OutputObject(new JObject {
                ["name"] = new JObject { ["type"] = "string" },
                ["next"] = OutputArray(edge),
                ["rules"] = OutputArray(rule, 1),
                ["remember"] = new JObject { ["type"] = new JArray("boolean", "string") }
            }, "name", "next", "rules");
            var fields = new JObject {
                ["version"] = new JObject { ["type"] = "integer", ["enum"] = new JArray(2) },
                ["global"] = OutputArray(edge),
                ["stages"] = OutputArray(stage, 1)
            };
            if (activeSkill)
                fields["skillPolicy"] = new JObject { ["type"] = "string", ["enum"] = new JArray("Auto", "Explicit", "Disabled") };

            var responses = new JArray(OutputObject(fields, fields.Properties().Select(field => field.Name).ToArray()),
                OutputObject(new JObject { ["unsupported"] = new JObject { ["type"] = "string" } }, "unsupported"));
            if (reviewing)
                responses.Add(OutputObject(new JObject { ["verified"] = new JObject { ["type"] = "boolean" } }, "verified"));
            return new JObject { ["anyOf"] = responses };
        }

        static void NormalizeBooleanGuards(JArray rows)
        {
            if (rows == null) return;
            foreach (var row in rows.OfType<JObject>())
            {
                if (row["all"] is not JArray conditions) continue;
                foreach (var guard in conditions.OfType<JArray>())
                {
                    if (guard.Count != 3 || guard[0].Type != JTokenType.String || guard[1].Type != JTokenType.String ||
                        !Strategy.IsBooleanSensor((string)guard[0]) || (string)guard[1] is not ("==" or "!=")) continue;
                    if (guard[2].Type == JTokenType.String)
                    {
                        string value = (string)guard[2];
                        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) guard[2] = true;
                        else if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) guard[2] = false;
                    }
                    else if (guard[2].Type == JTokenType.Integer && guard[2].ToString() is ("0" or "1"))
                        guard[2] = guard[2].ToString() == "1";
                }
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
            bool activeSkill = SkillBuilds.Active(build.skill);
            var simple = SimpleOrderPlan(sentence, build, activeSkill, actions);
            if (simple != null)
            {
                trace?.Write("Accepted", new { source = "LocalSimpleOrder", json = simple.Json });
                finish(simple.Json, null);
                yield break;
            }
            bool canDodgeAndReturn = actions.ContainsKey("EvadeProjectile") && actions.ContainsKey("GoTo");
            if (canDodgeAndReturn && IsSpearDodgeAndReturn(sentence))
            {
                var dodgePlan = JObject.Parse(DodgeAndReturnPlan);
                if (activeSkill) dodgePlan["skillPolicy"] = "Auto";
                string json = Strategy.Parse(dodgePlan.ToString(Formatting.None), build).Json;
                trace?.Write("Accepted", new { source = "LocalDodgeAndReturn", json });
                finish(json, null);
                yield break;
            }
            string input = JsonConvert.SerializeObject(new {
                build, skill = SkillBuilds.Name(build.skill), skillEffect = SkillBuilds.Description(build.skill),
                skillRange = SkillBuilds.Range(build.skill), actions,
                dodgeAndReturnExample = canDodgeAndReturn ? new {
                    sentence = "창을 피한 뒤 방금 있던 자리로 돌아와", plan = JObject.Parse(DodgeAndReturnPlan)
                } : null,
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
            bool repaired = false;
            string draftSchema = ResponseSchema(activeSkill, false).ToString(Formatting.None);
            string reviewSchema = ResponseSchema(activeSkill, true).ToString(Formatting.None);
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
                try
                {
                    if (string.IsNullOrWhiteSpace(draft)) throw new FormatException("작전 JSON이 비어 있습니다.");
                    if (draft.Length > 16384) throw new FormatException("작전 JSON이 너무 큽니다.");
                    var obj = Strategy.ReadRuleJson(draft);
                    verified = reviewedCandidate != null && obj.Count == 1 &&
                        obj["verified"]?.Type == JTokenType.Boolean && (bool)obj["verified"];
                    if (!verified && !(obj.Count == 1 && obj["unsupported"]?.Type == JTokenType.String))
                    {
                        if (obj["unsupported"] != null || obj["verified"] != null)
                            throw new FormatException("검토·지원 불가 응답에는 작전 규칙을 함께 넣을 수 없습니다.");
                        if (activeSkill && obj["skillPolicy"] == null)
                            throw new FormatException("액티브 스킬의 사용 방식(skillPolicy)을 지정하세요.");
                        NormalizeBooleanGuards(obj["global"] as JArray);
                        if (obj["stages"] is JArray stages)
                            foreach (var stage in stages.OfType<JObject>())
                            {
                                NormalizeBooleanGuards(stage["next"] as JArray);
                                NormalizeBooleanGuards(stage["rules"] as JArray);
                            }
                        plan = Strategy.Parse(obj.ToString(Formatting.None),build);
                        if (!plan.HasStages) throw new FormatException("새 전략에는 버전 2의 단계가 필요합니다.");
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
                    system = Contract;
                    instruction = JsonConvert.SerializeObject(new {
                        request = JObject.Parse(input), invalidDraft = draft?.Substring(0,Math.Min(16384,draft.Length)),
                        validatorError = validationError, task = "원문의 모든 지시를 유지하고 오류를 고친 JSON 하나를 반환. Auto와 UseSkill의 충돌은 원문을 보고 해결한다. 일반 자동 시전이면 Auto를 유지하고 직접 시전 행을 빼며, 별도의 시전 조건·횟수·조준을 요청했으면 Explicit와 그에 해당하는 UseSkill 행을 쓴다."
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
액티브 스킬의 기본 자동 사용과 명시 조건·금지를 skillPolicy로 구별한다. openingExamples와 contextExamples의 행동은 규칙의 기본 행동이며, Auto 시전은 실행기가 이 행동 위에서 별도로 판단한다.
명시된 행동에 Utility를 사용하거나 판단을 열어 둔 교전 구간에 Wait 한 가지를 억지로 선택하지 마라. Utility 후보와 거리 선호에 원문의 금지·조건을 반영했는지 확인한다. Utility가 허용된 구간의 예시는 관측 결과를 바탕으로 선택한 후보이며, 확정된 규칙의 수정 결과가 아니다.
openingExamples는 서로 독립적인 시작 상황이며 과거 사건이 없다. 반복·횟수·사건에 대해서는 단계 전환과 단계 내 기억을 직접 검사한다.
contextExamples는 전투 도중 관측할 수 있는 상황을 가정해 같은 판정으로 선택한 행동이다. 투사체가 준비 중인 경우와 실제 내 위치를 지나는 경우, 지대의 안·밖·만료, 이동 목표와 다음 행동을 원문에 대조한다.
회피 후 직전 자리 복귀가 있으면 회피 시작 시 위치 저장, 서리창 비행 종료 후 SavedPosition 복귀, 도착 후 다음 행동을 차례로 확인한다. 회피로 탄도를 벗어났어도 창이 날아가는 중이면 원래 자리로 돌아가지 않는다. request.dodgeAndReturnExample은 단독 지시의 예시다. 복합 지시는 해당 절만 참고하고 다른 지시를 보존한다.
멀리 있을 때 평소 행동과 쿨다운 중 행동을 구분한다. 접근이 필요한 지시에서 멀리 떨어진 채 옆으로만 도는 규칙, 간격만 지시했는데 선회하는 규칙, 도주 지시에서 추격하는 규칙, '쫓지 마'나 'N m까지 물러나'에서 멀리 있을 때 접근하는 규칙, 조건이 이미 참인 openingExamples에서 원문 행동과 다른 첫 행동은 원문의 해당 절을 복원해 수정한다. 공격이 금지된 단계에서 절대 공격하지 않는다.
모든 조항이 충족되면 {""verified"":true}만 반환한다. 원문이 지시하지 않은 변경은 피한다. 누락/충돌이 있으면 계약에 맞는 수정된 v2 JSON 전체 또는 unsupported를 반환한다.";
                instruction = JsonConvert.SerializeObject(new { request = JObject.Parse(input), candidate = JObject.Parse(plan.Json),
                    preview = plan.Preview, openingExamples = plan.OpeningExamples(build), contextExamples = plan.ContextExamples(build) });
            }
        }
    }
}
