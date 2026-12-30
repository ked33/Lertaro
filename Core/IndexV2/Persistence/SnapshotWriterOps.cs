namespace Lertaro.Core.IndexV2.Persistence;

/// <summary>
/// Writes snapshot stream sections and ID arrays for SnapshotWriter.
/// </summary>
internal static class SnapshotWriterOps
{
    // First (lowest) row holding this id, or -1 -- hard-link duplicates sit adjacent after the sort.
    internal static int FirstRowForId(UInt128[] ids, UInt128 id)
    {
        int low = 0, high = ids.Length - 1, found = -1;
        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            if (ids[mid] >= id)
            {
                if (ids[mid] == id)
                    found = mid;
                high = mid - 1;
            }
            else
            {
                low = mid + 1;
            }
        }
        return found;
    }

    internal static void WriteSection(FileStream stream, long[] offsets, SnapshotSection section, ReadOnlySpan<byte> bytes)
    {
        stream.Position = offsets[(int)section];
        stream.Write(bytes);
    }

    internal static void TryDelete(string path)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            catch when (attempt < maxAttempts)
            {
                Thread.Sleep(25 * attempt);
            }
            catch
            {
            }
        }
    }
}
