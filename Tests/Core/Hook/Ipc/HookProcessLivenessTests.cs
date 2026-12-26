using Lertaro.Core.Hook.Ipc;

namespace Lertaro.Core.Tests.Hook.Ipc;

// When the App dies, nothing else tells the hook to stop: the only other signal is a Stop message the dead
// App never sends, and the App's own kill of the hook process died with it. So the whole decision is
// "is the App I was launched for gone, and am I still the hook it registered with".
[TestClass]
public sealed class HookProcessLivenessTests
{
    [TestMethod]
    // the App this hook serves exited
    [DataRow(1234u, 1234u, true, true)]
    // still running, nothing to do
    [DataRow(1234u, 1234u, false, false)]
    // a newer App registered, so the old watch must not stop it
    [DataRow(1234u, 5678u, true, false)]
    // no App ever registered: a hook awaiting one stays put
    [DataRow(0u, 0u, true, false)]
    public void ShouldSelfStop_CoversEachCase(uint watchedPid, uint currentAppPid, bool appIsGone, bool expected) =>
        Assert.AreEqual(expected, HookProcess.ShouldSelfStop(watchedPid, currentAppPid, appIsGone));

    [TestMethod]
    [DataRow(0, "0x00000000")]
    [DataRow(1, "0x00000001")]
    [DataRow(unchecked((int)0xC0000005), "0xC0000005")]
    public void FormatAppExit_PreservesWindowsStatusAndUtcTimes(int code, string expected)
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1);
        var line = HookProcess.FormatAppExit(42, start, code, start.AddSeconds(5));

        Assert.AreEqual("[AppExit] pid=42 startedUtc=2026-01-01T00:00:00.0000001Z "
            + $"exitCode={expected} exitUtc=2026-01-01T00:00:05.0000001Z", line);
    }

    [TestMethod]
    public void FormatAppExit_MissingProcessDoesNotImplySuccess()
    {
        Assert.AreEqual("[AppExit] pid=42 startedUtc=unknown exitCode=unknown exitUtc=unknown",
            HookProcess.FormatAppExit(42, null, null, null));
    }
}
