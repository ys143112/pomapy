using System.Collections.Generic;
using NUnit.Framework;
using Pomapy;

public class ServerSettingsTests
{
    static string Env(string name) => name == "GEMINI_API_KEY" ? " env-key " : null;

    [Test] public void FileValueWinsOverEnvironment() =>
        Assert.AreEqual("file-key", ServerSettings.Resolve("GEMINI_API_KEY", new Dictionary<string,string> { ["GEMINI_API_KEY"] = "file-key" }, Env));

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void EmptyFileValueFallsBackToTrimmedEnvironment(string fileValue) =>
        Assert.AreEqual("env-key", ServerSettings.Resolve("GEMINI_API_KEY", new Dictionary<string,string> { ["GEMINI_API_KEY"] = fileValue }, Env));

    [Test] public void MissingEverywhereIsNull() =>
        Assert.IsNull(ServerSettings.Resolve("POMAPY_MODEL", new Dictionary<string,string>(), Env));

    [Test] public void ParseReadsNamesAndRejectsBrokenFiles()
    {
        Assert.AreEqual("abc", ServerSettings.Parse("{\"GEMINI_API_KEY\":\"abc\"}")["GEMINI_API_KEY"]);
        Assert.AreEqual(0, ServerSettings.Parse("").Count);
        Assert.IsNull(ServerSettings.Parse("{not json"));
    }
}
