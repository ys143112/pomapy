using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed class StrategyInputField : InputField
    {
        PointerEventData firstClick;
        bool focusAtEnd;

        public override void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && IsInteractable() && !isFocused)
            {
                // The legacy field selects all when focus is activated later in the frame.
                // Apply the original click to the caret after that activation.
                firstClick = new PointerEventData(EventSystem.current)
                {
                    button = eventData.button,
                    position = eventData.position,
                    pointerPressRaycast = eventData.pointerPressRaycast
                };
                focusAtEnd = false;
            }
            base.OnPointerDown(eventData);
        }

        public void FocusAtEnd()
        {
            focusAtEnd = true;
            ActivateInputField();
        }

        protected override void LateUpdate()
        {
            base.LateUpdate();
            if (!isFocused) return;
            if (firstClick != null)
            {
                var click = firstClick;
                firstClick = null;
                base.OnPointerDown(click);
            }
            if (!focusAtEnd) return;
            focusAtEnd = false;
            MoveTextEnd(false);
        }

        public override void OnDeselect(BaseEventData eventData)
        {
            firstClick = null;
            focusAtEnd = false;
            base.OnDeselect(eventData);
        }
    }
}
