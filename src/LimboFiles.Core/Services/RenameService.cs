using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

public sealed record RenameOutcome(bool Renamed, string? Message, VaultItem? Item = null, string? NewPath = null)
{
    public static RenameOutcome Refused(string message) => new(false, message);
}

/// <summary>
/// Renames things. A stored item gets a new name in LIMBOFILES: its stored copy is renamed inside the vault
/// (the vault keeps each copy under its own name) and the database follows. Files shown from a folder on the PC
/// are renamed for real, on disk. Files inside a zip can't be renamed.
/// </summary>
public sealed class RenameService
{
    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;

    internal RenameService(VaultPaths paths, ItemRepository items, OperationJournal journal, ILimboLog log)
    {
        _paths = paths;
        _items = items;
        _journal = journal;
        _log = log;
    }

    /// <summary>True when the new name has a different extension than the old one (worth a warning, like Explorer).</summary>
    public static bool ChangesExtension(string oldName, string newName, bool isFolder) =>
        !isFolder && !string.Equals(FileCategorizer.NormalizeExtension(oldName), FileCategorizer.NormalizeExtension(newName), StringComparison.Ordinal);

    public Task<RenameOutcome> RenameStoredAsync(string id, string newName) => Task.Run(() => RenameStored(id, newName));

    /// <summary>
    /// Disk first, then the database: if LIMBOFILES stops in between, the start-up check finds the copy under
    /// its new name and fixes the database (see <see cref="RecoveryService"/>).
    /// </summary>
    internal RenameOutcome RenameStored(string id, string newName)
    {
        newName = newName.Trim();
        var item = _items.Get(id);
        if (item is null) return RenameOutcome.Refused("This item is no longer in LIMBOFILES.");
        if (item.IsLinked) return RenameOutcome.Refused("This item isn't stored in LIMBOFILES.");
        if (item.State != ItemState.Ready) return RenameOutcome.Refused("This item can't be renamed right now.");
        if (FileNames.Problem(newName) is { } problem) return RenameOutcome.Refused(problem);
        if (newName == item.OriginalName) return new RenameOutcome(true, null, item);

        var isFolder = item.Kind == ItemKind.Folder;
        var extension = isFolder ? "" : FileCategorizer.NormalizeExtension(newName);
        if (item.IsArchive && extension != item.Extension)
            return RenameOutcome.Refused($"The extension of an archive can't be changed (it stays .{item.Extension}).");
        var category = isFolder ? item.Category : FileCategorizer.Categorize(extension);

        var from = _paths.OriginalFile(item.Id, item.OriginalName);
        var to = _paths.OriginalFile(item.Id, newName);
        var operation = _journal.Begin(OperationKind.Rename, id, $"{item.OriginalName} → {newName}");
        try
        {
            Move(from, to, isFolder);
            _items.Rename(id, newName, extension, category);
            if (extension != item.Extension)
            {
                // A different type may need a different picture.
                _items.SetThumbState(id, ThumbState.None);
                SafeDelete.DeleteFile(_paths.ThumbFile(id), _paths.ThumbsDir);
            }
            _journal.Complete(operation);
            _log.Info($"Renamed item {id}: '{item.OriginalName}' → '{newName}'.");
            return new RenameOutcome(true, null, _items.Get(id));
        }
        catch (Exception ex)
        {
            _log.Error($"Rename of item {id} ('{item.OriginalName}') failed", ex);
            _journal.Fail(operation, ex.Message);
            return RenameOutcome.Refused(Describe(ex));
        }
    }

    /// <summary>Renames a real file or folder on the PC (shown from e.g. Downloads) within its own folder.</summary>
    public RenameOutcome RenameOnDisk(string path, string newName)
    {
        newName = newName.Trim();
        if (FileNames.Problem(newName) is { } problem) return RenameOutcome.Refused(problem);
        var isFolder = Directory.Exists(path);
        if (!isFolder && !File.Exists(path)) return RenameOutcome.Refused("The file isn't there any more.");
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(parent)) return RenameOutcome.Refused("A whole drive can't be renamed here.");
        if (isFolder && Linked.LinkedFolder.HoldsStorage(path, _paths))
            return RenameOutcome.Refused("This folder holds LIMBOFILES' own storage, so it can't be renamed from here.");

        var target = Path.Combine(parent, newName);
        if (target == path) return new RenameOutcome(true, null, NewPath: path);
        try
        {
            Move(path, target, isFolder);
            _log.Info($"Renamed '{path}' → '{newName}' on disk.");
            return new RenameOutcome(true, null, NewPath: target);
        }
        catch (Exception ex)
        {
            _log.Warn($"Renaming '{path}' failed: {ex.Message}");
            return RenameOutcome.Refused(Describe(ex));
        }
    }

    /// <summary>Same-folder move. A change in capitals only goes via a temporary name, which Windows needs for folders.</summary>
    private static void Move(string from, string to, bool isFolder)
    {
        var caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(to) || Directory.Exists(to)))
            throw new IOException("Something with that name is already there.");

        if (!isFolder)
        {
            File.Move(from, to);
            return;
        }
        if (caseOnly)
        {
            var temp = from.TrimEnd(Path.DirectorySeparatorChar) + ".limborename";
            Directory.Move(from, temp);
            Directory.Move(temp, to);
            return;
        }
        Directory.Move(from, to);
    }

    private static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Windows didn't allow it (no permission, or the file is read-only on a protected drive).",
        IOException io when io.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) => "The file is in use by another program. Close it and try again.",
        IOException io => io.Message,
        _ => ex.Message,
    };
}
