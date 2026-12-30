using Lertaro.Core.DriveMonitoring;
using Lertaro.Core.Indexer.Usn;
using Lertaro.Core.Tests.IndexV2;

namespace Lertaro.Core.Tests.Indexer.Usn;

[TestClass]
public sealed class CompactionPressureTests
{
    [TestMethod]
    public void LargeSnapshot_WaitsForOnePercentOrTheDeferralLimit()
    {
        var metadata = new UsnIndexer.DriveRuntimeMetadata();
        Assert.IsFalse(UsnIndexerDurabilityExtensions.ShouldCompactDrive(metadata, 4096, 0, 500_000, 100_000_000));
        Assert.IsFalse(UsnIndexerDurabilityExtensions.ShouldCompactDrive(metadata, 4096, 299_999, 999_999, 100_000_000));
        Assert.IsTrue(UsnIndexerDurabilityExtensions.ShouldCompactDrive(metadata, 4096, 300_000, 999_999, 100_000_000));
        metadata.CompactionDeferredSinceTicks = null;
        Assert.IsTrue(UsnIndexerDurabilityExtensions.ShouldCompactDrive(metadata, 4096, 1, 1_000_000, 100_000_000));
        metadata.LastChangeTicks = 1;
        Assert.IsTrue(UsnIndexerDurabilityExtensions.ShouldCompactDrive(metadata, 3000, 1, 8L << 20, 1L << 30));
    }

    [TestMethod]
    public void ReplayMargin_OnlyTheSameRollingJournalWithAppliedProgressMayForceASave()
    {
        var pressure = new CompactionPressure(0, 0, 1L << 30, 7, 1250);
        var metadata = new UsnIndexer.DriveRuntimeMetadata { JournalId = 7, NextUsn = 1300 };
        Assert.IsTrue(pressure.CanAdvance(metadata));
        Assert.IsTrue(pressure.NearWrap(new UsnJournalInfo(7, 1000, 2000)));
        Assert.IsTrue(pressure.NearWrap(new UsnJournalInfo(7, 1300, 2000)));
        Assert.IsFalse(pressure.NearWrap(new UsnJournalInfo(7, 999, 2000)));
        Assert.IsFalse(pressure.NearWrap(new UsnJournalInfo(8, 1000, 2000)));
        Assert.IsFalse(pressure.NearWrap(new UsnJournalInfo(7, 0, 10000)));
        Assert.IsFalse(pressure.NearWrap(null));
        Assert.IsTrue(UsnIndexerDurabilityExtensions.ShouldCompactDrive(metadata, 0, 1, nearWrap: true));
        Assert.AreEqual(1300L, metadata.NextUsn);
        metadata.JournalWatermarkPinned = true;
        Assert.IsFalse(pressure.CanAdvance(metadata));
        metadata.JournalWatermarkPinned = false;
        metadata.JournalId = 8;
        Assert.IsFalse(pressure.CanAdvance(metadata));
        metadata.JournalId = 7;
        metadata.NextUsn = 1250;
        Assert.IsFalse(pressure.CanAdvance(metadata));
    }

    [TestMethod]
    public void Read_AccountsForLongNamesReplacementAndRetainedTombstones()
    {
        using var fixture = LiveIndexFixture.Build("C", [LiveIndexFixture.Root()]);
        var live = fixture.Index;
        live.Mutate((_, d) => d.Upsert(2, 1, "a", FileRecordFlags.None, 0, 0, 0, 0));
        var initial = CompactionPressure.Read(live);
        Assert.AreEqual(new FileInfo(fixture.Path).Length, initial.SnapshotBytes);
        live.Mutate((_, d) => d.Upsert(2, 1, "longer", FileRecordFlags.None, 0, 0, 0, 0));
        Assert.AreEqual(initial.DeltaBytes + 10, CompactionPressure.Read(live).DeltaBytes);
        live.Mutate((_, d) => d.Remove(2));
        Assert.AreEqual(initial.DeltaBytes + 10, CompactionPressure.Read(live).DeltaBytes);
        live.Compact(fixture.Path);
        Assert.AreEqual(0L, CompactionPressure.Read(live).DeltaBytes);
    }
}
