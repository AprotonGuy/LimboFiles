using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

public sealed class RecoveryReport
{
    public List<string> Messages { get; } = [];
    public int DiscardedImports { get; set; }
    public int CompletedDeletes { get; set; }
    public int PendingDeletes { get; set; }
    public int UnknownFolders { get; set; }
    public int MissingFiles { get; set; }
    public bool HasMessages => Messages.Count > 0;
}

/// <summary>
/// Runs at startup and brings the vault back to a consistent state after a crash or power loss.
/// It only ever deletes LIMBOFILES's own half-finished work; anything it doesn't recognise is reported and kept.
/// </summary>
public sealed class RecoveryService
{
    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;

    internal RecoveryService(VaultPaths paths, ItemRepository items, OperationJournal journal, ILimboLog log)
    {
        _paths = paths;
        _items = items;
        _journal = journal;
        _log = log;
    }

    public RecoveryReport Run()
    {
        var report = new RecoveryReport();

        // 1. Operations that were running when LIMBOFILES stopped.
        foreach (var operation in _journal.GetRunning())
        {
            if (operation.Kind == OperationKind.Replace && operation.ItemId is { } replacedId)
                Try(() => FinishReplace(replacedId));
            _journal.Fail(operation.Id, "Interrupted (LIMBOFILES was closed or crashed).");
        }

        // 2. Interrupted imports: the copy never became Ready, and originals are only removed
        //    after Ready — so discarding the partial copy never loses the user's file.
        foreach (var item in _items.GetByState(ItemState.Importing))
        {
            Try(() => SafeDelete.DeleteFile(_paths.StagingFile(item.Id), _paths.StagingDir));
            Try(() => SafeDelete.DeleteDirectoryTree(_paths.StagingFile(item.Id), _paths.StagingDir));
            Try(() => SafeDelete.DeleteDirectoryTree(_paths.ItemDir(item.Id), _paths.VaultDir));
            _items.Delete(item.Id);
            report.DiscardedImports++;
            report.Messages.Add($"An interrupted import of \"{item.OriginalName}\" was discarded. The original was not changed — import it again if you still need it.");
        }

        // 3. Deletes that didn't finish (locked files, crash): finish them now.
        foreach (var item in _items.GetByState(ItemState.Deleting))
        {
            try
            {
                SafeDelete.DeleteDirectoryTree(_paths.ItemDir(item.Id), _paths.VaultDir);
                SafeDelete.DeleteFile(_paths.ThumbFile(item.Id), _paths.ThumbsDir);
                Models3D.ModelThumbnailKeys.DeleteAllFor(_paths, item.Id);
                _items.Delete(item.Id);
                report.CompletedDeletes++;
            }
            catch (Exception ex)
            {
                report.PendingDeletes++;
                report.Messages.Add($"\"{item.OriginalName}\" is still waiting to be deleted: {ImportService.Describe(ex)}");
                _log.Warn($"Pending delete of {item.Id} failed again: {ex.Message}");
            }
        }

        // 4. Leftover staging files and folders (LIMBOFILES' own temporary copies).
        foreach (var file in SafeEnumerateFiles(_paths.StagingDir))
            Try(() => SafeDelete.DeleteFile(file, _paths.StagingDir));
        foreach (var directory in SafeEnumerateDirectories(_paths.StagingDir))
            Try(() => SafeDelete.DeleteDirectoryTree(directory, _paths.StagingDir));

        // 4b. Half-written extracted files (".limbopart") and extractions that were interrupted.
        var skipLinks = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var directory in SafeEnumerateDirectories(_paths.VaultDir))
        {
            var extracted = Path.Combine(directory, "extracted");
            if (!Directory.Exists(extracted)) continue;
            foreach (var partial in Directory.EnumerateFiles(extracted, "*.limbopart", skipLinks))
                Try(() => SafeDelete.DeleteFile(partial, _paths.VaultDir));
        }
        foreach (var item in _items.GetAll().Where(i => i.ExtractState == ExtractState.Extracting))
        {
            long bytes = 0;
            foreach (var entry in _items.GetEntries(item.Id).Where(e => e.ExtractedPath is not null))
            {
                var path = Path.Combine(_paths.ExtractedDir(item.Id), entry.ExtractedPath!.Replace('/', '\\'));
                if (File.Exists(path)) bytes += new FileInfo(path).Length;
            }
            _items.SetExtractState(item.Id, bytes > 0 ? ExtractState.Extracted : ExtractState.None, bytes);
            _log.Info($"Recovered interrupted extraction of {item.Id}: {bytes} bytes kept.");
        }

