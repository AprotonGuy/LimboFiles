using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

public sealed record ReplaceOutcome(bool Replaced, string? Message, VaultItem? Item = null)
{
    public static ReplaceOutcome Refused(string message) => new(false, message);
}

/// <summary>
/// Puts a new version of a stored file in place of its vault copy (e.g. an edited photo with "Replace original").
/// The new file is first copied next to the vault (staging) and then swapped in with one atomic File.Replace,
/// so the stored copy is never half-written. Name, star, pins and groups stay; size, hash and thumbnail are updated.
/// </summary>
public sealed class ReplaceService
{
    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;

    internal ReplaceService(VaultPaths paths, ItemRepository items, OperationJournal journal, ILimboLog log)
    {
        _paths = paths;
        _items = items;
        _journal = journal;
        _log = log;
    }

    public Task<ReplaceOutcome> ReplaceStoredFileAsync(string id, string newFile) => Task.Run(() => ReplaceStoredFile(id, newFile));

    internal async Task<ReplaceOutcome> ReplaceStoredFile(string id, string newFile)
    {
        var item = _items.Get(id);
        if (item is null) return ReplaceOutcome.Refused("This item is no longer in LIMBOFILES.");
        if (item.IsLinked || item.Kind != ItemKind.File) return ReplaceOutcome.Refused("Only a single file stored in LIMBOFILES can be replaced.");
        if (item.IsArchive) return ReplaceOutcome.Refused("An archive can't be replaced this way.");
        if (item.State != ItemState.Ready) return ReplaceOutcome.Refused("This item can't be changed right now.");
        if (!File.Exists(newFile)) return ReplaceOutcome.Refused("The new version couldn't be found.");

        var original = _paths.OriginalFile(item.Id, item.OriginalName);
        if (!File.Exists(original)) return ReplaceOutcome.Refused("The stored copy is missing.");
        var staging = PathGuard.EnsureInside(_paths.StagingDir, Path.Combine(_paths.StagingDir, item.Id + ".replace"));
        var operation = _journal.Begin(OperationKind.Replace, id, item.OriginalName);
        try
        {
            Directory.CreateDirectory(_paths.StagingDir);
            File.Copy(newFile, staging, overwrite: true);
            File.SetAttributes(staging, FileAttributes.Normal);
            var size = new FileInfo(staging).Length;
            var hash = await ImportService.HashFileAsync(staging, CancellationToken.None).ConfigureAwait(false);

            File.SetAttributes(original, File.GetAttributes(original) & ~FileAttributes.ReadOnly);
            File.Replace(staging, original, destinationBackupFileName: null);
            File.SetAttributes(original, File.GetAttributes(original) | FileAttributes.ReadOnly);

            _items.MarkReady(id, size, hash);
            _items.SetThumbState(id, ThumbState.None);
            SafeDelete.DeleteFile(_paths.ThumbFile(id), _paths.ThumbsDir);
            _journal.Complete(operation);
            _log.Info($"Replaced the stored copy of item {id} ('{item.OriginalName}', {size:N0} bytes).");
            return new ReplaceOutcome(true, null, _items.Get(id));
        }
        catch (Exception ex)
        {
            _log.Error($"Replacing item {id} ('{item.OriginalName}') failed", ex);
            _journal.Fail(operation, ex.Message);
            try
            {
                if (File.Exists(original)) File.SetAttributes(original, File.GetAttributes(original) | FileAttributes.ReadOnly);
                SafeDelete.DeleteFile(staging, _paths.StagingDir);
            }
            catch
            {
                // Leftovers in staging are removed by the next start-up check.
            }
            return ReplaceOutcome.Refused(ImportService.Describe(ex));
        }
    }
}
