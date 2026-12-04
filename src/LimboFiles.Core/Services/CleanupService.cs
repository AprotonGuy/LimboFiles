using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Settings;

namespace LimboFiles.Core.Services;

public sealed record CleanupResult(int Deleted, long BytesFreed, IReadOnlyList<string> Failed);

/// <summary>
/// Optional automatic cleanup (off by default). Only items older than the configured number of days,
/// fully stored (Ready) and NOT pinned are ever considered. Deletion goes through <see cref="DeleteService"/>,
/// so it can only ever touch LIMBOFILES' own storage.
/// </summary>
public sealed class CleanupService(ItemRepository items, DeleteService delete, ILimboLog log)
{
    public IReadOnlyList<VaultItem> FindExpired(LimboSettings settings, DateTime nowUtc)
    {
        if (!settings.AutoCleanupEnabled) return [];
        var cutoff = nowUtc.AddDays(-settings.AutoCleanupDays);
        return items.GetAll()
            .Where(i => i.State == ItemState.Ready && !i.IsPinned && i.ImportedAtUtc < cutoff)
            .OrderBy(i => i.ImportedAtUtc)
            .ToList();
    }

    public async Task<CleanupResult> DeleteAsync(IReadOnlyList<VaultItem> expired)
    {
        var deleted = 0;
        long freed = 0;
        var failed = new List<string>();
        foreach (var item in expired)
        {
            // Re-check right before deleting: the user may have pinned it meanwhile.
            if (items.Get(item.Id) is not { State: ItemState.Ready, IsPinned: false } current) continue;
            var outcome = await delete.DeleteAsync(current.Id).ConfigureAwait(false);
            if (outcome.Deleted)
            {
                deleted++;
                freed += current.TotalStoredBytes;
                log.Info($"Auto-cleanup deleted '{current.OriginalName}' ({current.Id}), imported {current.ImportedAtUtc:u}.");
            }
            else
            {
                failed.Add($"{current.OriginalName}: {outcome.Message}");
            }
        }
        return new CleanupResult(deleted, freed, failed);
    }
}
