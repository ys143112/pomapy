using System;
using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed partial class BattleView
    {
        class Loadout
        {
            public ChoiceTile[] animals, skills;
            public Text fighter, stats, movement, build, description, timing;
            public RawImage detailArt;
            public Button confirm;
            public string animalId;
            public SkillBuild skill;
            public bool ready;
        }

        readonly Loadout[] loadouts = new Loadout[2];
        float CardX(int p) => root.Local ? 32 + 620*p : 342;

        void Header()
        {
            for (int p = 0; p < 2; p++)
            {
                var box = Plate(screen,"Fighter "+Id(p),p == 0 ? 24 : 842,16,414,108);
                Box(box,"Portrait frame",8,9,70,70,SeatColor(p));
                var id = Label(box,"Seat",9,80,68,20,14,SeatColor(p),Id(p),true);
                id.alignment = TextAnchor.MiddleCenter;
                names[p] = Label(box,"Fighter",90,8,184,28,18,Paper,"",true);
                hp[p] = Label(box,"HP",274,8,116,28,16,Paper,"",true);
                hp[p].alignment = TextAnchor.MiddleRight;
                Box(box,"Track",90,40,300,9,Deep);
                healthTrails[p] = Box(box,"Recent damage",90,40,300 * root.State.seats[p].hp /
                    (float)Mathf.Max(1,root.State.seats[p].maxHp),9,Paper);
                bars[p] = Box(box,"Health",90,40,300,9,SeatColor(p));
                buildStatus[p] = Label(box,"Build",90,52,311,27,15,Mist);
                actions[p] = Label(box,"Action",90,79,309,23,15,Paper);
            }
            var state = root.State;
            string phase = state.phase switch {
                Phase.AnimalSelection => "포마피", Phase.InitialInput => "첫 작전", Phase.Fighting => "자동 전투",
                Phase.Editing => "작전 타임", _ => "경기 종료"
            };
            var clock = Plate(screen,"Clock",546,16,188,70);
            var title = Label(clock,"Phase",4,5,180,22,14,Gold,phase,true);
            title.alignment = TextAnchor.MiddleCenter;
            time = Label(clock,"Time",4,27,180,35,22,Paper,"",true);
            time.alignment = TextAnchor.MiddleCenter;
        }

        void JoinScreen()
        {
            var card = Plate(screen,"Connect",142,90,996,540);
            Artwork(card,"Creekside clearing",4,4,988,302,clearingArt);
            Box(card,"Title backing",30,143,230,74,new Color(.05f,.13f,.12f,.84f));
            var title = Label(card,"Title",33,141,224,78,48,Paper,"포마피",true);
            title.alignment = TextAnchor.MiddleCenter;
            Label(card,"Hint",40,313,900,42,20,Paper,"함께 플레이할 두 사람이 같은 서버에 접속하세요.",true);
            Label(card,"Host",40,368,420,25,15,Mist,"서버 주소");
            Label(card,"Port",516,368,130,25,15,Mist,"포트");
            address = Field(card,"Address",40,399,456,46,"127.0.0.1",128);
            port = Field(card,"Port input",516,399,116,46,root.Port.ToString(),5);
            port.contentType = InputField.ContentType.IntegerNumber;
            address.onValueChanged.AddListener(_ => addressError = null);
            port.onValueChanged.AddListener(_ => addressError = null);
            connect = ActionButton(card,"경기 접속","경기 접속",652,399,304,46,Symbol.Enter,() => {
                if (string.IsNullOrWhiteSpace(address.text)) addressError = "서버 주소를 입력하세요.";
                else if (!int.TryParse(port.text,out int n) || n < 1 || n > 65535)
                    addressError = "1~65535 사이의 포트를 입력하세요.";
                else { addressError = null; root.Connect(address.text,n); }
            },true);
            status = Label(card,"Connection",40,456,916,55,16,Mist);
        }

        void WaitingScreen()
        {
            var card = Plate(screen,"Waiting",266,196,748,324);
            Artwork(card,"Creekside clearing",4,4,740,168,clearingArt);
            Label(card,"Waiting",26,188,696,54,30,Paper,"상대 플레이어를 기다리는 중",true);
            Label(card,"Identity",28,250,692,43,18,Mist,"접속 1 / 2    ·    두 번째 플레이어가 들어오면 출전 준비가 시작됩니다.");
        }

        void AnimalScreen()
        {
            for (int p = 0; p < 2; p++)
            {
                if (!root.Local && p != root.MySeat) continue;
                int player = p;
                var ui = loadouts[p] = new Loadout();
                var card = Plate(screen,"Animals "+Id(p),CardX(p),249,596,449);
                Label(card,"Player",18,8,260,35,21,SeatColor(p),Owner(p)+"  /  동물 선택",true);
                ui.animals = new ChoiceTile[root.animals.Length];
                float animalSlot = 564f / ui.animals.Length;
                for (int i = 0; i < ui.animals.Length; i++)
                {
                    var animal = root.animals[i];
                    ui.animals[i] = Tile(card,animal.build.name,17+i*animalSlot,47,animalSlot-5,85,60,
                        portraitSheet,2,PortraitIndex(animal.animalId),() => root.Send(player,"animal",text:animal.animalId));
                }
                ui.fighter = Label(card,"Role",18,137,561,23,16,Paper,"",true);
                ui.stats = Label(card,"Stats",18,162,561,21,15,Mist);
                ui.movement = Label(card,"Movement",18,184,561,20,15,Mist);
                Box(card,"Divider",18,209,560,2,Slate);
                Label(card,"Skills",18,213,510,30,19,SeatColor(p),"스킬 빌드",true);
                ui.skills = new ChoiceTile[SkillBuilds.Options.Length];
                float skillSlot = 564f / ui.skills.Length;
                for (int i = 0; i < ui.skills.Length; i++)
                {
                    var skill = SkillBuilds.Options[i];
                    ui.skills[i] = Tile(card,SkillBuilds.Name(skill),17+i*skillSlot,245,skillSlot-4,70,44,
                        abilitySheet,3,AbilityIndex(skill),() => root.Send(player,"build",skill:skill));
                }
                ui.detailArt = Artwork(card,"Selected ability",18,328,53,53,abilitySheet,3,3);
                ui.build = Label(card,"Selected build",83,319,491,28,17,Paper,"",true);
                ui.description = Label(card,"Effect",83,348,491,39,15,Mist);
                ui.timing = Label(card,"Timing",18,394,348,44,15,Mist);
                ui.confirm = ActionButton(card,"동물 확정","출전 확정",370,391,207,43,Symbol.Check,() => {
                    var seat = root.State.seats[player];
                    root.Send(player,"lockAnimal",text:seat.animalId,skill:seat.skill);
                },true);
                RefreshLoadout(player,root.State.seats[p]);
            }
        }

        void RefreshLoadout(int p, Seat seat)
        {
            var ui = loadouts[p];
            if (ui.animalId == seat.animalId && ui.skill == seat.skill && ui.ready == seat.ready) return;
            ui.animalId = seat.animalId;
            ui.skill = seat.skill;
            ui.ready = seat.ready;
            for (int i = 0; i < root.animals.Length; i++)
            {
                var animal = root.animals[i];
                bool selected = animal.animalId == seat.animalId;
                ui.animals[i].Show(selected,seat.ready,SeatColor(p));
                if (!selected) continue;
                var stats = animal.build;
                ui.fighter.text = stats.name + "   ·   " + animal.trait;
                ui.stats.text = $"체력 {stats.maxHp}     공격 {stats.damage} / {stats.interval/(float)MatchController.Hz:0.##}초     사거리 {stats.range:0.##}m";
                ui.movement.text = $"추격·선회 {stats.approach:0.##}m/s     후퇴 {stats.retreat:0.##}m/s";
            }
            for (int i = 0; i < ui.skills.Length; i++)
                ui.skills[i].Show(SkillBuilds.Options[i] == seat.skill,seat.ready,SeatColor(p));
            SetTile(ui.detailArt,3,3,AbilityIndex(seat.skill));
            ui.build.text = SkillBuilds.Name(seat.skill);
            ui.description.text = SkillBuilds.Description(seat.skill);
            if (SkillBuilds.Active(seat.skill))
            {
                var range = SkillBuilds.Range(seat.skill);
                string target = range > 0 ? $"사거리 {range:0.##}m" : "자기 위치";
                ui.timing.text = $"{target}    ·    재사용 {SkillBuilds.Cooldown(seat.skill)/(float)MatchController.Hz:0.#}초";
            }
            else ui.timing.text = seat.skill == SkillBuild.Basic ? "기본 공격" : "조건 충족 시 자동 발동";
            ui.confirm.interactable = !seat.ready;
            Caption(ui.confirm,seat.ready ? "상대 선택 대기" : "출전 확정");
        }
    }
}
