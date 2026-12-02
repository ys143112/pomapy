using NUnit.Framework;
using Pomapy;

public class ChatTests
{
    static MatchController Match() => new MatchController(new FighterBuild(), new FighterBuild());

    [Test] public void AcceptedLinesAreTrimmedNumberedAndTakenOnce()
    {
        var m = Match();
        Assert.IsTrue(m.Chat(0, "  안녕  ", 0));
        Assert.IsTrue(m.Chat(1, "반가워", 0));
        var lines = m.TakeChat();
        Assert.AreEqual(2, lines.Length);
        Assert.AreEqual((1, 0, "안녕"), (lines[0].seq, lines[0].player, lines[0].text));
        Assert.AreEqual((2, 1, "반가워"), (lines[1].seq, lines[1].player, lines[1].text));
        Assert.AreEqual(0, m.TakeChat().Length);
    }

    [TestCase(null)]
    [TestCase("   ")]
    [TestCase("줄\n바꿈")]
    public void EmptyOrControlTextIsRejected(string text) => Assert.IsFalse(Match().Chat(0, text, 0));

    [Test] public void LengthLimitIsInclusive()
    {
        var m = Match();
        Assert.IsTrue(m.Chat(0, new string('가', MatchController.ChatMaxLength), 0));
        Assert.IsFalse(m.Chat(1, new string('가', MatchController.ChatMaxLength + 1), 0));
    }

    [TestCase(-1)]
    [TestCase(2)]
    public void UnknownSeatIsRejected(int seat) => Assert.IsFalse(Match().Chat(seat, "안녕", 0));

    [Test] public void EachSeatWaitsOneSecondBetweenLines()
    {
        var m = Match();
        Assert.IsTrue(m.Chat(0, "1", 10));
        Assert.IsFalse(m.Chat(0, "2", 10.9));
        Assert.IsTrue(m.Chat(1, "상대는 따로 센다", 10.9));
        Assert.IsTrue(m.Chat(0, "3", 11));
        Assert.AreEqual(3, m.TakeChat().Length);
    }

    [Test] public void NewMatchRestartsNumberingAndDropsUnsentLines()
    {
        var m = Match();
        m.Chat(0, "이전 경기", 0);
        m.Reset();
        Assert.AreEqual(0, m.TakeChat().Length);
        Assert.IsTrue(m.Chat(0, "새 경기", 0));
        Assert.AreEqual(1, m.TakeChat()[0].seq);
    }

    [Test] public void ChatLeavesStrategyChancesAndClockAlone()
    {
        var m = Match();
        var s = m.State;
        var before = (s.phase, s.phaseId, s.combatTick, s.seats[0].chances, s.seats[0].revision, s.seats[0].interprets, s.seats[0].text);
        m.Chat(0, "붙어서 공격해", 0);
        Assert.AreEqual(before, (s.phase, s.phaseId, s.combatTick, s.seats[0].chances, s.seats[0].revision, s.seats[0].interprets, s.seats[0].text));
        Assert.IsFalse(s.seats[0].pending, "채팅이 작전 해석을 시작하면 안 됨");
    }

    [Test] public void LogKeepsOnlyTheCurrentMatchInOrder()
    {
        var log = new ChatLog();
        log.Add("a", new[] { new ChatLine { seq = 1, text = "1" }, new ChatLine { seq = 2, text = "2" } });
        log.Add("a", new[] { new ChatLine { seq = 2, text = "중복" } });
        log.Add("a", null);
        Assert.AreEqual(2, log.Lines.Count);
        log.Add("b", null);
        Assert.AreEqual(0, log.Lines.Count);
    }
}
