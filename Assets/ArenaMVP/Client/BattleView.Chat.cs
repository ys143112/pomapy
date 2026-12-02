using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed partial class BattleView
    {
        ScrollRect chatScroll;
        Text chatHistory;
        InputField chatInput;
        string chatMatch;
        int chatLastSequence;
        int chatFocusFrame = -1;
        double chatNextSend;

        void OnEnable() => InputSystem.onAfterUpdate += FocusChatOnEnter;

        void OnDisable() => InputSystem.onAfterUpdate -= FocusChatOnEnter;

        void FocusChatOnEnter()
        {
            if (InputState.currentUpdateType != InputUpdateType.Dynamic || !chatInput || !chatInput.isActiveAndEnabled ||
                chatInput.isFocused || root.State?.phase != Phase.Fighting || root.Connected != 2) return;

            var keyboard = Keyboard.current;
            var eventSystem = EventSystem.current;
            if (keyboard == null || !eventSystem ||
                (!keyboard.enterKey.wasPressedThisFrame && !keyboard.numpadEnterKey.wasPressedThisFrame)) return;

            // Claim keyboard focus before the UI module submits the previously selected button.
            chatFocusFrame = Time.frameCount;
            eventSystem.SetSelectedGameObject(chatInput.gameObject);
            chatInput.ActivateInputField();
        }

        void ClearChatView()
        {
            chatScroll = null;
            chatHistory = null;
            chatInput = null;
        }

        void BuildChat(float x, float y, bool canSend, int player)
        {
            const float width = 294;
            const float inset = 8;
            const float historyHeight = 104;
            const float inputHeight = 32;
            float height = historyHeight + 2 * inset + (canSend ? inputHeight + inset : 0);
            var card = Box(screen, "Match chat", x, y, width, height, new Color(.18f, .18f, .18f, .62f));
            card.raycastTarget = false;
            chatScroll = ScrollText(card.transform, "Messages", inset, inset, width - 2 * inset, historyHeight, 15, out chatHistory);
            chatScroll.GetComponent<Image>().color = Color.clear;
            chatHistory.color = Color.white;
            chatLastSequence = -1;
            if (!canSend) return;

            chatInput = Field(card.transform, "Message input", inset, historyHeight + 2 * inset,
                width - 2 * inset, inputHeight, "", MatchController.ChatMaxLength);
            chatInput.targetGraphic.color = new Color(.45f, .45f, .45f, .55f);
            chatInput.textComponent.fontSize = 15;
            chatInput.textComponent.color = Color.white;
            var placeholder = Label(chatInput.transform, "Placeholder", 12, 0, width - 2 * inset - 24,
                inputHeight, 15, new Color(1, 1, 1, .72f), "메시지 입력 후 Enter");
            chatInput.placeholder = placeholder;
            chatInput.ForceLabelUpdate();
            chatInput.onSubmit.AddListener(_ => SendChat(player));
        }

        void RefreshChat(MatchState state)
        {
            if (chatMatch != state.matchId)
            {
                chatMatch = state.matchId;
                chatNextSend = 0;
                chatLastSequence = -1;
            }
            if (!chatHistory) return;

            var lines = root.Chat?.Lines;
            int count = lines?.Count ?? 0;
            int sequence = count == 0 ? 0 : lines[count - 1].seq;
            if (sequence != chatLastSequence)
            {
                chatScroll.transform.parent.gameObject.SetActive(chatInput || count > 0);
                var display = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) display.AppendLine();
                    var line = lines[i];
                    display.Append(Id(line.player)).Append("  ").Append(line.text);
                }
                bool followLatest = chatLastSequence <= 0 || chatScroll.verticalNormalizedPosition <= .05f
                    || chatScroll.content.rect.height <= chatScroll.viewport.rect.height;
                FillScroll(chatScroll, chatHistory, display.ToString(), resetPosition: false);
                if (followLatest)
                {
                    chatScroll.StopMovement();
                    chatScroll.verticalNormalizedPosition = 0;
                }
                chatLastSequence = sequence;
            }
        }

        static bool ChatMessageAllowed(string text)
        {
            if (text.Length == 0 || text.Length > MatchController.ChatMaxLength) return false;
            foreach (char character in text)
                if (char.IsControl(character)) return false;
            return true;
        }

        void SendChat(int player)
        {
            var state = root.State;
            if (Time.frameCount == chatFocusFrame || state == null ||
                state.phase is not (Phase.Fighting or Phase.Editing) || state.matchId != chatMatch ||
                root.Connected != 2 || root.MySeat != player || !chatInput) return;
            var message = chatInput.text.Trim();
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < chatNextSend || !ChatMessageAllowed(message)) return;

            root.Send(player, "chat", text: message);
            chatInput.text = "";
            chatNextSend = now + MatchController.ChatInterval;
        }
    }
}
