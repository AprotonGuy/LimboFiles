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
            _journal.Fail(operation.Id, "Interrupted (LIMBOFILES was closed or crashed).");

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

    private static IEnumerable<string> SafeEnumerateFiles(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory) : [];

    private static IEnumerable<string> SafeEnumerateDirectories(string directory) =>
        Directory.Exists(directory) ? Directory.GetDirectories(directory) : [];
}
