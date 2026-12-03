using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Pomapy
{
    // Server-only settings such as model API keys. This assembly is excluded from client builds, so keys never ship to players.
    // A value in the settings file wins over the environment variable of the same name; empty values count as unset.
    //   Editor:           <project>/UserSettings/PomapyServer.json (git-ignored), edited in Pomapy → Server Settings
    //   Dedicated server: -serverSettings <path>, else pomapy-server.json next to the server exe
    public static class ServerSettings
    {
        public const string FileName = "pomapy-server.json";
        public const string StrategyTraceKey = "POMAPY_STRATEGY_TRACE";
        public static string StrategyTraceDirectory => Path.Combine(Application.persistentDataPath, "StrategyTrace");
        public static bool StrategyTraceEnabled => bool.TryParse(Get(StrategyTraceKey), out bool enabled) && enabled;

        public static string FilePath
        {
            get
            {
#if UNITY_EDITOR
                return Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserSettings", "PomapyServer.json");
#else
                string[] args = System.Environment.GetCommandLineArgs();
                int i = Array.IndexOf(args, "-serverSettings");
                if (i >= 0 && i + 1 < args.Length) return args[i + 1];
                return Path.Combine(Path.GetDirectoryName(Application.dataPath), FileName);
#endif
            }
        }

        // Read on every call so a key edited while the server or editor runs applies to the next request.
        public static string Get(string name) => Resolve(name, ReadFile(), FromEnvironment);

        public enum Source { None, File, Environment }

        public static Source Where(string name)
        {
            var file = ReadFile();
            if (file.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)) return Source.File;
            return string.IsNullOrWhiteSpace(FromEnvironment(name)) ? Source.None : Source.Environment;
        }

        public static string Resolve(string name, IReadOnlyDictionary<string,string> file, Func<string,string> environment)
        {
            if (file != null && file.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)) return value.Trim();
            var fromEnvironment = environment(name);
            return string.IsNullOrWhiteSpace(fromEnvironment) ? null : fromEnvironment.Trim();
        }

        public static Dictionary<string,string> Parse(string json)
        {
            try { return JsonConvert.DeserializeObject<Dictionary<string,string>>(json ?? "") ?? new Dictionary<string,string>(); }
            catch (JsonException) { return null; }
        }

        public static Dictionary<string,string> ReadFile()
        {
            string path = FilePath;
            if (!File.Exists(path)) return new Dictionary<string,string>();
            var values = Parse(File.ReadAllText(path));
            // Name the file, never its contents: it holds secrets.
            if (values == null) Debug.LogWarning("서버 설정 파일 형식이 잘못되어 무시합니다: " + path);
            return values ?? new Dictionary<string,string>();
        }

        public static void WriteFile(Dictionary<string,string> values)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(values, Formatting.Indented));
        }

        static string FromEnvironment(string name)
        {
            // Hub and the editor can outlive changes to the Windows user environment.
#if UNITY_EDITOR_WIN
            var user = System.Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(user)) return user;
#endif
            return System.Environment.GetEnvironmentVariable(name);
        }
    }
}
