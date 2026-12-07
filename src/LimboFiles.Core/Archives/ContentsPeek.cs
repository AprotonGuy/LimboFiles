using LimboFiles.Core.Model;

namespace LimboFiles.Core.Archives;

/// <summary>One line of the "In this zip" list in the details panel: a folder (with its files under it) or a file.</summary>
/// <param name="Prefix">While searching: the folder the file is in ("docs/"), shown dimmed before its name.</param>
public sealed record PeekLine(string Path, string Name, bool IsFolder, int Depth, long SizeBytes, int FileCount, string Prefix = "");

/// <summary>The whole contents of an archive or folder item, as the list shown when it is selected (nothing is extracted).</summary>
public sealed record PeekList(IReadOnlyList<PeekLine> Lines, int FileCount, int FolderCount, long TotalBytes, int Hidden);

public static class ContentsPeek
{
    /// <summary>
    /// Folders first, then files, each folder followed by everything inside it (indented). With a search text: only
    /// the files whose name contains it, as a flat list with their folder in front. At most <paramref name="max"/>
    /// lines; <see cref="PeekList.Hidden"/> says how many more there are.
    /// </summary>
    public static PeekList Build(IReadOnlyList<ItemEntry> entries, string? search = null, int max = 2000)
    {
        var files = entries.Where(e => !e.IsDirectory).ToList();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var path = entry.IsDirectory ? entry.Path.TrimEnd('/') : ParentOf(entry.Path);
            while (path.Length > 0 && folders.Add(path)) path = ParentOf(path);
        }

        var lines = new List<PeekLine>();
        var total = 0;
        void Add(PeekLine line)
        {
            total++;
            if (lines.Count < max) lines.Add(line);
        }

        var text = search?.Trim() ?? "";
        if (text.Length > 0)
        {
            foreach (var file in files.Where(f => NameOf(f.Path).Contains(text, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                var parent = ParentOf(file.Path);
                Add(new PeekLine(file.Path, NameOf(file.Path), false, 0, file.SizeBytes, 0, parent.Length > 0 ? parent + "/" : ""));
            }
        }
        else
        {
            var filesByFolder = files.ToLookup(f => ParentOf(f.Path), StringComparer.OrdinalIgnoreCase);
            var foldersByParent = folders.ToLookup(ParentOf, StringComparer.OrdinalIgnoreCase);
            var stats = folders.ToDictionary(f => f, f =>
            {
                var inside = files.Where(x => x.Path.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)).ToList();
                return (Count: inside.Count, Bytes: inside.Sum(x => x.SizeBytes));
            }, StringComparer.OrdinalIgnoreCase);

            void Walk(string folder, int depth)
            {
                foreach (var sub in foldersByParent[folder].OrderBy(NameOf, StringComparer.OrdinalIgnoreCase))
                {
                    Add(new PeekLine(sub, NameOf(sub), true, depth, stats[sub].Bytes, stats[sub].Count));
                    Walk(sub, depth + 1);
                }
                foreach (var file in filesByFolder[folder].OrderBy(f => NameOf(f.Path), StringComparer.OrdinalIgnoreCase))
                    Add(new PeekLine(file.Path, NameOf(file.Path), false, depth, file.SizeBytes, 0));
            }
            Walk("", 0);
        }

        return new PeekList(lines, files.Count, folders.Count, files.Sum(f => f.SizeBytes), total - lines.Count);
    }

    private static string ParentOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash < 0 ? "" : trimmed[..slash];
    }

    private static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }
}
