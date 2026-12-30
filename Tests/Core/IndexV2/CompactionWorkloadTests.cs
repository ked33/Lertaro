using System.Diagnostics;
using Lertaro.Core.IndexV2;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Persistence;

namespace Lertaro.Core.Tests.IndexV2;

[TestClass]
[DoNotParallelize]
public sealed class CompactionWorkloadTests(TestContext context)
{
    [TestMethod]
    public void MixedUpdates_ProduceIdenticalBytesToMaterializingTheWholeStore()
    {
        using var fixture = LiveIndexFixture.Build("C", [
            LiveIndexFixture.Root(),
            new FileRecord(4, 1, "shared", FileRecordFlags.Directory),
            new FileRecord(5, 4, "ＡＢ中文", FileRecordFlags.None),
            new FileRecord(5, 1, "second", FileRecordFlags.None),
            new FileRecord(6, 1, "cafe\u0301", FileRecordFlags.None),
            new FileRecord(8, 1, "shared", FileRecordFlags.None),
            new FileRecord(9, 7, "orphan", FileRecordFlags.None),
            new FileRecord(12, 99, "missing", FileRecordFlags.None)
        ]);
        var live = fixture.Index;
        live.Mutate((_, d) =>
        {
            d.Upsert(2, 1, "ＡＢ中文", FileRecordFlags.None, 8, 0, 1, 0);
            d.Upsert(7, 1, "healed", FileRecordFlags.Directory, 0, 0, 0, 0);
            d.Upsert(8, 1, "cafe\u0301", FileRecordFlags.Hidden, 1, 2, 3, 4);
            d.Upsert(15, 1, "shared", FileRecordFlags.None, 0, 0, 0, 0);
            d.Upsert(16, 1, "gone", FileRecordFlags.None, 0, 0, 0, 0);
            d.Remove(16);
            DeltaLinkOps.AddLink(d, 5, 1, "third", FileRecordFlags.None);
            DeltaLinkOps.AddLink(d, 5, 1, "fourth", FileRecordFlags.None);
            DeltaLinkOps.UpdateMetadata(d, 5, 17, 3, 4, 5);
            DeltaLinkOps.RemoveLinkForRename(d, 4, 1, "shared");
            DeltaLinkOps.AddLink(d, 4, 1, "moved", FileRecordFlags.Directory);
        });
        var stamp = new CompactionStamp(9, 212, true, "filters", DateTime.UtcNow);
        var reference = fixture.Path + ".reference";
        SnapshotWriter.Write(live.Read((s, d) => Compaction.BuildMergedStore(s, d, stamp)), reference);
        Assert.IsTrue(live.Compact(fixture.Path, stamp));
        Assert.IsTrue(File.ReadAllBytes(reference).AsSpan().SequenceEqual(File.ReadAllBytes(fixture.Path)));
        Assert.IsFalse(File.Exists(fixture.Path + ".bak"));
        Assert.IsFalse(File.Exists(fixture.Path + ".tmp"));
        using var snapshot = Snapshot.Open(fixture.Path);
        Assert.AreEqual(@"C:\healed\orphan", snapshot.GetFullPath(snapshot.FirstRowForId(9)));
        Assert.AreEqual(@"C:\moved\ＡＢ中文", snapshot.GetFullPath(snapshot.FirstRowForId(5)));
        Assert.AreEqual(1, snapshot.Meta.OrphanCount);
    }

