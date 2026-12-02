using Pomapy;
using UnityEditor;

// Choose how Play runs in this editor: one screen with both seats, or a server plus two Multiplayer Play Mode editors.
// Stored in EditorPrefs so the additional editors (separate processes on this PC) read the same choice.
static class TestModeMenu
{
    const string OneScreen = "Pomapy/테스트 모드/한 화면 · A·B 같이";
    const string TwoScreens = "Pomapy/테스트 모드/두 화면 · 서버 + 추가 에디터 2개";

    static bool TwoScreenOn => EditorPrefs.GetBool(MatchRoot.TwoScreenTestKey, false);

    [MenuItem(OneScreen, priority = 1)]
    static void UseOneScreen() => EditorPrefs.SetBool(MatchRoot.TwoScreenTestKey, false);

    [MenuItem(TwoScreens, priority = 2)]
    static void UseTwoScreens()
    {
        EditorPrefs.SetBool(MatchRoot.TwoScreenTestKey, true);
        EditorUtility.DisplayDialog("두 화면 테스트",
            "처음 한 번만:\nWindow → Play Mode → Scenarios에서 '+'로 시나리오를 만들고, Editor와 추가 Editor 인스턴스 2개를 켠 뒤 그 시나리오를 선택하세요.\n\n" +
            "이후 Play를 누르면\n· 메인 에디터: 서버 · 관전 화면\n· 추가 에디터 1: 플레이어 A\n· 추가 에디터 2: 플레이어 B\n\n" +
            "한 화면 경기와 자동 테스트(PlayMode)를 돌릴 때는 '한 화면'으로 되돌리세요.", "확인");
    }

    [MenuItem(OneScreen, true)]
    static bool CheckOneScreen() { Menu.SetChecked(OneScreen, !TwoScreenOn); return true; }

    [MenuItem(TwoScreens, true)]
    static bool CheckTwoScreens() { Menu.SetChecked(TwoScreens, TwoScreenOn); return true; }
}
