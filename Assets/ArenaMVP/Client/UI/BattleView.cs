using System;
using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed partial class BattleView : MonoBehaviour
    {
        public MatchRoot root;
        public Transform[] fighters;
        [SerializeField] Material strikeMaterial;
        [SerializeField] BuildClips buildClips = new BuildClips();
        [SerializeField] BattleEffects battleEffects = new BattleEffects();
        Font font;
        RectTransform shell, screen;
        Text time, status;
        readonly Text[] hp = new Text[2], actions = new Text[2], current = new Text[2];
        readonly Text[] buildStatus = new Text[2], names = new Text[2];
        [SerializeField] RectTransform fighterArtwork;
        [SerializeField] RawImage[] portraits, emblems;
        readonly Image[] bars = new Image[2];
        readonly Image[] healthTrails = new Image[2], cooldownMasks = new Image[2];
        readonly AnimalBattlePose[] poses = new AnimalBattlePose[2];
        readonly RectTransform[] badges = new RectTransform[2];
        readonly Text[] damageNumbers = new Text[2], healNumbers = new Text[2];
        Text separation;
        Camera arenaCamera;
        float finishTime;
        string framedMatch;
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
            public Button recommend, interpret, confirm, keep;
            public ChoiceTile[] builds;
            public Text build;
            public Text preview, title;
            public ScrollRect scroll;
        }

        [SerializeField] Texture2D abilitySheet;
        Texture2D portraitSheet, clearingArt;
        string addressError;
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
            shell = Rect(transform, "HUD", 0, 0, 1280,720);
            shell.anchorMin = shell.anchorMax = new Vector2(.5f,.5f);
            shell.pivot = new Vector2(.5f,.5f);
            shell.anchoredPosition = Vector2.zero;
            portraitSheet = Resources.Load<Texture2D>("PomapyCaptures/Animal Portraits");
            clearingArt = Resources.Load<Texture2D>("PomapyCaptures/Creekside Duel");
            foreach (var portrait in portraits)
            {
                portrait.texture = portraitSheet;
                portrait.enabled = portraitSheet != null;
            }
            fighterArtwork.SetAsLastSibling();
            fighterArtwork.gameObject.SetActive(false);
            for (int p = 0; p < emblems.Length; p++)
            {
                var emblem = emblems[p].rectTransform;
                var mask = cooldownMasks[p] = Rect(emblem,"Cooldown",0,0,emblem.sizeDelta.x,emblem.sizeDelta.y)
                    .gameObject.AddComponent<Image>();
                mask.sprite = rounded;
                mask.color = new Color(.02f,.07f,.06f,.73f);
                mask.type = Image.Type.Filled;
                mask.fillMethod = Image.FillMethod.Radial360;
                mask.fillOrigin = (int)Image.Origin360.Top;
                mask.fillAmount = 0;
                mask.raycastTarget = false;
            }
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

        static void Caption(Button b,string value) { b.GetComponentInChildren<Text>().text = value; }
        string Pet(int p) => root.State.seats[p].animalName;
        static string Id(int p) => p == 0 ? "A" : "B";
        string Owner(int p) => root.Local ? "플레이어 " + Id(p) : (p == root.MySeat ? "나" : "상대");
        static string Clock(int tick) => TimeSpan.FromSeconds(tick / (double)MatchController.Hz).ToString(@"mm\:ss");

        void LateUpdate()
        {
            var s = root.State;
            string key = s == null ? "join" : s.matchId + "/" + s.phase + "/" + s.phaseId + "/" + root.Connected;
            if (key != layout)
            {
                layout = key;
                fighterArtwork.gameObject.SetActive(s != null);
                if (screen) { screen.gameObject.SetActive(false); Destroy(screen.gameObject); }
                screen = Rect(shell,"Screen",0,0,1280,720);
                Array.Clear(panels,0,2);
                Array.Clear(loadouts,0,2);
                addressError = null;
                Array.Clear(edit,0,2);
                Array.Clear(sent,0,2);
                Array.Clear(badges,0,2);
                ClearChatView();
                if (s == null) JoinScreen();
                else
                {
                    Header();
                    if (root.Connected < 2) WaitingScreen();
                    else if (s.phase == Phase.AnimalSelection) AnimalScreen();
                    else if (s.phase == Phase.Fighting) FightScreen();
                    else if (s.phase == Phase.Finished)
                    {
                        finishTime = Time.unscaledTime;
                        DamageLabels();
                        ResultScreen();
                    }
                    else StrategyScreen();
                    if (root.Connected == 2 && (s.phase == Phase.AnimalSelection || s.phase == Phase.Fighting || s.phase == Phase.Finished))
                        FighterBadges();
                }
            }
            if (s == null)
            {
                battleEffects.Clear();
                for (int p = 0; p < poses.Length; p++)
                {
                    poses[p]?.Remove();
                    poses[p] = null;
                }
                status.text = addressError ?? root.Status;
                connect.interactable = !root.Connecting;
                return;
            }
            time.text = s.phase == Phase.AnimalSelection ? "출전 준비" :
                Clock(s.combatTick) + " / " + Clock(MatchController.Limit);
            RefreshChat(s);
            FrameArena(s);
            float finishTicks = s.phase == Phase.Finished ? (Time.unscaledTime - finishTime) * MatchController.Hz : 0;
            battleEffects.Show(s, finishTicks, fighters[0].parent);
            float endingTicks = Mathf.Min(28, finishTicks);
            if (s.phase == Phase.Fighting && separation)
            {
                var a = s.seats[0];
                var b = s.seats[1];
                float distance = Vector2.Distance(new Vector2(a.x,a.z), new Vector2(b.x,b.z));
                separation.text = $"현재 거리  {Metres(distance)}";
            }
            for (int p=0;p<2;p++)
            {
                var f = s.seats[p];
                names[p].text = Pet(p) + "   ·   " + Owner(p);
                hp[p].text = $"{f.hp} / {f.maxHp}";
                SetTile(portraits[p], 3, 2, PortraitIndex(f.animalId));
                SetTile(emblems[p], 3, 3, AbilityIndex(f.skill));
                buildStatus[p].text = SkillBuilds.Name(f.skill) + "   " + SkillBuilds.Status(f, s.combatTick);
                float barWidth = 300f*Mathf.Clamp01(f.hp/(float)Mathf.Max(1,f.maxHp));
                bars[p].rectTransform.sizeDelta = new Vector2(barWidth,9);
                var trail = healthTrails[p].rectTransform;
                float trailWidth = s.phase == Phase.Fighting ? Mathf.Max(barWidth,trail.sizeDelta.x - 100f*Time.unscaledDeltaTime) : barWidth;
                trail.sizeDelta = new Vector2(trailWidth,9);
                int cooldown = SkillBuilds.Cooldown(f.skill);
                cooldownMasks[p].fillAmount = cooldown > 0 ? Mathf.Clamp01((f.job.nextCast-s.combatTick)/(float)cooldown) : 0;
                var target = new Vector3(f.x,0,f.z);
                fighters[p].position = s.phase == Phase.Fighting ? Vector3.MoveTowards(fighters[p].position,target,Time.unscaledDeltaTime*8) : target;
                if (poses[p]?.AnimalId != f.animalId)
                {
                    poses[p]?.Remove();
                    var animal = Array.Find(root.animals, item => item.animalId == f.animalId);
                    poses[p] = new AnimalBattlePose(fighters[p].Find("Visual"), animal, strikeMaterial, buildClips);
                }
                poses[p].Show(f, s.seats[1-p], s.combatTick, endingTicks, s.phase == Phase.Finished, p);
                if (badges[p])
                {
                    var foot = arenaCamera.WorldToScreenPoint(fighters[p].position + Vector3.back * .64f);
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(screen, foot, null, out var point);
                    badges[p].anchoredPosition = point;
                }
                if (s.phase == Phase.AnimalSelection)
                {
                    actions[p].text = f.ready ? "출전 준비 완료" : "동물과 빌드 선택 중";
                    if (loadouts[p] != null) RefreshLoadout(p, f);
                }
                else if (s.phase == Phase.InitialInput || s.phase == Phase.Editing)
                    actions[p].text = f.ready ? "작전 확정" : f.pending ? "작전 해석 중" : "작전 작성 중";
                else if (s.phase == Phase.Finished)
                    actions[p].text = $"스킬 발동 {f.skillUses}회";
                ShowDamage(p, s, endingTicks);
                if (root.Connected < 2) continue;
                if (s.phase == Phase.Fighting)
                {
                    string hit = f.recentUntil > s.combatTick ? "   ·   적중!" : "";
                    string stage = string.IsNullOrEmpty(f.stage) ? $"규칙 {f.rule}" : f.stage;
                    string motion = f.job.castUntil > s.combatTick ? SkillBuilds.ActionLabel(f.skill) :
                        f.windupUntil >= s.combatTick ? "공격 예고 중" :
                        (s.combatTick - f.lastMiss <= 12 ? "빗나감" : f.action);
                    actions[p].text = motion + hit + "   ·   " + stage;
                    if (edit[p])
                    {
                        string order = f.active + (string.IsNullOrEmpty(f.stageReason) ? "" : "\n" + f.stageReason + " → " + f.stage);
                        if (f.selected != f.action) order += "\n" + f.selected + " → " + f.action;
                        FillScroll(combatStrategy[p],current[p],order,resetPosition:false);
                        Caption(edit[p], f.chances == 0 ? "기회 소진" : $"작전 변경  {f.chances}/2");
                        edit[p].interactable = f.chances > 0;
                    }
                }
                if (panels[p] != null) UpdatePanel(p,f,s.seats[1-p]);
            }
        }

        void OnDestroy()
        {
            foreach (var pose in poses) pose?.Remove();
            if (rounded)
            {
                Destroy(rounded.texture);
                Destroy(rounded);
            }
        }

        void FrameArena(MatchState state)
        {
            var a = state.seats[0];
            var b = state.seats[1];
            var focus = new Vector3((a.x+b.x)*.5f, .32f, (a.z+b.z)*.5f);
            bool overview = state.phase == Phase.AnimalSelection || state.phase == Phase.InitialInput;
            if (state.phase == Phase.AnimalSelection) focus.z -= 3.8f;
            else if (overview) focus.z += .65f;
            var rotation = Quaternion.Euler(47, 0, 0);
            var position = focus - rotation * Vector3.forward * 12f;
            float halfWidth = Mathf.Abs(a.x-b.x)*.5f + 1.15f;
            float halfHeight = Mathf.Abs(a.z-b.z)*.5f * Mathf.Sin(47*Mathf.Deg2Rad) + 1.1f;
            float size = Mathf.Max(overview ? 5.65f : 3.05f, halfWidth / arenaCamera.aspect, halfHeight / .62f);
            bool snap = framedMatch != state.matchId;
            if (!snap && state.phase == Phase.Editing) return;
            float blend = snap ? 1f : 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime);
            arenaCamera.transform.SetPositionAndRotation(Vector3.Lerp(arenaCamera.transform.position, position, blend), rotation);
            arenaCamera.orthographicSize = Mathf.Lerp(arenaCamera.orthographicSize, size, blend);
            framedMatch = state.matchId;
        }

        void ShowDamage(int p, MatchState state, float endingTicks)
        {
            if ((state.phase != Phase.Fighting && state.phase != Phase.Finished) || !damageNumbers[p]) return;
            var me = state.seats[p];
            float now = state.combatTick + endingTicks;
            var anchor = fighters[p].position + Vector3.up * 1.12f;
            FloatNumber(damageNumbers[p], anchor, me.lastImpactTick, now, me.lastDamageTaken, false);
            FloatNumber(healNumbers[p], anchor + Vector3.up * .42f, me.job.healTick, now, me.lastHeal, true);
        }

        void FloatNumber(Text number, Vector3 anchor, int eventTick, float now, int amount, bool healing)
        {
            float impact = Mathf.Clamp01((now - eventTick) / 28f);
            number.enabled = eventTick >= 0 && impact < 1 && amount > 0;
            if (!number.enabled) return;
            number.text = (healing ? "+" : "−") + amount;
            Color color = healing ? new Color(.61f,1,.59f) : new Color(1,.97f,.88f);
            color.a = Mathf.Clamp01((1-impact)*4);
            number.color = color;
            var world = anchor + Vector3.up * (.55f*impact);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(screen, arenaCamera.WorldToScreenPoint(world), null, out var local);
            number.rectTransform.anchoredPosition = local;
        }

        void FighterBadges()
        {
            for (int p = 0; p < 2; p++)
            {
                var badge = Box(screen, "Seat " + Id(p), 0, 0, 31, 22, SeatColor(p));
                badge.raycastTarget = false;
                badge.transform.SetAsFirstSibling();
                badge.rectTransform.pivot = new Vector2(.5f, 1);
                badges[p] = badge.rectTransform;
                Label(badge.transform, "Player", 0, 0, 31, 22, 15, Ink, Id(p), true).alignment = TextAnchor.MiddleCenter;
            }
        }

        void DamageLabels()
        {
            for(int p=0;p<2;p++)
            {
                damageNumbers[p] = CombatNumber("Damage "+Id(p), Hex("#763829"));
                healNumbers[p] = CombatNumber("Heal "+Id(p), Ink);
            }
        }

        Text CombatNumber(string name, Color outlineColor)
        {
            var number = Label(screen,name,0,0,85,46,30,Paper,"",true);
            number.rectTransform.pivot = new Vector2(.5f,.5f);
            number.alignment = TextAnchor.MiddleCenter;
            var outline = number.gameObject.AddComponent<Outline>();
            outline.effectColor = outlineColor;
            outline.effectDistance = new Vector2(2,-2);
            return number;
        }

    }
}
