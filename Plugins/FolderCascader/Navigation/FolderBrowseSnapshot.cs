using Lertaro.PluginSdk.Helpers;

namespace Lertaro.Plugins.FolderCascader.Navigation;

// A quick-navigation popup owns one snapshot per physical folder for its short-lived session. This
// avoids rescanning and resorting a large folder for every continuation page while preserving the
// directories-first, case-insensitive order the cascade has always exposed.
internal sealed class FolderBrowseSnapshot
{
    internal const int PageSize = 100;
    private readonly IReadOnlyList<FolderEntry> _entries;

    private FolderBrowseSnapshot(IReadOnlyList<FolderEntry> entries) => _entries = entries;

    internal int Count => _entries.Count;

    internal IReadOnlyList<FolderEntry> GetPage(int offset) =>
        offset < 0 || offset >= _entries.Count
            ? Array.Empty<FolderEntry>()
            : _entries.Skip(offset).Take(PageSize).ToList();

    internal static FolderBrowseSnapshot Load(string path) =>
        new(FolderEntry.Read(path));
}
