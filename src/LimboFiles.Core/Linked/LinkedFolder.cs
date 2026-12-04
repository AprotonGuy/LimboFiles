using System.Security.Cryptography;
using System.Text;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Linked;

/// <summary>
/// A folder on the PC (e.g. Downloads) that LIMBOFILES shows directly — nothing is copied. Its files and sub-folders
/// are read live from disk each time it is opened or fetched. Opening, previewing and dragging use the real files;
/// deleting sends them to the Recycle Bin. A linked folder is never stored as an item in the vault.
/// </summary>
public static class LinkedFolder
{
    /// <summary>Safety cap so a huge tree (a whole drive, node_modules…) can't freeze the browser.</summary>
    public const int MaxEntries = 50_000;

    private static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", ".ds_store" };

    /// <summary>A stable id for a folder path (shaped like an item id, so viewers and thumbnails can key on it).</summary>
    public static string IdFor(string path)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(Normalize(path).ToLowerInvariant()));
        return new Guid(bytes).ToString("N");
    }

    /// <summary>The in-memory stand-in the contents browser works with (never written to the database).</summary>
    public static VaultItem ItemFor(string path)
    {
        var full = Normalize(path);
        var name = Path.GetFileName(full) is { Length: > 0 } n ? n : full;
        return new VaultItem(IdFor(full), name, "", FileCategory.Other, 0, null, DateTime.UtcNow, ItemState.Ready,
            false, ExtractState.None, 0, ThumbState.None, null, null, ItemKind.Linked, false, full);
    }

    /// <summary>
    /// The top level of a linked folder as library items: every file (sorted into Images, Archives, 3D Models… by its
    /// type) and every sub-folder (one folder item, sorted by what's mostly inside, browsable). Nothing is copied.
    /// A file's id includes its size and time, so a changed file gets a fresh thumbnail.
    /// </summary>
    public static IReadOnlyList<VaultItem> ListTopLevel(string root, CancellationToken ct = default)
    {
        var full = Normalize(root);
        if (!Directory.Exists(full)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var items = new List<VaultItem>();
        foreach (var info in new DirectoryInfo(full).EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (SkippedNames.Contains(info.Name)) continue;
            if (info is FileInfo file)
            {
                var extension = FileCategorizer.NormalizeExtension(file.Name);
                items.Add(new VaultItem(IdFor($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}"), file.Name, extension,
                    FileCategorizer.Categorize(extension), file.Length, null, file.LastWriteTimeUtc, ItemState.Ready, false,
                    ExtractState.None, 0, ThumbState.None, null, null, ItemKind.LinkedFile, false, file.FullName));
            }
            else if (info is DirectoryInfo directory && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var (bytes, category) = Measure(directory, ct);
                items.Add(ItemFor(directory.FullName) with { SizeBytes = bytes, Category = category, ImportedAtUtc = directory.LastWriteTimeUtc });
            }
            if (items.Count >= MaxEntries) break;
        }
        return items;
    }

    /// <summary>Total size and the most common file type of a sub-folder (looks at up to 10,000 files to stay quick).</summary>
    private static (long Bytes, FileCategory Category) Measure(DirectoryInfo directory, CancellationToken ct)
    {
        long bytes = 0;
        var counts = new Dictionary<FileCategory, int>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        var seen = 0;
        try
        {
            foreach (var file in directory.EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                bytes += file.Length;
                var category = FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(file.Name));
                counts[category] = counts.GetValueOrDefault(category) + 1;
                if (++seen >= 10_000) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // partly unreadable: use what was counted
        }
        var dominant = counts.Where(c => c.Key != FileCategory.Other).OrderByDescending(c => c.Value).Select(c => (FileCategory?)c.Key).FirstOrDefault();
        return (bytes, dominant ?? FileCategory.Other);
    }

    /// <summary>Why a folder can't be shown, or null when it can.</summary>
    public static string? CheckFolder(string folder, VaultPaths storage)
    {
        string full;
        try
        {
            full = Normalize(folder);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        if (!Directory.Exists(full)) return "That folder doesn't exist (any more).";
        if (Path.GetPathRoot(full) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
            return "A whole drive is too big to show. Choose a folder.";
        if (storage.Contains(full)) return "That folder is inside LIMBOFILES' own storage. Choose a folder outside it.";
        if (storage.Root.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return "That folder contains LIMBOFILES' own storage. Choose a folder that doesn't.";
        return null;
    }

    /// <summary>
    /// Every file and sub-folder below <paramref name="root"/>, as browser entries ("/"-separated relative paths).
    /// Hidden and system files and links (junctions/symlinks) are skipped; unreadable folders are skipped silently.
    /// </summary>
    public static IReadOnlyList<ItemEntry> Enumerate(string root, CancellationToken ct = default)
    {
        var full = Normalize(root);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"The folder “{full}” can't be found — is the drive connected?");
        // One level at a time, so linked sub-folders (junctions/symlinks) are listed but never entered — LIMBOFILES
        // never wanders outside the chosen folder. Files are always listed (OneDrive cloud files count as "links" too).
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var list = new List<ItemEntry>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(full));
        while (pending.Count > 0 && list.Count < MaxEntries)
        {
            ct.ThrowIfCancellationRequested();
            IEnumerable<FileSystemInfo> children;
            try
            {
                children = pending.Pop().EnumerateFileSystemInfos("*", options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue; // unreadable sub-folder: skip it
            }
            foreach (var info in children)
            {
                if (SkippedNames.Contains(info.Name)) continue;
                var relative = Path.GetRelativePath(full, info.FullName).Replace('\\', '/');
                if (info is FileInfo file)
                {
                    list.Add(new ItemEntry(relative, false, file.Length, file.LastWriteTimeUtc, null));
                }
                else if (info is DirectoryInfo directory)
                {
                    list.Add(new ItemEntry(relative, true, 0, directory.LastWriteTimeUtc, null));
                    if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) pending.Push(directory);
                }
                if (list.Count >= MaxEntries) break;
            }
        }
        return list;
    }

    /// <summary>The real path of an entry; refuses anything that would end up outside the linked folder ("..", absolute paths).</summary>
    public static string FullPath(string root, string relative)
    {
        var folder = Normalize(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(folder, relative.Replace('/', '\\'))));
        if (!full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnsafePathException($"Refused: '{relative}' is not inside '{folder}'.");
        return full;
    }

    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
