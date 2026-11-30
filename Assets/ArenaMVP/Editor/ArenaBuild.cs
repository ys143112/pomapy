using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;

public static class ArenaBuild
{
    public const string Scene = "Assets/ArenaMVP/Scenes/Arena_MVP.unity";

    [MenuItem("Pomapy/Build Windows Client")]
    public static void Client() => Build(false);
    [MenuItem("Pomapy/Build Windows Dedicated Server")]
    public static void Server() => Build(true);

    static void Build(bool server)
    {

        string dir = Environment.GetEnvironmentVariable("POMAPY_BUILD_DIR") ?? "Builds";
        var options = new BuildPlayerOptions {
            scenes = new[] { Scene },
            target = BuildTarget.StandaloneWindows64,
            subtarget = (int)(server ? StandaloneBuildSubtarget.Server : StandaloneBuildSubtarget.Player),
            locationPathName = Path.Combine(dir, server ? "Server/PomapyServer.exe" : "Client/Pomapy.exe")
        };
        var report = BuildPipeline.BuildPlayer(options);
        if (report.summary.result != BuildResult.Succeeded)
            throw new Exception("Build failed: " + report.summary.result);
    }
}

