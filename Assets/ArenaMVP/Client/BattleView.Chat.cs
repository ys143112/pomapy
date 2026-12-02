using System;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    public sealed partial class BattleView
    {
        ScrollRect chatScroll;
        Text chatHistory, chatHint;
        InputField chatInput;
        string chatMatch;
        int chatLastSequence;
        double chatNextSend;

        void ClearChatView()
        {
            chatScroll = null;
            chatHistory = chatHint = null;
            chatInput = null;
        }

        void BuildChat(float x, float y, bool canSend, int player)
        {
            const float width = 294;
            var card = Plate(screen, "Match chat", x, y, width, canSend ? 206 : 152);
            Label(card, "Heading", 12, 4, width - 24, 26, 17, Paper, "경기 채팅", true);
            chatScroll = ScrollText(card, "Messages", 12, 34, width - 24, 104, 15, out chatHistory);
            chatLastSequence = -1;
            if (!canSend) return;

            chatInput = Field(card, "Message input", 12, 145, width - 24, 32, "", MatchController.ChatMaxLength);
            chatInput.textComponent.fontSize = 15;
            var placeholder = Label(chatInput.transform, "Placeholder", 12, 0, width - 48, 32, 15, Muted, "메시지 입력 후 Enter");
            chatInput.placeholder = placeholder;
            chatInput.ForceLabelUpdate();
            chatInput.onSubmit.AddListener(_ => SendChat(player));
            chatHint = Label(card, "Input limits", 12, 180, 270, 21, 13, Mist);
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
                var display = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) display.AppendLine();
                    var line = lines[i];
                    display.Append(Id(line.player)).Append("  ").Append(line.text);
                }
                bool followLatest = chatLastSequence <= 0 || chatScroll.verticalNormalizedPosition <= .05f
                    || chatScroll.content.rect.height <= chatScroll.viewport.rect.height;
                FillScroll(chatScroll, chatHistory, count == 0 ? "아직 대화가 없습니다." : display.ToString(), resetPosition: false);
                if (followLatest)
                {
                    chatScroll.StopMovement();
                    chatScroll.verticalNormalizedPosition = 0;
                }
                chatLastSequence = sequence;
            }

            if (!chatInput) return;
            bool coolingDown = Time.realtimeSinceStartupAsDouble < chatNextSend;
            string hint = coolingDown ? "1초 간격으로 보낼 수 있습니다." :
                $"{chatInput.text.Length}/{MatchController.ChatMaxLength} · Enter 전송";
            if (chatHint.text != hint) chatHint.text = hint;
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
            if (state == null || state.phase is not (Phase.Fighting or Phase.Editing) || state.matchId != chatMatch ||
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
