using Lertaro.App.Helpers.App;
using Lertaro.Core.Hook.Ipc;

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

    [TestMethod]
    public void FindHookExit_RequiresBothPidAndExactCreationTime()
    {
        const string start = "2026-01-01T00:00:00.0000001Z";
        const string details = " exitCode=0x00000001 exitUtc=2026-01-01T00:00:05.0000001Z";
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1);
        var run = AppCrashJournal.FormatMarker($"status=running\npid=42\nstartedUtc={start}\n");
        string[] lines =
        [
            "[Error] " + HookProcess.FormatAppExit(42, time, 1, time.AddSeconds(5)),
            $"[Error] [AppExit] pid=421 startedUtc={start} exitCode=0x00000002",
            "[Error] [AppExit] pid=42 startedUtc=2026-01-01T00:00:00.0000002Z exitCode=0x00000003"
        ];

        Assert.AreEqual(details, AppCrashJournal.FindHookExit(run, lines));
        Assert.AreEqual(string.Empty, AppCrashJournal.FindHookExit(run, lines[1..]));
        Assert.AreEqual(string.Empty, AppCrashJournal.FindHookExit("status=running pid=42 utc=legacy", lines));
        Assert.AreEqual(string.Empty, AppCrashJournal.FindHookExit(run, []));
    }
}
