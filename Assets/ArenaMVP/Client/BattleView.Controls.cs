using System;
using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed partial class BattleView
    {
        static readonly Color Ink = Hex("#132D2A"), Pine = Hex("#183632"), Deep = Hex("#102824"),
            Slate = Hex("#35544C"), Rim = Hex("#557267"), Paper = Hex("#FBF3DB"),
            Gold = Hex("#FFCA70"), Mint = Hex("#98E0CE"), Mist = Hex("#C1D3C6"), Muted = Hex("#53675D");

        static Color Hex(string value) { ColorUtility.TryParseHtmlString(value, out var c); return c; }
        static Color SeatColor(int p) => p == 0 ? Gold : Mint;

        // Also used by the editor camera when it lays out the portrait sheet.
        public static int PortraitIndex(string id) => id switch
        {
            "cat" => 0, "chicken" => 1, "llama" => 2, "pig" => 3, "cow" => 4, "elephant" => 5, _ => -1
        };

        static int AbilityIndex(SkillBuild skill) => skill switch
        {
            SkillBuild.Basic => 0, SkillBuild.Flame => 1, SkillBuild.Tide => 2, SkillBuild.Lightning => 3,
            SkillBuild.Pyromancer => 4, SkillBuild.FireField => 5, SkillBuild.Frost => 6,
            SkillBuild.Grove => 7, SkillBuild.Knight => 8, _ => -1
        };

        RawImage Artwork(Transform parent, string title, float x, float y, float w, float h, Texture2D sheet,
            int cols = 1, int rows = 1, int index = 0)
        {
            var image = Rect(parent,title,x,y,w,h).gameObject.AddComponent<RawImage>();
            image.texture = sheet;
            image.raycastTarget = false;
            SetTile(image,cols,rows,index);
            return image;
        }

        // Sheet cells follow reading order. Unity texture coordinates start at the bottom left.
        static void SetTile(RawImage image, int cols, int rows, int index)
        {
            var texture = image.texture;
            image.enabled = texture && index >= 0;
            if (!image.enabled) return;
            float w = 1f/cols, h = 1f/rows;
            float cx = (index%cols + .5f)*w, cy = 1 - (index/cols + .5f)*h;
            var size = image.rectTransform.sizeDelta;
            float aspect = size.x/size.y;
            float nativeAspect = texture.width*w/(texture.height*h);
            if (aspect < nativeAspect) w *= aspect/nativeAspect;
            else h *= nativeAspect/aspect;
            float u = Mathf.Min(w*.01f,1f/texture.width), v = Mathf.Min(h*.01f,1f/texture.height);
            var uv = new Rect(cx-w/2+u,cy-h/2+v,w-2*u,h-2*v);
            if (uv != image.uvRect) image.uvRect = uv;
        }

        Transform Plate(Transform parent,string name,float x,float y,float w,float h)
        {
            var frame = Box(parent,name,x,y,w,h,Rim);
            var shadow = frame.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(.015f,.055f,.045f,.46f);
            shadow.effectDistance = new Vector2(0,-4);
            Box(frame.transform,"Panel",1,1,w-2,h-2,Pine);
            return frame.transform;
        }

        void Icon(Transform parent, Symbol symbol, float x, float y, float size, Color tint)
        {
            var icon = Rect(parent,symbol.ToString(),x,y,size,size).gameObject.AddComponent<ArenaGlyph>();
            icon.symbol = symbol;
            icon.color = tint;
            icon.raycastTarget = false;
        }

        Button ActionButton(Transform parent,string name,string label,float x,float y,float w,float h,
            Symbol symbol, Action click,bool primary = false)
        {
            Color face = primary ? Gold : Slate, ink = primary ? Ink : Paper;
            var bg = Box(parent,name,x,y,w,h,face);
            var button = BindButton(bg,click);
            Icon(bg.transform,symbol,12,(h-20)/2,20,ink);
            var caption = Label(bg.transform,"Label",36,0,w-44,h,h >= 40 ? 17 : 15,ink,label,true);
            caption.alignment = TextAnchor.MiddleCenter;
            return button;
        }

        static Button BindButton(Image bg, Action click)
        {
            var b = bg.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            bg.raycastTarget = true;
            var colors = b.colors;
            colors.normalColor = new Color(.88f,.92f,.89f);
            colors.highlightedColor = Color.white;
            colors.selectedColor = new Color(1f,1f,.84f);
            colors.pressedColor = new Color(.72f,.81f,.76f);
            colors.disabledColor = new Color(.64f,.67f,.63f,.90f);
            colors.fadeDuration = .08f;
            b.colors = colors;
            b.onClick.AddListener(() => click());
            return b;
        }

        InputField Field(Transform parent,string name,float x,float y,float w,float h,string value,int max,bool multiline = false)
        {
            var bg = Box(parent,name,x,y,w,h,Paper);
            var text = Label(bg.transform,"Text",12,7,w-24,h-14,18,Ink);
            if (multiline) text.alignment = TextAnchor.UpperLeft;
            var input = multiline ? bg.gameObject.AddComponent<StrategyInputField>() : bg.gameObject.AddComponent<InputField>();
            input.targetGraphic = bg;
            input.textComponent = text;
            input.characterLimit = max;
            input.lineType = multiline ? InputField.LineType.MultiLineSubmit : InputField.LineType.SingleLine;
            input.text = value;
            return input;
        }

        class ChoiceTile
        {
            public Button button;
            public GameObject check;
            public Text caption;

            public void Show(bool chosen, bool locked, Color accent)
            {
                button.targetGraphic.color = chosen ? accent : Slate;
                caption.color = chosen ? Ink : Paper;
                check.SetActive(chosen);
                button.interactable = !locked;
            }
        }

        ChoiceTile Tile(Transform parent,string label,float x,float y,float w,float h,float size,
            Texture2D sheet,int rows,int index,Action click)
        {
            var bg = Box(parent,label,x,y,w,h,Slate);
            var button = BindButton(bg, click);
            Artwork(bg.transform,"Artwork",(w-size)/2,3,size,size,sheet,3,rows,index);
            var caption = Label(bg.transform,"Label",1,size+3,w-2,h-size-4,rows == 2 ? 15 : 13,Paper,label,true);
            caption.alignment = TextAnchor.MiddleCenter;
            var check = Box(bg.transform,"Selected",w-20,3,17,17,Deep);
            check.raycastTarget = false;
            Icon(check.transform,Symbol.Check,2,2,13,Paper);
            return new ChoiceTile { button = button, check = check.gameObject, caption = caption };
        }

        ScrollRect ScrollText(Transform parent,string name,float x,float y,float w,float h,int size,out Text text)
        {
            var viewport = Box(parent,name,x,y,w,h,Deep);
            viewport.gameObject.AddComponent<RectMask2D>();
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport.rectTransform;
            var content = Rect(viewport.transform,"Content",0,0,w,h);
            text = Label(content,"Text",12,6,w-24,h-12,size,Paper);
            text.alignment = TextAnchor.UpperLeft;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 28;
            return scroll;
        }

        static void FillScroll(ScrollRect scroll, Text text, string value, bool resetPosition = true)
        {
            if (text.text == value) return;
            text.text = value;
            float height = Mathf.Max(scroll.viewport.sizeDelta.y, text.preferredHeight + 14);
            scroll.content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,height);
            text.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,height-12);
            if (resetPosition)
            {
                scroll.StopMovement();
                scroll.verticalNormalizedPosition = 1;
            }
        }
    }
}
