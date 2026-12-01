using NUnit.Framework;
using Pomapy;

public class RetryTests
{
    [TestCase(400L)]
    [TestCase(401L)]
    [TestCase(403L)]
    [TestCase(404L)]
    public void ClientErrorsAreNotRetried(long code) =>
        Assert.AreEqual(-1f, StrategyCompiler.RetryDelay(code, null, null, 0));

    [TestCase(0L)]
    [TestCase(429L)]
    [TestCase(500L)]
    [TestCase(503L)]
    public void TransientErrorsBackOff(long code)
    {
        Assert.AreEqual(1f, StrategyCompiler.RetryDelay(code, null, null, 0));
        Assert.AreEqual(2f, StrategyCompiler.RetryDelay(code, null, null, 1));
    }

    [Test]
    public void ServerHintsWin()
    {
        Assert.AreEqual(7f, StrategyCompiler.RetryDelay(429, "7", null, 0));
        const string body = "{\"error\":{\"code\":429,\"details\":[{\"@type\":\"type.googleapis.com/google.rpc.RetryInfo\",\"retryDelay\": \"12.5s\"}]}}";
        Assert.AreEqual(12.5f, StrategyCompiler.RetryDelay(429, null, body, 0));
        Assert.AreEqual(1f, StrategyCompiler.RetryDelay(429, "Wed, 21 Oct 2026 07:28:00 GMT", null, 0));
    }
}