        var known = _items.GetAll().ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);

        // 5. Folders in the vault that the database doesn't know: report, never delete.
        foreach (var directory in SafeEnumerateDirectories(_paths.VaultDir))
        {
            var name = Path.GetFileName(directory);
            if (known.ContainsKey(name)) continue;
            report.UnknownFolders++;
            report.Messages.Add($"LIMBOFILES found a folder it doesn't recognise in its vault and left it untouched: {directory}");
            _log.Warn($"Unknown vault folder kept: {directory}");
        }

        // 6. Ready items whose file has disappeared (e.g. removed by another program).
        foreach (var item in known.Values.Where(i => i.State == ItemState.Ready))
        {
            string path;
            try
            {
                path = _paths.OriginalFile(item.Id, item.OriginalName);
            }
            catch (UnsafePathException)
            {
                path = "";
            }

            var exists = item.Kind == ItemKind.Folder ? Directory.Exists(path) : File.Exists(path);
            if (path.Length > 0 && exists) continue;
            if (TryFinishRename(item))
            {
                report.Messages.Add($"A rename of \"{item.OriginalName}\" was interrupted; LIMBOFILES finished it.");
                continue;
            }
            _items.SetState(item.Id, ItemState.Error);
            report.MissingFiles++;
            report.Messages.Add($"The stored file for \"{item.OriginalName}\" is missing from the vault. You can delete this entry.");
            _log.Warn($"Missing file for item {item.Id}: {path}");
        }

        // 7. Thumbnails of items that no longer exist (a regenerable cache).
        foreach (var thumb in SafeEnumerateFiles(_paths.ThumbsDir))
        {
            if (!known.ContainsKey(Path.GetFileNameWithoutExtension(thumb)))
                Try(() => SafeDelete.DeleteFile(thumb, _paths.ThumbsDir));
        }

        Try(() => _journal.PruneFinished(TimeSpan.FromDays(30)));

        if (report.HasMessages)
            _log.Info($"Recovery: {report.DiscardedImports} discarded imports, {report.CompletedDeletes} finished deletes, " +
                      $"{report.PendingDeletes} pending deletes, {report.UnknownFolders} unknown folders, {report.MissingFiles} missing files.");
        return report;
    }

    /// <summary>
    /// A rename renames the stored copy first and then the database. If LIMBOFILES stopped in between, the item's
    /// "original" folder holds exactly one file or folder under another name: take that name (or undo a half-done
    /// capitals-only folder rename).
    /// </summary>
    private bool TryFinishRename(VaultItem item)
    {
        try
        {
            var dir = _paths.OriginalDir(item.Id);
            if (!Directory.Exists(dir)) return false;
            var isFolder = item.Kind == ItemKind.Folder;
            var found = isFolder ? Directory.GetDirectories(dir) : Directory.GetFiles(dir);
            if (found.Length != 1 || Directory.GetFileSystemEntries(dir).Length != 1) return false;

            var name = Path.GetFileName(found[0]);
            if (isFolder && name.EndsWith(".limborename", StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(found[0], _paths.OriginalFile(item.Id, item.OriginalName));
                _log.Info($"Undid an interrupted rename of {item.Id}.");
                return true;
            }
            if (Util.FileNames.Problem(name) is not null) return false;
            var extension = isFolder ? "" : FileCategorizer.NormalizeExtension(name);
            _items.Rename(item.Id, name, extension, isFolder ? item.Category : FileCategorizer.Categorize(extension));
            _log.Info($"Finished an interrupted rename of {item.Id}: '{item.OriginalName}' → '{name}'.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not finish an interrupted rename of {item.Id}: {ex.Message}");
            return false;
        }
    }

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _log.Warn($"Recovery step failed: {ex.Message}");
        }
    }

    /// <summary>A replace that stopped after the swap: the stored copy is whole (File.Replace is atomic), so only its size and picture need updating.</summary>
    private void FinishReplace(string id)
    {
        if (_items.Get(id) is not { IsLinked: false, Kind: ItemKind.File } item) return;
        var original = _paths.OriginalFile(item.Id, item.OriginalName);
        if (!File.Exists(original)) return;
        File.SetAttributes(original, File.GetAttributes(original) | FileAttributes.ReadOnly);
        var size = new FileInfo(original).Length;
        if (size == item.SizeBytes) return;
        _items.MarkReady(id, size, null);
        _items.SetThumbState(id, ThumbState.None);
        SafeDelete.DeleteFile(_paths.ThumbFile(id), _paths.ThumbsDir);
    }

    private static IEnumerable<string> SafeEnumerateFiles(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory) : [];

    private static IEnumerable<string> SafeEnumerateDirectories(string directory) =>
        Directory.Exists(directory) ? Directory.GetDirectories(directory) : [];
}
