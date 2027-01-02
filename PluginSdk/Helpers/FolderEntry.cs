using System.IO;
using System.IO.Enumeration;

namespace Lertaro.PluginSdk.Helpers;

// A single directory query supplies the attributes and the name. Keep the parent
// path once per listing, joining it only for rows the user can actually see.
public sealed record FolderEntry(string Name, bool IsDirectory)
{
    public static FolderEntry[] Read(string directory, CancellationToken cancellation = default,
        Action? enumerated = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var entries = new FileSystemEnumerable<FolderEntry>(directory,
            static (ref FileSystemEntry entry) => new(entry.FileName.ToString(), entry.IsDirectory),
            new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = false,
                BufferSize = 64 * 1024
            });
        var result = new List<FolderEntry>();
        foreach (var entry in entries)
        {
            cancellation.ThrowIfCancellationRequested();
            result.Add(entry);
        }
        cancellation.ThrowIfCancellationRequested();
        enumerated?.Invoke();
        result.Sort(static (x, y) =>
        {
            var kind = y.IsDirectory.CompareTo(x.IsDirectory);
            return kind != 0 ? kind : StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
        });
        cancellation.ThrowIfCancellationRequested();
        return result.ToArray();
    }
}