    [TestMethod]
    public void StageFailure_KeepsLiveChangesAndTheOldSnapshot()
    {
        using var fixture = LiveIndexFixture.Build("C", [LiveIndexFixture.Root()]);
        fixture.Index.Mutate((_, d) => d.Upsert(2, 1, "pending", FileRecordFlags.None, 1, 2, 3, 4));
        Directory.CreateDirectory(fixture.Path + ".tmp");
        Assert.Throws<UnauthorizedAccessException>(() => fixture.Index.Compact(fixture.Path, new CompactionStamp(7, 123)));
        Assert.AreEqual(1, fixture.Index.PendingChangeCount);
        Assert.IsNull(fixture.Index.RecoveryStamp);
        using var original = Snapshot.Open(fixture.Path);
        Assert.AreEqual(0L, original.NextUsn);
        Assert.AreEqual(1, original.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StageFailure_WithoutReadableCache_SignalsRecoveryAtTheDurableStamp(bool structuralChange)
    {
        using var fixture = LiveIndexFixture.Build("C", [LiveIndexFixture.Root()]);
        var live = fixture.Index;
        live.Compact(fixture.Path, new CompactionStamp(7, 100), force: true);
        if (structuralChange)
            live.Mutate((_, d) => d.Upsert(2, 1, "pending", FileRecordFlags.None, 1, 2, 3, 4));
        var blocker = fixture.Path + ".blocked";
        File.WriteAllText(blocker, "not a directory");
        var error = Assert.ThrowsExactly<ObjectDisposedException>(() =>
            live.Compact(Path.Combine(blocker, "cache.idx"), new CompactionStamp(7, 200), force: true));

        Assert.IsInstanceOfType<IOException>(error.InnerException);
        Assert.AreEqual(new CompactionStamp(7, 100), live.RecoveryStamp);
        Assert.ThrowsExactly<ObjectDisposedException>(() => live.ToStore());
    }

    [TestMethod]
    public async Task ConcurrentBatches_KeepEveryAppliedChangeAndPersistOnlyTheCapturedWatermark()
    {
        using var fixture = LiveIndexFixture.Build("C", [LiveIndexFixture.Root()]);
        var live = fixture.Index;
        live.Mutate((_, d) =>
        {
            for (var i = 0; i < 10_000; i++)
                d.Upsert((ulong)i + 2, 1, $"base{i}", FileRecordFlags.None, 0, 0, 0, 0);
        });
        using var start = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            start.Set();
            return live.Compact(fixture.Path, new CompactionStamp(7, 123));
        });
        start.Wait();
        for (var i = 0; i < 200; i++)
        {
            live.Mutate((_, d) =>
            {
                d.Remove((ulong)i + 2);
                d.Upsert((ulong)i + 20_000, 1, $"replacement{i}", FileRecordFlags.None, i, 0, 0, 0);
            });
            Assert.AreEqual((10_000, 1), live.GetCounts());
        }
        Assert.IsTrue(await writer);
        using (var first = Snapshot.Open(fixture.Path))
        {
            Assert.AreEqual(123L, first.NextUsn);
            Assert.AreEqual(10_000, first.TotalFiles);
        }
        Assert.IsTrue(live.Compact(fixture.Path, new CompactionStamp(7, 456), force: true));
        using var final = Snapshot.Open(fixture.Path);
        Assert.AreEqual(456L, final.NextUsn);
        Assert.AreEqual(10_000, final.TotalFiles);
        for (var i = 0; i < 200; i++)
        {
            Assert.AreEqual(-1, final.FirstRowForId((ulong)i + 2));
            Assert.AreEqual($"replacement{i}", final.GetName(final.FirstRowForId((ulong)i + 20_000)));
        }
    }

    [TestMethod]
    public void SparseChanges_AllocateLessThanFullMaterializationAndRoundTripTheSameBytes()
    {
        const int rows = 50_000;
        var records = new List<FileRecord>(rows + 1) { LiveIndexFixture.Root() };
        for (var i = 0; i < rows; i++)
            records.Add(new FileRecord((ulong)i + 10, 1, i % 5 == 0 ? $"报告{i}.txt" : $"file{i}.txt",
                FileRecordFlags.None, i, 10, 20, 30));
        using var fixture = LiveIndexFixture.Build("C", records);
        var live = fixture.Index;
        live.Mutate((_, d) =>
        {
            for (var i = 0; i < 500; i++)
                DeltaLinkOps.UpdateMetadata(d, (ulong)i + 10, 300, 8, 9, 10);
            d.Upsert(3, 1, "early", FileRecordFlags.None, 42, 0, 0, 0);
        });
        var reference = fixture.Path + ".reference";
        var target = fixture.Path + ".merged";
        void Materialize() => SnapshotWriter.Write(live.ToStore(), reference);
        void Merge() => live.Read((snapshot, delta) =>
        {
            Compaction.Compact(snapshot, delta, target);
            return true;
        });

        Materialize();
        Merge();
        var baseline = Median(Materialize);
        var merged = Median(Merge);
        Assert.IsTrue(File.ReadAllBytes(reference).AsSpan().SequenceEqual(File.ReadAllBytes(target)));
        var start = Stopwatch.GetTimestamp();
        Assert.IsTrue(live.Compact(fixture.Path));
        var elapsed = Stopwatch.GetElapsedTime(start);
        Assert.IsTrue(File.ReadAllBytes(reference).AsSpan().SequenceEqual(File.ReadAllBytes(fixture.Path)));
        context.WriteLine($"Compaction rows={rows} baselineMs={baseline.Ms:F2} baselineBytes={baseline.Bytes} " +
            $"mergedMs={merged.Ms:F2} mergedBytes={merged.Bytes} liveMs={elapsed.TotalMilliseconds:F2} " +
            $"writeLockMs={live.LastCompactionLockTime.TotalMilliseconds:F3} fileBytes={new FileInfo(target).Length}");
        // Wall time depends on the CI disk and scheduler. Only gate on allocation and correctness.
        Assert.IsLessThan(baseline.Bytes, merged.Bytes);
    }

    private static (double Ms, long Bytes) Median(Action run)
    {
        var ms = new double[3];
        var bytes = new long[3];
        for (var i = 0; i < ms.Length; i++)
        {
            var before = GC.GetTotalAllocatedBytes(true);
            var started = Stopwatch.GetTimestamp();
            run();
            ms[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            bytes[i] = GC.GetTotalAllocatedBytes(true) - before;
        }
        Array.Sort(ms);
        Array.Sort(bytes);
        return (ms[1], bytes[1]);
    }
}
