using System;
using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed partial class BattleView
    {
        readonly ScrollRect[] combatStrategy = new ScrollRect[2];

        void FightScreen()
        {
            var distance = Plate(screen,"Separation",502,93,276,54);
            separation = Label(distance,"Metres",0,4,276,22,16,Paper,"",true);
            separation.alignment = TextAnchor.MiddleCenter;
            var ranges = Label(distance,"Basic attack range",0,26,276,22,14,Mist,
                $"기본 공격 사거리   A {Metres(root.State.seats[0].meleeRange)}  ·  B {Metres(root.State.seats[1].meleeRange)}");
            ranges.alignment = TextAnchor.MiddleCenter;
            DamageLabels();
            if (root.MySeat is 0 or 1)
                BuildChat(32, 538, true, root.MySeat);
            for (int p = 0; p < 2; p++)
            {
                if (!root.Local && p != root.MySeat) continue;
                int player = p;
                var seat = root.State.seats[p];
                // On a remote client only its own command panel occupies the bottom edge.
                var card = Plate(screen,"Strategy "+Id(p),CardX(p),573,596,125);
                Artwork(card,"Build",14,12,39,39,abilitySheet,3,3,AbilityIndex(seat.skill));
                Label(card,"Owner",64,9,312,22,15,SeatColor(p),Owner(p)+"  /  현재 작전",true);
                Label(card,"Build name",64,30,312,23,16,Paper,Pet(p)+" · "+SkillBuilds.Name(seat.skill));
                edit[p] = ActionButton(card,"기회 사용","작전 변경",383,10,198,43,
                    Symbol.Pause,() => root.Send(player,"edit"),true);
                combatStrategy[p] = ScrollText(card,"Strategy text",14,60,568,54,16,out current[p]);
            }
        }

        static string Metres(float? distance) => distance.HasValue ? $"{distance.Value:0.00} m" : "—";

        void StrategyScreen()
        {
            var s = root.State;
            bool initial = s.phase == Phase.InitialInput;
            if (!initial && root.MySeat is (0 or 1))
                BuildChat(32, 538, true, root.MySeat);
            var band = Plate(screen,"Phase",32,133,1216,53);
            Icon(band,initial ? Symbol.Quill : Symbol.Pause,18,13,26,Gold);
            Label(band,"Heading",56,4,257,43,24,Paper,initial ? "첫 작전 작성" : "전투 일시정지",true);
            string hint = initial ? "첫 작전은 무료입니다. 두 사람이 확정하면 전투가 시작됩니다." :
                Pet(s.requester)+"가 기회를 사용했습니다. 빌드와 작전을 고르고 두 사람이 확정하면 재개합니다.";
            Label(band,"Instruction",317,5,878,42,16,Mist,hint);
            for (int p = 0; p < 2; p++)
            {
                if (!root.Local && p != root.MySeat) continue;
                int player = p;
                var panel = panels[p] = new Panel();
                var f = s.seats[p];
                var card = Plate(screen,"Editor "+Id(p),CardX(p),197,596,502);
                Artwork(card,"Portrait",16,11,44,44,portraitSheet,3,2,PortraitIndex(f.animalId));
                Label(card,"Player",70,9,293,26,18,SeatColor(p),Owner(p)+"  /  "+Pet(p),true);
                panel.build = Label(card,"Loadout",70,34,320,21,15,Mist,SkillBuilds.Name(f.skill));
                Label(card,"Chances",388,14,188,36,16,Paper,$"남은 기회   {f.chances} / 2",true).alignment = TextAnchor.MiddleRight;
                if (!initial)
                {
                    panel.builds = new ChoiceTile[SkillBuilds.Options.Length];
                    float slot = 562f / panel.builds.Length;
                    for (int i = 0; i < panel.builds.Length; i++)
                    {
                        var choice = SkillBuilds.Options[i];
                        panel.builds[i] = Tile(card,SkillBuilds.Name(choice),17+i*slot,62,slot-3,54,28,
                            abilitySheet,3,AbilityIndex(choice),() => {
                                var seat = root.State.seats[player];
                                if (seat.ready || sent[player] > seat.revision || seat.draftSkill == choice) return;
                                int revision = seat.revision + 1;
                                sent[player] = revision;
                                root.Send(player,"draftBuild",revision,skill:choice);
                            });
                    }
                }
                int offset = initial ? 0 : 40;
                panel.recommend = ActionButton(card,"추천 전략","추천 전략",17,78+offset,562,initial ? 39 : 34,Symbol.Spark,() => {
                    var seat = root.State.seats[player];
                    if (sent[player] > seat.revision) return;
                    panel.field.text = SkillBuilds.Recommendation(seat.animalId, initial ? seat.skill : seat.draftSkill);
                    ((StrategyInputField)panel.field).FocusAtEnd();
                });
                Label(card,"Input label",17,132+offset,354,27,16,Paper,"내 작전",true);
                if (!initial)
                    panel.keep = ActionButton(card,"기존 빌드와 작전 사용","기존 설정 복원",385,129+offset,193,31,Symbol.Replay,() => {
                        var seat = root.State.seats[player];
                        int rev = Math.Max(sent[player],seat.revision)+1;
                        sent[player] = rev;
                        panel.field.text = seat.active;
                        root.Send(player,"keep",rev);
                    });
                panel.field = Field(card,"Sentence",17,166+offset,562,66,f.text,300,true);
                var placeholder = Label(panel.field.transform,"Placeholder",12,7,538,52,17,Muted,"상황과 원하는 행동을 적고 Enter를 누르세요.");
                placeholder.alignment = TextAnchor.UpperLeft;
                panel.field.placeholder = placeholder;
                // InputField.text was initialized before assigning the placeholder.
                panel.field.ForceLabelUpdate();
                panel.interpret = ActionButton(card,"해석하기","작전 해석",17,241+offset,562,39,Symbol.Quill,() => InterpretDraft(player, panel));
                panel.field.onSubmit.AddListener(_ => InterpretDraft(player, panel));
                Label(card,"Preview heading",17,286+offset,562,26,16,SeatColor(p),"해석된 행동 순서",true);
                panel.scroll = ScrollText(card,"Rules",17,316+offset,562,102-offset,16,out panel.preview);
                panel.confirm = ActionButton(card,"검증된 전략 확정","작전 확정",17,430,562,40,Symbol.Check,() => {
                    var seat = root.State.seats[player];
                    if (!MatchController.CanUseAutomaticPlan(seat) &&
                        seat.interprets >= MatchController.InterpretsPerPhase && panel.field.text.Trim() != seat.text)
                        panel.field.text = seat.text;
                    else root.Send(player,"confirm",seat.revision);
                },true);
                panel.title = Label(card,"Peer",17,473,562,23,14,Mist);
            }
        }

        bool CanInterpret(int player, Seat seat, string text) => !seat.ready && sent[player] <= seat.revision &&
            seat.interprets < MatchController.InterpretsPerPhase && (!seat.pending || text != seat.text) && text.Length > 0;

        void InterpretDraft(int player, Panel panel)
        {
            var state = root.State;
            if (state == null || state.phase is not (Phase.InitialInput or Phase.Editing) || panels[player] != panel) return;
            var seat = state.seats[player];
            string text = panel.field.text.Trim();
            if (!CanInterpret(player, seat, text)) return;
            int revision = seat.revision + 1;
            sent[player] = revision;
            root.Send(player, "interpret", revision, text);
        }

        void UpdatePanel(int p,Seat f,Seat other)
        {
            var ui = panels[p];
            string text = ui.field.text.Trim();
            bool same = text == f.text;
            bool awaiting = sent[p] > f.revision;
            int left = MatchController.InterpretsPerPhase - f.interprets;
            bool exhausted = left <= 0 && !f.pending && !awaiting;
            bool automatic = exhausted && MatchController.CanUseAutomaticPlan(f);
            bool restore = exhausted && !same && f.valid;
            ui.field.interactable = !f.ready;
            ui.recommend.interactable = !f.ready && !exhausted && !awaiting;
            if (ui.builds != null)
            {
                ui.build.text = f.draftSkill == f.skill ? SkillBuilds.Name(f.skill) :
                    $"{SkillBuilds.Name(f.skill)} → {SkillBuilds.Name(f.draftSkill)}";
                for (int i = 0; i < ui.builds.Length; i++)
                    ui.builds[i].Show(SkillBuilds.Options[i] == f.draftSkill, f.ready || awaiting, SeatColor(p));
            }
            if (ui.keep) ui.keep.interactable = !f.ready && !awaiting;
            ui.interpret.interactable = CanInterpret(p, f, text);
            Caption(ui.interpret,exhausted ? "해석 횟수 소진" : $"작전 해석  ·  남은 {Math.Max(0,left)}회");
            ui.confirm.interactable = automatic || (!f.ready && (same || restore) && !awaiting && f.valid && !f.pending);
            string preview = awaiting || (same && f.pending) ? "작전을 해석하고 있습니다…" :
                f.ready ? f.preview :
                automatic ? "해석 기회를 모두 사용했습니다. 자동 작전을 선택하면 캐릭터가 상황에 맞춰 전투합니다." :
                restore ? "해석 횟수를 모두 사용했습니다. 마지막으로 검증된 문장을 복원할 수 있습니다." :
                ui.builds != null && f.draftSkill != f.skill && !f.valid && f.error == "" ?
                    "선택한 빌드로 작전을 다시 해석해 주세요." :
                !same ? "Enter 또는 작전 해석 버튼으로 예상 행동을 확인할 수 있습니다." :
                f.error != "" ? f.error : f.preview != "" ? f.preview : "작전을 입력하거나 추천 전략 버튼을 눌러 보세요.";
            ui.preview.color = same && !awaiting && !f.pending && f.error != "" ? Gold : Paper;
            FillScroll(ui.scroll,ui.preview,preview);
            Caption(ui.confirm,f.ready ? "확정 완료  ·  상대 대기 중" : automatic ? "자동 작전으로 확정" :
                restore ? "마지막으로 해석한 문장 복원" : ui.builds != null ? "빌드와 작전 확정" : "작전 확정");
            ui.title.text = other.ready ? "상대가 작전을 확정했습니다." : "상대가 작전을 작성하고 있습니다.";
        }

        void ResultScreen()
        {
            var s = root.State;
            if (root.MySeat is 0 or 1)
                BuildChat(32, 363, false, root.MySeat);
            var card = Plate(screen,"Result",32,493,1216,205);
            Icon(card,Symbol.Trophy,21,16,44,Gold);
            Label(card,"Time",79,7,735,23,15,Gold,"경기 결과    /    "+Clock(s.combatTick),true);
            Label(card,"Winner",79,30,775,38,26,Paper,s.result,true);
            ActionButton(card,"새 전략으로 다시 경기","새 전략으로 다시 경기",907,16,289,47,Symbol.Replay,
                () => root.Send(root.Local ? 0 : root.MySeat,"restart"),true);
            for (int p = 0; p < 2; p++)
            {
                var f = s.seats[p];
                var row = Box(card,"Result "+Id(p),16+594*p,78,584,109,Deep).transform;
                Artwork(row,"Animal",10,10,63,63,portraitSheet,3,2,PortraitIndex(f.animalId));
                Label(row,"Owner",84,6,302,27,18,SeatColor(p),Owner(p)+" · "+Pet(p),true);
                Label(row,"HP",392,8,176,23,16,Paper,$"HP   {f.hp} / {f.maxHp}",true).alignment = TextAnchor.MiddleRight;
                Artwork(row,"Skill",84,43,24,24,abilitySheet,3,3,AbilityIndex(f.skill));
                Label(row,"Skill uses",116,38,450,30,16,Paper,SkillBuilds.Name(f.skill)+$"   ·   경기 중 총 발동 {f.skillUses}회");
                string observation = string.IsNullOrEmpty(f.comparison) ? $"남은 작전 변경 기회   {f.chances} / 2" : f.comparison;
                Label(row,"Observation",12,75,559,28,15,Mist,observation);
            }
        }
    }
}
