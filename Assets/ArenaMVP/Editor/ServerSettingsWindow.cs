using System.Collections.Generic;
using System.IO;
using Pomapy;
using UnityEditor;
using UnityEngine;

// Enter the model key for editor Play without touching Windows environment variables.
// Saved to UserSettings/PomapyServer.json, which git ignores and builds never include.
public sealed class ServerSettingsWindow : EditorWindow
{
    static readonly (string name, string label, bool secret)[] Fields =
    {
        ("GEMINI_API_KEY", "Gemini API 키", true),
        ("POMAPY_MODEL", "모델 ID (비우면 기본값)", false)
    };
    Dictionary<string,string> values;
    bool reveal;

    [MenuItem("Pomapy/Server Settings")]
    static void Open() => GetWindow<ServerSettingsWindow>("Server Settings");

    void OnEnable() => values = ServerSettings.ReadFile();

    void OnGUI()
    {
        EditorGUILayout.HelpBox("에디터 Play에서 서버가 쓰는 값입니다. 저장 위치는 UserSettings/PomapyServer.json이며 Git과 빌드에 포함되지 않습니다. 파일 값이 환경 변수보다 우선합니다.", MessageType.Info);
        foreach (var (name, label, secret) in Fields)
        {
            values.TryGetValue(name, out var current);
            var next = secret && !reveal ? EditorGUILayout.PasswordField(label, current ?? "") : EditorGUILayout.TextField(label, current ?? "");
            values[name] = next;
            EditorGUILayout.LabelField(" ", "지금 사용: " + Describe(name), EditorStyles.miniLabel);
        }
        reveal = EditorGUILayout.Toggle("키 보이기", reveal);
        EditorGUILayout.LabelField("현재 모델", GeminiClient.Model);
        bool trace = values.TryGetValue(ServerSettings.StrategyTraceKey, out var traceSetting)
            ? bool.TryParse(traceSetting, out bool enabled) && enabled : ServerSettings.StrategyTraceEnabled;
        values[ServerSettings.StrategyTraceKey] = EditorGUILayout.Toggle("작전 해석 상세 로그", trace).ToString();
        EditorGUILayout.HelpBox("켜고 저장하면 다음 해석부터 입력 문장과 모델 응답을 서버에 기록합니다.", MessageType.Info);
        using (new EditorGUI.DisabledScope(!Directory.Exists(ServerSettings.StrategyTraceDirectory)))
        {
            if (GUILayout.Button("작전 해석 로그 폴더 열기")) EditorUtility.RevealInFinder(ServerSettings.StrategyTraceDirectory);
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("저장"))
            {
                var keep = new Dictionary<string,string>();
                foreach (var pair in values) if (!string.IsNullOrWhiteSpace(pair.Value)) keep[pair.Key] = pair.Value.Trim();
                ServerSettings.WriteFile(keep);
                values = ServerSettings.ReadFile();
                ShowNotification(new GUIContent("저장했습니다"));
            }
            if (GUILayout.Button("다시 읽기")) values = ServerSettings.ReadFile();
        }
    }

    static string Describe(string name) => ServerSettings.Where(name) switch {
        ServerSettings.Source.File => "설정 파일",
        ServerSettings.Source.Environment => "환경 변수",
        _ => "없음"
    };
}
