using System;
using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed class BattleView : MonoBehaviour
    {
        public MatchRoot root;
        public Transform[] fighters;
        static readonly Color Ink = Hex("#203D34"), Paper = Hex("#FAF9F3"), Sage = Hex("#DFEBDD"),
            Honey = Hex("#F9E8CD"), Lilac = Hex("#E4E8F8"), Muted = Hex("#506A5F");
        static Color Hex(string value) { ColorUtility.TryParseHtmlString(value, out var c); return c; }
        Font font;
        RectTransform shell, screen;
        Text time, status, prompt, result, comparison;
        readonly Text[] hp = new Text[2], actions = new Text[2], current = new Text[2];
        readonly Image[] bars = new Image[2];
        readonly Transform[] visuals = new Transform[2];
        readonly Text[] damageNumbers = new Text[2];
        Text separation;
        Camera arenaCamera;
        readonly Button[] edit = new Button[2];
        readonly Panel[] panels = new Panel[2];
        readonly int[] sent = new int[2];
        InputField address, port;
        Button connect;
        string layout;
        Sprite rounded;
        class Panel
        {
            public InputField field;
            public Button interpret, confirm, keep;
            public Text preview, title, chances;
        }

        void Awake()
        {
#if UNITY_SERVER && !UNITY_EDITOR
            enabled = false;
            return;
#else
            font = Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Arial" }, 22);
            var canvas = GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280,720);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            rounded = RoundedSprite();
            arenaCamera = Camera.main;
            for (int p = 0; p < fighters.Length; p++)
                visuals[p] = fighters[p].Find("Visual");
            shell = Rect(transform, "HUD", 0, 0, 1280,720);
            shell.anchorMin = shell.anchorMax = new Vector2(.5f,.5f);
            shell.pivot = new Vector2(.5f,.5f);
            shell.anchoredPosition = Vector2.zero;
#endif
        }

        static Sprite RoundedSprite()
        {
            const int size = 32;
            var tex = new Texture2D(size,size,TextureFormat.RGBA32,false) { wrapMode = TextureWrapMode.Clamp };
            for (int y=0;y<size;y++) for (int x=0;x<size;x++)
            {
                var d = new Vector2(Mathf.Max(0,Mathf.Abs(x-15.5f)-6),Mathf.Max(0,Mathf.Abs(y-15.5f)-6));
                tex.SetPixel(x,y,new Color(1,1,1,Mathf.Clamp01(10-d.magnitude)));
            }
            tex.Apply();
            return Sprite.Create(tex,new Rect(0,0,size,size),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect,new Vector4(12,12,12,12));
        }

        static RectTransform Rect(Transform parent,string name,float x,float y,float w,float h)
        {
            var rect = new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent,false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0,1);
            rect.anchoredPosition = new Vector2(x,-y);
            rect.sizeDelta = new Vector2(w,h);
            return rect;
        }

        Image Box(Transform parent,string name,float x,float y,float w,float h,Color color)
        {
            var image = Rect(parent,name,x,y,w,h).gameObject.AddComponent<Image>();
            image.sprite = rounded;
            image.type = Image.Type.Sliced;
            image.color = color;
            return image;
        }

        Text Label(Transform parent,string name,float x,float y,float w,float h,int size,Color color,string value="",bool bold=false)
        {
            var t = Rect(parent,name,x,y,w,h).gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            t.color = color;
            t.alignment = TextAnchor.MiddleLeft;
            t.supportRichText = false;
            t.raycastTarget = false;
            t.text = value;
            return t;
        }

        Button ButtonAt(Transform parent,string title,float x,float y,float w,float h,Action click)
        {
            var bg = Box(parent,title,x,y,w,h,Ink);
            var b = bg.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            var colors = b.colors;
            colors.disabledColor = new Color(.76f,.82f,.78f,.72f);
            b.colors = colors;
            Label(bg.transform,"Label",5,0,w-10,h,18,Color.white,title,true).alignment = TextAnchor.MiddleCenter;
            b.onClick.AddListener(() => click());
            return b;
        }

        InputField Field(Transform parent,string name,float x,float y,float w,float h,string value,int max)
        {
            var bg = Box(parent,name,x,y,w,h,Color.white);
            var text = Label(bg.transform,"Text",12,4,w-24,h-8,18,Ink);
            var input = bg.gameObject.AddComponent<InputField>();
            input.targetGraphic = bg;
            input.textComponent = text;
            input.characterLimit = max;
            input.lineType = InputField.LineType.SingleLine;
            input.text = value;
            return input;
        }

        static void Caption(Button b,string value) { b.GetComponentInChildren<Text>().text = value; }
        static string Pet(int p) => p == 0 ? "강아지" : "고양이";
        static string Id(int p) => p == 0 ? "A" : "B";
        string Owner(int p) => root.Local ? "플레이어 " + Id(p) : (p == root.MySeat ? "나" : "상대");
        static string Clock(int tick) => TimeSpan.FromSeconds(tick / 50d).ToString(@"mm\:ss");

        void LateUpdate()
        {
            var s = root.State;
            string key = s == null ? "join" : s.matchId + "/" + s.phase + "/" + s.phaseId + "/" + root.Connected;
            if (key != layout)
            {
                layout = key;
                if (screen) { screen.gameObject.SetActive(false); Destroy(screen.gameObject); }
                screen = Rect(shell,"Screen",0,0,1280,720);
                Array.Clear(panels,0,2);
                Array.Clear(edit,0,2);
                Array.Clear(sent,0,2);
                if (s == null) JoinScreen();
                else
                {
                    Header();
                    if (root.Connected < 2) WaitingScreen();
                    else if (s.phase == Phase.Fighting) FightScreen();
                    else if (s.phase == Phase.Finished) ResultScreen();
                    else StrategyScreen();
                }
            }
            if (s == null)
            {
                status.text = root.Status;
                connect.interactable = !root.Connecting;
                return;
            }
            time.text = Clock(s.combatTick);
            if (s.phase == Phase.Fighting && separation)
            {
                var a = s.seats[0];
                var b = s.seats[1];
                float distance = Vector2.Distance(new Vector2(a.x,a.z), new Vector2(b.x,b.z));
                separation.text = $"거리  {distance:0.00} m";
            }
            for (int p=0;p<2;p++)
            {
                var f = s.seats[p];
                string owner = root.Local ? Id(p) : Owner(p);
                hp[p].text = $"{Pet(p)} · {owner} / {(p==0?"근딜":"암살자")}    {f.hp}/{f.maxHp}";
                bars[p].rectTransform.sizeDelta = new Vector2(300f*f.hp/f.maxHp,8);
                var target = new Vector3(f.x,0,f.z);
                fighters[p].position = s.phase == Phase.Fighting ? Vector3.MoveTowards(fighters[p].position,target,Time.unscaledDeltaTime*8) : target;
                ShowContact(p, s);
                if (root.Connected < 2) continue;
                if (s.phase == Phase.Fighting)
                {
                    string hit = f.recentUntil > s.combatTick ? "   ·   적중!" : "";
                    string stage = string.IsNullOrEmpty(f.stage) ? $"규칙 {f.rule}" : f.stage;
                    string motion = f.windupUntil >= s.combatTick ? "공격 예고 중" :
                        (s.combatTick - f.lastMiss <= 12 ? "빗나감" : f.action);
                    actions[p].text = $"{stage} · " + (f.selected == f.action ? motion : f.selected + " → " + motion) + hit;
                    if (edit[p])
                    {
                        current[p].text = f.active + (string.IsNullOrEmpty(f.stageReason) ? "" : "\n" + f.stageReason + " → " + f.stage);
                        Caption(edit[p],f.chances == 0 ? "기회 소진  ·  0 / 2" : $"기회 사용  ·  {f.chances} / 2");
                        edit[p].interactable = f.chances > 0;
                    }
                }
                if (panels[p] != null) UpdatePanel(p,f,s.seats[1-p]);
            }
        }

        void ShowContact(int p, MatchState state)
        {
            var visual = visuals[p];
            var me = state.seats[p];
            var other = state.seats[1-p];
            var toward = new Vector3(other.x-me.x, 0, other.z-me.z).normalized;
            if (toward == Vector3.zero) toward = p == 0 ? Vector3.right : Vector3.left;

            // Pose only the visible model. Deriving its pose from combat time also freezes it during edits.
            float attack = Mathf.Clamp01(me.TicksSinceStrike(state.combatTick) / 18f);
            float impact = Mathf.Clamp01(other.TicksSinceStrike(state.combatTick) / 28f);
            float lunge = attack < .32f ? Mathf.Sin(attack / .32f * Mathf.PI * .5f) :
                Mathf.Pow((1f-attack)/.68f, 2);
            float recoil = me.lastDamageTaken > 0 ? Mathf.Max(0, Mathf.Sin((impact-.22f)/.78f*Mathf.PI)) : 0;
            visual.localPosition = toward * (.46f*lunge - .19f*recoil) + Vector3.up * (.20f*lunge);
            if (me.windupUntil >= state.combatTick)
            {
                toward = new Vector3(me.aimX,0,me.aimZ);
                float progress = 1f - (me.windupUntil-state.combatTick)/(float)MatchController.WindupTicks;
                visual.localPosition -= toward*(.16f+.18f*progress);
            }
            visual.localRotation = Quaternion.LookRotation(-toward) * Quaternion.Euler(-15*lunge,0,8*recoil);
            visual.localScale = new Vector3(1-.10f*lunge+.10f*recoil, 1+.14f*lunge-.18f*recoil, 1+.18f*lunge);

            if (state.phase != Phase.Fighting || !damageNumbers[p]) return;
            var number = damageNumbers[p];
            number.enabled = impact < 1 && me.lastDamageTaken > 0;
            if (!number.enabled) return;
            number.text = "−" + me.lastDamageTaken;
            number.color = new Color(1,.97f,.88f, Mathf.Clamp01((1-impact)*4));
            var world = fighters[p].position + new Vector3(0, 0, .63f+.55f*impact);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(screen, arenaCamera.WorldToScreenPoint(world), null, out var local);
            number.rectTransform.anchoredPosition = local;
        }

        void Header()
        {
            for (int p=0;p<2;p++)
            {
                var box = Box(screen,"Fighter "+Id(p),p==0?32:908,24,340,86,Ink).transform;
                hp[p] = Label(box,"HP",20,6,302,34,17,Paper,"",true);
                Box(box,"Track",20,44,300,8,Muted);
                bars[p] = Box(box,"Health",20,44,300,8,p==0?Hex("#AFD68C"):Hex("#CBB0D9"));
                actions[p] = Label(box,"Action",20,54,305,26,14,Sage);
            }
            time = Label(Box(screen,"Clock",580,24,120,52,Ink).transform,"Time",0,0,120,52,25,Paper,"",true);
            time.alignment = TextAnchor.MiddleCenter;
        }

        void JoinScreen()
        {
            var card = Box(screen,"Connect",374,190,532,324,Paper).transform;
            Label(card,"Title",28,18,470,50,32,Ink,"포마피  ·  경기 접속",true);
            Label(card,"Hint",28,76,470,34,18,Muted,"두 PC에서 같은 전용 서버에 접속하세요.");
            Label(card,"Host",28,120,310,24,15,Ink,"서버 주소");
            Label(card,"Port",370,120,130,24,15,Ink,"TCP 포트");
            address = Field(card,"Address",28,148,326,48,"127.0.0.1",128);
            port = Field(card,"Port input",370,148,134,48,root.Port.ToString(),5);
            connect = ButtonAt(card,"경기 접속",28,214,476,44,() => {
                if (int.TryParse(port.text,out int n) && n>=1 && n<=65535) root.Connect(address.text,n);
                else status.text = "1~65535 사이의 포트를 입력하세요.";
            });
            status = Label(card,"Connection",28,265,476,50,16,Muted);
        }

        void WaitingScreen()
        {
            var card = Box(screen,"Waiting",348,274,584,160,Paper).transform;
            Label(card,"Waiting",28,24,528,54,28,Ink,"상대 플레이어 접속 대기",true);
            Label(card,"Identity",28,87,528,48,19,Muted,$"내 캐릭터는 {Pet(root.MySeat)}입니다. 두 명이 접속하면 시작합니다.");
        }

        void FightScreen()
        {
            separation = Label(Box(screen,"Separation",562,82,156,33,Ink).transform,"Metres",0,0,156,33,17,Paper);
            separation.alignment = TextAnchor.MiddleCenter;
            for(int p=0;p<2;p++)
            {
                var number = damageNumbers[p] = Label(screen,"Damage "+Id(p),0,0,85,46,30,Paper,"",true);
                number.rectTransform.pivot = new Vector2(.5f,.5f);
                number.alignment = TextAnchor.MiddleCenter;
                var outline = number.gameObject.AddComponent<Outline>();
                outline.effectColor = Hex("#763829");
                outline.effectDistance = new Vector2(2,-2);
                if (!root.Local && p != root.MySeat) continue;
                int player=p;
                float width = root.Local ? 596 : 1216;
                var card = Box(screen,"Strategy "+Id(p),root.Local?32+620*p:32,590,width,104,Ink).transform;
                Label(card,"Title",20,10,width-216,25,15,Sage,Pet(p)+"  /  현재 전략");
                current[p] = Label(card,"Sentence",20,35,width-222,62,20,Paper,"",true);
                edit[p] = ButtonAt(card,"기회 사용",width-188,24,166,56,()=>root.Send(player,"edit"));
                edit[p].targetGraphic.color = Hex("#557760");
            }
        }

        void StrategyScreen()
        {
            var s = root.State;
            bool initial = s.phase == Phase.InitialInput;
            var band = Box(screen,"Phase",32,122,1216,77,Paper).transform;
            Label(band,"Heading",22,5,1180,39,25,Ink,initial?"첫 전략을 입력하세요":"전투 일시정지  ·  "+Clock(s.combatTick),true);
            Label(band,"Instruction",22,43,1180,29,16,Muted,initial?"최초 입력은 무료입니다. 각자 문장을 해석하고 확정하면 전투가 시작됩니다.":
                Pet(s.requester)+"가 기회를 사용했습니다. 두 명이 확정하면 현재 위치와 체력에서 재개합니다.");
            for (int p=0;p<2;p++)
            {
                if (!root.Local && p != root.MySeat) continue;
                int player = p;
                var panel = panels[p] = new Panel();
                var f = s.seats[p];
                var card = Box(screen,"Editor "+Id(p),root.Local?32+620*p:342,215,596,476,p==0?Honey:Lilac).transform;
                Label(card,"Player",22,13,330,37,22,Ink,Pet(p)+"  /  "+Owner(p),true);
                panel.chances = Label(card,"Chances",376,13,198,37,16,Ink,$"남은 기회  {f.chances} / 2");
                panel.chances.alignment = TextAnchor.MiddleRight;
                Label(card,"Input label",22,60,545,27,16,Muted,initial ?
                    "내 자연어 전략   ·   예: 3m 간격으로 왼쪽으로 돌아" : "내 자연어 전략");
                if (!initial) panel.keep = ButtonAt(card,"기존 전략 사용",395,53,179,34,() => {
                    var seat = root.State.seats[player];
                    int rev = Math.Max(sent[player],seat.revision)+1;
                    sent[player] = rev;
                    panel.field.text = seat.active;
                    root.Send(player,"keep",rev);
                });
                panel.field = Field(card,"Sentence",22,92,552,48,f.text,300);
                var hint = Label(panel.field.transform,"Placeholder",12,2,528,44,17,Muted,"예: 붙어서 공격해");
                panel.field.placeholder = hint;
                panel.interpret = ButtonAt(card,"해석하기",22,151,552,41,() => {
                    int rev = Math.Max(sent[player],root.State.seats[player].revision)+1;
                    sent[player]=rev;
                    root.Send(player,"interpret",rev,panel.field.text.Trim());
                });
                Label(card,"Preview label",22,202,552,27,16,Muted,"해석 결과  ·  단계 전환과 행동 우선순위");
                var scroll = Box(card,"Rules",22,234,552,143,Paper);
                scroll.gameObject.AddComponent<RectMask2D>();
                panel.preview = Label(scroll.transform,"Preview",12,4,523,135,17,Ink);
                panel.preview.alignment = TextAnchor.UpperLeft;
                var sr = scroll.gameObject.AddComponent<ScrollRect>();
                sr.viewport = scroll.rectTransform;
                sr.content = panel.preview.rectTransform;
                sr.horizontal = false;
                sr.movementType = ScrollRect.MovementType.Clamped;
                sr.scrollSensitivity = 27;
                panel.confirm = ButtonAt(card,"검증된 전략 확정",22,389,552,48,()=>root.Send(player,"confirm",root.State.seats[player].revision));
                panel.title = Label(card,"Peer",22,440,552,30,16,Muted);
            }
        }

        void UpdatePanel(int p,Seat f,Seat other)
        {
            var ui = panels[p];
            bool same = ui.field.text.Trim() == f.text;
            bool awaiting = sent[p] > f.revision;
            ui.field.interactable = !f.ready;
            if (ui.keep) ui.keep.interactable = !f.ready && !awaiting;
            ui.interpret.interactable = !f.ready && !awaiting && (!same || !f.pending) && !string.IsNullOrWhiteSpace(ui.field.text);
            ui.confirm.interactable = !f.ready && same && !awaiting && f.valid && !f.pending;
            string preview = awaiting || (same && f.pending) ? "문장을 해석하고 있습니다…" :
                !same ? "해석하기를 눌러 새 문장의 행동을 확인하세요." :
                f.error != "" ? f.error : f.preview != "" ? f.preview : "검증된 행동이 여기에 표시됩니다.";
            if (ui.preview.text != preview)
            {
                ui.preview.text = preview;
                var rt = ui.preview.rectTransform;
                rt.sizeDelta = new Vector2(523,Mathf.Max(135,ui.preview.preferredHeight+8));
                rt.anchoredPosition = new Vector2(12,-4);
            }
            Caption(ui.confirm,f.ready?"확정 완료  ·  상대 확정 대기 중":"검증된 전략 확정");
            ui.title.text = other.ready ? "상대가 전략을 확정했습니다." : "상대가 전략을 작성하고 있습니다.";
        }

        void ResultScreen()
        {
            var s = root.State;
            var card = Box(screen,"Result",320,198,640,334,Paper).transform;
            Label(card,"Caption",25,18,590,35,16,Muted,"경기 결과   /   "+Clock(s.combatTick));
            result = Label(card,"Result",25,55,590,60,32,Ink,s.result,true);
            Label(card,"HP",25,126,590,40,19,Ink,$"강아지  HP {s.seats[0].hp} / {s.seats[0].maxHp}       고양이  HP {s.seats[1].hp} / {s.seats[1].maxHp}");
            comparison = Label(card,"Observation",25,178,590,62,19,Muted,s.seats[1].comparison == "" ? "다음 경기에서 다른 작전을 시험해 보세요." : "고양이 관찰    "+s.seats[1].comparison);
            ButtonAt(card,"새 전략으로 다시 경기",25,258,590,51,()=>root.Send(root.Local?0:root.MySeat,"restart"));
        }
    }
}
