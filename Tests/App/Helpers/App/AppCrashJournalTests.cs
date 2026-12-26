using Lertaro.App.Helpers.App;

namespace Lertaro.App.Tests.Helpers.App;

[TestClass]
public sealed class AppCrashJournalTests
{
    [TestMethod]
    public void IsUncleanMarker_OnlyRunningStateMeansPreviousRunWasInterrupted()
    {
        Assert.IsTrue(AppCrashJournal.IsUncleanMarker("status=running\npid=42\n"));
        Assert.IsFalse(AppCrashJournal.IsUncleanMarker("status=clean\npid=42\n"));
        Assert.IsFalse(AppCrashJournal.IsUncleanMarker(null));
    }

    [TestMethod]
    public void FormatMarker_FlattensMarkerForOneLogLine()
    {
        Assert.AreEqual("status=running pid=42", AppCrashJournal.FormatMarker("status=running\npid=42\n"));
        Assert.AreEqual("run marker was present", AppCrashJournal.FormatMarker(""));
    }
}
