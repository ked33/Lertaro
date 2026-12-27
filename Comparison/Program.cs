using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Lertaro.Core;
using Lertaro.Core.IndexV2;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Persistence;
using Lertaro.Core.IndexV2.Search;
using Lertaro.Core.IndexV2.Search.PathMode;
using Lertaro.Core.SearchIndex.Fzf;
using Lertaro.PluginSdk.Helpers;

const int size = 160_000;
const int deltaSize = 4000;
const int directoryCount = 100;
const int firstFile = directoryCount + 2;
static FileRecordStore NewStore()
{
    var store = new FileRecordStore
    {
        SourceKey = "Z", SourceKind = FileRecordSourceKind.LocalMft, IdKind = FileRecordIdKind.MftFrn, RootId = 1,
        LastUpdated = new DateTime(2026, 1, 1)
    };
    store.Records.Add(new FileRecord(1, 1, "", FileRecordFlags.Directory | FileRecordFlags.SourceRoot));
    for (var i = 0; i < directoryCount; i++)
        store.Records.Add(new FileRecord((ulong)i + 2, 1, $"Archive{i:D3}", FileRecordFlags.Directory));
    return store;
}

const int seriesCount = 12000;
var seriesName = string.Concat(Enumerable.Repeat("production-data-archive-2026-weekly-observations-", 5));
if (args[0] == "prepare")
{
    var repo = NewStore();
    var id = firstFile;
    foreach (var line in File.ReadLines("files.txt"))
        repo.Records.Add(new FileRecord((ulong)id++, 2, Path.GetFileName(line), FileRecordFlags.None));
    SnapshotWriter.Write(repo, "repo.idx");
    var store = NewStore();
    for (var i = 0; i < size; i++)
    {
        var prefix = i % 7 == 0 ? "报告报告" : "Project";
        var suffix = i % 4 == 0 ? ".md" : ".txt";
        store.Records.Add(new FileRecord((ulong)i + firstFile, (ulong)(i % directoryCount + 2),
            $"{prefix}-Report-{i:D6}{suffix}", FileRecordFlags.None, i, 10, 20, 30));
        if (i + 1 == deltaSize) SnapshotWriter.Write(store, "delta.idx");
    }
    SnapshotWriter.Write(store, "broad.idx");
    var series = NewStore();
    for (var i = 0; i < seriesCount; i++)
        series.Records.Add(new FileRecord((ulong)i + firstFile, (ulong)(i % directoryCount + 2),
            $"{seriesName[..192]}-{i:D6}-report.txt", FileRecordFlags.None, i, 10, 20, 30));
    SnapshotWriter.Write(series, "series.idx");
    Console.WriteLine($"Corpus: repo={repo.Records.Count - firstFile + 1}, broad={size}, deltas={2 * deltaSize}");
    return;
}

static void WriteRow(BinaryWriter output, SearchResult row)
{
    output.Write((byte)1);
    output.Write(row.Name);
    output.Write(row.Path);
    output.Write(row.FullPath);
    output.Write(row.ContextDirectory);
    output.Write(row.IsDir);
    output.Write(row.IsApplication);
    output.Write(row.Drive);
    output.Write((int)row.Attributes);
    output.Write(row.RankSortKey);
    output.Write(row.RankScore);
    output.Write(row.RankFlags);
    output.Write(row.HistoryScoreX100);
    output.Write(row.RankOrderKey);
    output.Write(row.HistoryTie);
    output.Write(row.Metadata.Size);
    output.Write(row.Metadata.Created.ToBinary());
    output.Write(row.Metadata.Modified.ToBinary());
    output.Write(row.Metadata.Accessed.ToBinary());
}

