using NUnit.Framework;
using Pomapy;

public class RetryTests
{
    [TestCase(400L)]
    [TestCase(401L)]
    [TestCase(403L)]
    [TestCase(404L)]
    public void ClientErrorsAreNotRetried(long code) =>
        Assert.AreEqual(-1f, ModelHttp.RetryDelay(code, null, 0));

    [TestCase(0L)]
    [TestCase(500L)]
    [TestCase(503L)]
    public void TransientErrorsBackOff(long code)
    {
        Assert.AreEqual(1f, ModelHttp.RetryDelay(code, null, 0));
        Assert.AreEqual(2f, ModelHttp.RetryDelay(code, null, 1));
    }

    [Test]
    public void ServerHintsWin()
    {
        Assert.AreEqual(7f, ModelHttp.RetryDelay(429, "7", 0));
        Assert.AreEqual(12.5f, ModelHttp.RetryDelay(429, "12.5", 0));
        Assert.AreEqual(3.5f, ModelHttp.RetryDelay(429, null, 0, "3.5s"));
        Assert.AreEqual(-1f, ModelHttp.RetryDelay(429, "invalid", 0));
    }
}
