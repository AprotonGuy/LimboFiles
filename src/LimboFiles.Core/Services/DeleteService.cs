using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

public sealed record DeleteOutcome(bool Deleted, string? Message);

/// <summary>
/// Permanently removes an item: its whole vault folder (original + any extracted contents),
/// its thumbnail and its database rows. Only paths inside LIMBOFILES can ever be touched.
/// If a file is locked the item stays in the Deleting state and is retried at the next start.
/// </summary>
public sealed class DeleteService
{
    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;

    internal DeleteService(VaultPaths paths, ItemRepository items, OperationJournal journal, ILimboLog log)
    {
        _paths = paths;
        _items = items;
        _journal = journal;
        _log = log;
    }

    public Task<DeleteOutcome> DeleteAsync(string id) => Task.Run(() => DeleteCore(id));

    internal DeleteOutcome DeleteCore(string id)
    {
        var item = _items.Get(id);
        if (item is null) return new DeleteOutcome(false, "This item is no longer in LIMBOFILES.");

        var operation = _journal.Begin(OperationKind.Delete, id, item.OriginalName);
        _items.SetState(id, ItemState.Deleting);
        try
        {
            SafeDelete.DeleteDirectoryTree(_paths.ItemDir(id), _paths.VaultDir);
            SafeDelete.DeleteFile(_paths.ThumbFile(id), _paths.ThumbsDir);
            Models3D.ModelThumbnailKeys.DeleteAllFor(_paths, id);
            _items.Delete(id); // archive_entries rows go with it (ON DELETE CASCADE)
            _journal.Complete(operation);
            _log.Info($"Deleted item {id} ('{item.OriginalName}').");
            return new DeleteOutcome(true, null);
        }
        catch (Exception ex)
        {
            _log.Error($"Delete failed for item {id} ('{item.OriginalName}')", ex);
            _journal.Fail(operation, ex.Message);
            return new DeleteOutcome(false, ImportService.Describe(ex));
        }
    }
}