if (args[0] == "compare")
{
    string[] words = ["report", "REport", "Archive", "alpha", "a-b", "资料", "报告", "Ｒｅｐｏｒｔ", "Σ", "🚀", "a", "x", "md", "K"];
    string[] extensions = [".cs", ".txt", ".md", ".JPG", ".tar.gz", "", ".exe"];
    string?[] filters = [null, "*.TXT;*.md", "*.*", "??*.cs", "*.exe,*.jpg", "*.", "report*.*", "*.报告", null];
    string?[] directories = [null, @"Z:\Archive004", @"Z:\", null, @"Y:\", null];
    string[] queries = ["", " ", "report", "a", "a b", "report !md", "报告", @"archive\report",
        @"archive\", @"z:\Archive000\", "archive report", "x | report a", "z:", "y:", "Report", "cs$", "^alpha"];
    int[] limits = [int.MaxValue, 0, -1, 1, 8, 204, 31, 10000];
    SearchCategoryFilter[] categories = [SearchCategoryFilter.All, SearchCategoryFilter.Document,
        SearchCategoryFilter.Folder, SearchCategoryFilter.All, SearchCategoryFilter.File, SearchCategoryFilter.Image];
    var total = 0;
    var exceptions = 0;
    var calls = 0;
    using var data = new MemoryStream();
    using var output = new BinaryWriter(data, Encoding.UTF8, true);
    for (var seed = 0; seed < 12; seed++)
    {
        var random = new Random(seed + 1011);
        string Word() => words[random.Next(words.Length)];
        string Name() => Word() + random.Next(25) + Word() + extensions[random.Next(extensions.Length)];
        var store = NewStore();
        for (var i = 0; i < 1440; i++)
            store.Records.Add(new FileRecord((ulong)(i + firstFile), (ulong)random.Next(2, 15),
                i % 19 == 0 ? "report.txt" : Name(), i % 17 == 0 ? FileRecordFlags.Directory : FileRecordFlags.None,
                random.NextInt64(), (uint)i, uint.MaxValue, 9));
        SnapshotWriter.Write(store, "random.idx");
        using var index = new LiveIndex(Snapshot.Open("random.idx"));
        index.Mutate((_, delta) =>
        {
            for (var i = 0; i < 420; i++)
            {
                var id = (ulong)random.Next(firstFile, 2400);
                var parent = (ulong)random.Next(2, 15);
                delta.Upsert(id, parent, Name(), FileRecordFlags.Hidden, i, 0, 1, 2);
                if (i % 7 == 0) delta.Remove(id);
                if (i % 11 == 0) DeltaLinkOps.AddLink(delta, id, 2, Name(), FileRecordFlags.None);
            }
        });
        for (var i = 0; i < 160; i++)
        {
            var query = i < queries.Length ? queries[i] : (i % 6) switch
            {
                0 => Word(), 1 => @"archive\" + Word(), 2 => Word() + " " + Word(),
                3 => Word() + " | " + Word(), 4 => Word() + " !" + Word(), _ => queries[random.Next(queries.Length)]
            };
            var limit = i < queries.Length ? int.MaxValue : limits[random.Next(limits.Length)];
            var directory = i < queries.Length ? null : directories[random.Next(directories.Length)];
            var filter = i < queries.Length ? null : filters[random.Next(filters.Length)];
            var category = i < queries.Length ? SearchCategoryFilter.All : categories[random.Next(categories.Length)];
            SearchContext.FuzzyMatchEnabled = (seed & 1) == 0;
            SearchContext.AndFirstPrecedence = (seed & 2) == 0;
            using var cancel = new CancellationTokenSource();
            if (i % 29 == 18) cancel.Cancel();
            var emitted = 0;
            void Receive(SearchResult row)
            {
                WriteRow(output, row);
                emitted++;
                total++;
                if (i % 23 == 5 && emitted == 2) cancel.Cancel();
                if (i % 31 == 3 && emitted == 1) throw new InvalidOperationException("callback");
            }
            calls++;
            output.Write(query);
            output.Write(limit);
            try
            {
                if (i % 13 == 2)
                    index.Read<int>((snapshot, delta) =>
                    {
                        PathSearchFuzzy.SearchStreaming(snapshot, delta, query, limit, Receive, cancel.Token, null, ["*.txt"], category);
                        return 0;
                    });
                else
                    IndexV2Searcher.SearchStreaming(index, query, limit, Receive, cancel.Token, directory, filter, category);
                output.Write((byte)0);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is InvalidOperationException { Message: "callback" })
            {
                output.Write((byte)2);
                output.Write(ex.GetType().FullName!);
                output.Write(ex is OperationCanceledException error && error.CancellationToken == cancel.Token);
                exceptions++;
            }
            output.Write(emitted);
        }
    }
    var tree = NewStore();
    var treeRandom = new Random(271);
    string[] parts = ["", "a", "b/", @"c\", @"d\\", "abc/xyz", @"x\y", "𝄞", "Ｘ", "资料", new string('e', 350)];
    for (var i = 0; i < 5000; i++)
        tree.Records.Add(new FileRecord((ulong)(firstFile + i), (ulong)treeRandom.Next(1, firstFile + i),
            parts[treeRandom.Next(parts.Length)], FileRecordFlags.Directory));
    SnapshotWriter.Write(tree, "tree.idx");
    using (var indexed = new LiveIndex(Snapshot.Open("tree.idx")))
    {
        indexed.Mutate((snapshot, delta) =>
        {
            for (var i = 0; i < 400; i++)
            {
                var id = treeRandom.Next(firstFile, firstFile + 5000);
                delta.Upsert((ulong)id, (ulong)treeRandom.Next(1, id), parts[treeRandom.Next(parts.Length)],
                    FileRecordFlags.Directory, 0, 1, 2, 3);
            }
            for (var row = 0; row < snapshot.Count; row++)
                output.Write(delta.GetFullPath(row));
            Console.WriteLine($"Compared corpus includes {snapshot.Count} nested paths");
        });
    }
    var sorter = new Random(677);
    for (var i = 0; i < 256; i++)
    {
        var ranks = new List<FzfRank>();
        var mask = i % 3 == 0 ? ulong.MaxValue : 255UL << ((i % 8) * 8);
        for (var k = 0; k < 127 + i * 4; k++)
            ranks.Add(new FzfRank(sorter.Next(-200, 200), k, ((ulong)sorter.NextInt64() << 1 | (uint)(k & 1)) & mask));
        FzfRankRadixSorter.Sort(ranks);
        foreach (var rank in ranks)
        {
            output.Write(rank.EntryIndex);
            output.Write(rank.Score);
            output.Write(rank.SortKey);
        }
    }
    var mismatches = 0;
    var fuzz = new Random(93014);
    var scratch = new FzfSlab();
    var bytesScratch = new FzfByteBuffers();
    for (var j = 0; j < 100000; j++)
    {
        var alphabet = j % 3 == 0 ? "aaAA报告Σσ K123ḿ" : "Aaab_ b.z-0";
        var value = new string(fuzz.GetItems(alphabet.AsSpan(), fuzz.Next(3, 105)));
        var term = j % 4 == 0 ? value.Substring(1, fuzz.Next(2, value.Length))
            : new string(value.Where(c => fuzz.Next(3) == 0).ToArray());
        var mode = (FzfScoringScheme)fuzz.Next(3);
        var exactCase = fuzz.Next(2) == 0;
        var m = FzfFuzzyMatcher.FuzzyMatchV2(value, term, exactCase, mode, scratch);
        var expected = FzfFuzzyMatcher.FuzzyMatchV2(value, term, exactCase, mode, enableFastPaths: false);
        var fresh = FzfFuzzyMatcher.FuzzyMatchV2(value, term, exactCase, mode);
        if (fresh != expected) throw new Exception($"Isolated matrix mismatch at {j}: {fresh} vs {expected}");
        if (m != expected) mismatches++;
        output.Write(m.Score);
        output.Write(m.Start);
        output.Write(m.End);
        if (Ascii.IsValid(value))
        {
            var b = FzfByteMatcher.FuzzyMatchV2(Encoding.ASCII.GetBytes(value), Encoding.ASCII.GetBytes(term), exactCase, mode, scratch, bytesScratch);
            if (b != expected) mismatches++;
            output.Write(b.Score);
            output.Write(b.Start);
            output.Write(b.End);
        }
    }
    Console.WriteLine($"Mismatches to full independent matrix {mismatches}");
    Console.WriteLine("100000 random V2 cases included");
    var prefixRandom = new Random(84233);
    for (var i = 0; i < 20000; i++)
    {
        var head = new string(prefixRandom.GetItems("abcABC-.123".AsSpan(), prefixRandom.Next(4, 86)));
        var term = new string(head.Where((_, k) => k % 3 == 0).ToArray());
        var mode = (FzfScoringScheme)prefixRandom.Next(3);
        var sensitive = i % 2 == 0;
        foreach (var suffix in new[] { "", "a", "b", term, "bb-" + term, i.ToString() })
        {
            var value = head + suffix;
            var result = i % 3 == 1
                ? FzfFuzzyMatcher.FuzzyMatchV2(value, term, sensitive, mode, scratch)
                : FzfByteMatcher.FuzzyMatchV2(Encoding.ASCII.GetBytes(value), Encoding.ASCII.GetBytes(term), sensitive, mode, scratch, bytesScratch);
            output.Write(result.Score);
            output.Write(result.Start);
            output.Write(result.End);
        }
    }
    Console.WriteLine("120000 common prefix results included");
    output.Flush();
    var bytes = data.GetBuffer().AsSpan(0, (int)data.Length);
    if (args[1] == "old") File.WriteAllBytes("expected.bin", bytes);
    else
    {
        var old = File.ReadAllBytes("expected.bin");
        if (!bytes.SequenceEqual(old))
        {
            int mismatch = 0;
            while (mismatch < Math.Min(old.Length, bytes.Length) && old[mismatch] == bytes[mismatch]) mismatch++;
            throw new Exception($"First mismatch at byte {mismatch} of {bytes.Length} vs {old.Length}");
        }
    }
    if (total < 1000 || exceptions < 12) throw new Exception("Insufficient coverage");
    Console.WriteLine($"{args[1]}: {calls} searches, {total} rows, {exceptions} exceptions, 256 rank arrays, {bytes.Length} bytes");
    return;
}

if (args[0] == "long")
{
    var queryText = new string('a', 400);
    var slab = new FzfSlab();
    var totalScore = 0;
    for (var k = -2; k < 7; k++)
    {
        var begin = Stopwatch.GetTimestamp();
        for (var i = 0; i < 1024; i++)
            totalScore += FzfFuzzyMatcher.FuzzyMatchV2(queryText, queryText, false, FzfScoringScheme.Default, slab).Score;
        if (k >= 0) Console.WriteLine($"long {args[1]} {Stopwatch.GetElapsedTime(begin).TotalMilliseconds:F4} {totalScore}");
    }
    Console.WriteLine($"slab {args[1]} {slab.Scores(0).Length} {slab.Consecutive(0).Length}");
    return;
}

if (args[0] == "costs")
{
    using var sample = new LiveIndex(Snapshot.Open("broad.idx"));
    using var process = Process.GetCurrentProcess();
    Console.WriteLine($"{args[1]} opened={process.WorkingSet64} peak={process.PeakWorkingSet64}");
    var ordered = new List<FzfRank>(size);
    IndexV2Searcher.SearchStreaming(sample, "report", int.MaxValue,
        row => ordered.Add(new FzfRank(checked((int)row.Metadata.Size + firstFile - 1), 0, row.RankSortKey)), CancellationToken.None);
    if (ordered.Count != size) throw new Exception("missing rows");
    var template = sample.Read((snapshot, delta) =>
    {
        var bySize = new Dictionary<long,int>();
        for (int r = 0; r < snapshot.Count; r++)
            if (!snapshot.IsDirectory(r)) bySize.Add(delta.MetadataOf(r).Item1, r);
        for (int i = 0; i < ordered.Count; i++)
            ordered[i] = new FzfRank(bySize[ordered[i].EntryIndex - firstFile + 1], 0, ordered[i].SortKey);
        return ordered.Select(rank => ResultBuilder.ToResult(snapshot, delta, rank)).ToArray();
    });
    int received = 0;
    SearchResult? retained = null;
    Action<SearchResult> sink = row => { received++; retained = row; };
    sample.Read<int>((snapshot, delta) =>
    {
        foreach (var mode in new[]{ "build", "clone" })
        {
            for (var pass = -2; pass < 7; pass++)
            {
                received = 0;
                var mem = GC.GetTotalAllocatedBytes(true);
                var tick = Stopwatch.GetTimestamp();
                if (mode == "build")
                    foreach (var rank in ordered) sink(ResultBuilder.ToResult(snapshot, delta, rank));
                else
                    foreach (var row in template) sink(QueryPageCache.Clone(row));
                var ms = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                if (received != size || retained!.Name != template[^1].Name) throw new Exception("sink mismatch");
                if (pass >= 0) Console.WriteLine($"cost {args[1]} {mode} {ms:F4} {GC.GetTotalAllocatedBytes(true)-mem}");
            }
        }
        return 0;
    });
    return;
}

if (args[0] == "idle")
{
    using var sample = new LiveIndex(Snapshot.Open("repo.idx"));
    using var process = Process.GetCurrentProcess();
    Console.WriteLine($"small index {args[1]} opened={process.WorkingSet64} peak={process.PeakWorkingSet64}");
    return;
}

var scenario = args[0];
(string corpus, string text, int max, string? wildcard) = scenario switch
{
    "prefix16" => ("series", seriesName[..16], 204, null),
    "prefix64" => ("series", seriesName[..64], 204, null),
    "prefix192" => ("series", seriesName[..192], 204, null),
    "suffix" => ("series", "report", 204, null),
    "repo" => ("repo", "cs", 204, "*.cs"),
    "broad" => ("broad", "r", 204, null),
    "filtered" => ("broad", "report", 204, "*.txt"),
    "full" => ("broad", "report", int.MaxValue, null),
    "path" => ("broad", @"archive\report", 204, null),
    "delta" => ("delta", @"archive\report", 204, null),
    _ => throw new ArgumentException()
};
using var live = new LiveIndex(Snapshot.Open(corpus + ".idx"));
if (corpus == "delta")
    live.Mutate((_, delta) =>
    {
        for (var i = 0; i < 2 * deltaSize; i++)
            delta.Upsert((ulong)i + firstFile, (ulong)(i % directoryCount + 2), $"Report-{i:D6}.txt", FileRecordFlags.None, i, 1, 2, 3);
    });
if (corpus == "series" || args.Length == 3)
{
    using var sink = new MemoryStream();
    using var writer = new BinaryWriter(sink);
    IndexV2Searcher.SearchStreaming(live, text, max, row => WriteRow(writer, row), CancellationToken.None, fileNameFilter: wildcard);
    writer.Flush();
    var path = scenario + ".bin";
    if (args[1] == "old") File.WriteAllBytes(path, sink.ToArray());
    else if (!sink.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(path)))
        throw new Exception($"Result mismatch on {scenario}");
    if (args.Length == 3)
    {
        Console.WriteLine($"verify {scenario} {args[1]} {sink.Length} bytes");
        return;
    }
}
long first = 0;
var rows = 0;
void Collect(SearchResult row)
{
    if (rows++ == 0) first = Stopwatch.GetTimestamp();
}
var samples = new List<double>();
var starts = new List<double>();
var allocations = new List<long>();
var iterations = scenario == "repo" ? 101 : 7;
for (var iteration = -2; iteration < iterations; iteration++)
{
    rows = 0;
    live.SearchPages.Clear();
    var allocated = GC.GetTotalAllocatedBytes(true);
    var start = Stopwatch.GetTimestamp();
    IndexV2Searcher.SearchStreaming(live, text, max, Collect, CancellationToken.None, fileNameFilter: wildcard);
    var elapsed = Stopwatch.GetElapsedTime(start);
    var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
    if (rows != Math.Min(max, size) || live.SearchPages.ReplayCount != 0) throw new Exception($"Unexpected {scenario} count {rows} or replay");
    if (iteration < 0) continue;
    samples.Add(elapsed.TotalMilliseconds);
    starts.Add(Stopwatch.GetElapsedTime(start, first).TotalMilliseconds);
    allocations.Add(bytes);
}
Console.WriteLine(JsonSerializer.Serialize(new { scenario, version = args[1], rows, samples, starts, allocations, peak = Process.GetCurrentProcess().PeakWorkingSet64 }));
