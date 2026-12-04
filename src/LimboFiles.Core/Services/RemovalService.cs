using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Workspace;

namespace LimboFiles.Core.Services;

/// <summary>Why a working copy is kept when its item is deleted or LIMBOFILES is emptied.</summary>
public enum SessionKeepReason
{
    /// <summary>Not kept: the working copy is removed too.</summary>
    None = 0,
    /// <summary>It holds edits that were never imported back or saved.</summary>
    UnimportedChanges = 1,
    /// <summary>The app that has it open is still running.</summary>
    AppRunning = 2,
    /// <summary>It belongs to an item that is being kept (e.g. a pinned item).</summary>
    ItemKept = 3,
}

public sealed record SessionImpact(WorkspaceSession Session, SessionScan Scan, long Bytes, SessionKeepReason KeepReason)
{
    public bool WillBeRemoved => KeepReason == SessionKeepReason.None;
}

/// <summary>Exactly what a Delete or "Empty LIMBOFILES" will remove and what it keeps — shown to the user before anything happens.</summary>
public sealed record RemovalPlan(IReadOnlyList<VaultItem> Items, IReadOnlyList<VaultItem> KeptItems, IReadOnlyList<SessionImpact> Sessions, bool KeepPinned = false)
{
    public long ItemBytes => Items.Sum(i => i.TotalStoredBytes);
    public IReadOnlyList<SessionImpact> RemovedSessions => Sessions.Where(s => s.WillBeRemoved).ToList();
    public IReadOnlyList<SessionImpact> KeptSessions => Sessions.Where(s => !s.WillBeRemoved).ToList();
    public long SessionBytes => RemovedSessions.Sum(s => s.Bytes);
    public long TotalBytes => ItemBytes + SessionBytes;
    public bool IsEmpty => Items.Count == 0 && RemovedSessions.Count == 0;
}

public sealed record RemovalResult(
    IReadOnlyList<string> DeletedItemIds,
    IReadOnlyList<string> RemovedSessionIds,
    IReadOnlyList<string> KeptSessionIds,
    long BytesFreed,
    IReadOnlyList<string> Problems);

/// <summary>
/// Session-aware deleting. A working copy goes together with its item only when it has no un-imported edits
/// and its app isn't running; otherwise it is kept and reported. Every check is repeated right before removing,
/// so edits made while the confirmation was open are never lost.
/// </summary>
public sealed class RemovalService
{
    private readonly ItemRepository _items;
    private readonly DeleteService _delete;
    private readonly WorkspaceService _workspace;
    private readonly ILimboLog _log;

    internal RemovalService(ItemRepository items, DeleteService delete, WorkspaceService workspace, ILimboLog log)
    {
        _items = items;
        _delete = delete;
        _workspace = workspace;
        _log = log;
    }

    /// <summary>Plan for deleting the given items (and their unchanged, closed working copies).</summary>
    public async Task<RemovalPlan> PlanDeleteAsync(IReadOnlyCollection<string> itemIds, Func<WorkspaceSession, bool> isAppRunning,
        CancellationToken ct = default)
    {
        var ids = itemIds.ToHashSet(StringComparer.Ordinal);
        var items = ids.Select(_items.Get).OfType<VaultItem>().ToList();
        var sessions = _workspace.Sessions.GetAll().Where(s => ids.Contains(s.ItemId)).ToList();
        return new RemovalPlan(items, [], await ImpactsAsync(sessions, _ => false, isAppRunning, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Plan for "Empty LIMBOFILES": every item (optionally except pinned ones) and every working copy that is safe
    /// to remove. Items still being imported are never touched.
    /// </summary>
    public async Task<RemovalPlan> PlanEmptyAsync(bool keepPinned, Func<WorkspaceSession, bool> isAppRunning, CancellationToken ct = default)
    {
        var all = _items.GetAll().Where(i => i.State != ItemState.Importing).ToList();
        var kept = keepPinned ? all.Where(i => i.IsPinned).ToList() : [];
        var keptIds = kept.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var items = all.Where(i => !keptIds.Contains(i.Id)).ToList();
        var impacts = await ImpactsAsync(_workspace.Sessions.GetAll(), s => keptIds.Contains(s.ItemId), isAppRunning, ct).ConfigureAwait(false);
        return new RemovalPlan(items, kept, impacts, keepPinned);
    }

    private async Task<IReadOnlyList<SessionImpact>> ImpactsAsync(IEnumerable<WorkspaceSession> sessions, Func<WorkspaceSession, bool> itemKept,
        Func<WorkspaceSession, bool> isAppRunning, CancellationToken ct)
    {
        var list = new List<SessionImpact>();
        foreach (var session in sessions)
        {
            var scan = await _workspace.ScanAsync(session.Id, ct).ConfigureAwait(false);
            var reason = Reason(session, itemKept, isAppRunning);
            list.Add(new SessionImpact(session, scan, _workspace.SessionBytes(session), reason));
        }
        return list;
    }

    private SessionKeepReason Reason(WorkspaceSession session, Func<WorkspaceSession, bool> itemKept, Func<WorkspaceSession, bool> isAppRunning) =>
        itemKept(session) ? SessionKeepReason.ItemKept
        : _workspace.HasUnimportedChanges(session.Id) ? SessionKeepReason.UnimportedChanges
        : isAppRunning(session) ? SessionKeepReason.AppRunning
        : SessionKeepReason.None;

    /// <summary>Carries out a plan the user confirmed. Working copies are re-checked first; anything changed since is kept.</summary>
    public async Task<RemovalResult> ExecuteAsync(RemovalPlan plan, Func<WorkspaceSession, bool> isAppRunning,
        IProgress<ExportProgress>? progress = null, CancellationToken ct = default)
    {
        var deleted = new List<string>();
        var removedSessions = new List<string>();
        var keptSessions = new List<string>();
        var problems = new List<string>();
        long freed = 0;
        var total = plan.Items.Count + plan.Sessions.Count;
        var done = 0;

        foreach (var impact in plan.Sessions)
        {
            ct.ThrowIfCancellationRequested();
            var id = impact.Session.Id;
            if (!impact.WillBeRemoved || _workspace.Sessions.Get(id) is not { } session)
            {
                if (impact.KeepReason != SessionKeepReason.None) keptSessions.Add(id);
                progress?.Report(new ExportProgress(++done, total));
                continue;
            }
            try
            {
                await _workspace.ScanAsync(id, ct).ConfigureAwait(false);
                if (Reason(session, _ => false, isAppRunning) != SessionKeepReason.None)
                {
                    keptSessions.Add(id);
                    _log.Info($"Working copy {id} changed or was opened since the confirmation — kept.");
                }
                else
                {
                    _workspace.Discard(id);
                    removedSessions.Add(id);
                    freed += impact.Bytes;
                }
            }
            catch (Exception ex)
            {
                keptSessions.Add(id);
                problems.Add($"Working copy of “{impact.Session.DisplayName}”: {ImportService.Describe(ex)}");
            }
            progress?.Report(new ExportProgress(++done, total));
        }

        foreach (var item in plan.Items)
        {
            ct.ThrowIfCancellationRequested();
            // Re-check: never delete something that is being imported or was pinned while the dialog was open
            // when pinned items were meant to be kept.
            var current = _items.Get(item.Id);
            if (current is null)
            {
                progress?.Report(new ExportProgress(++done, total));
                continue;
            }
            if (current.State == ItemState.Importing || plan.KeepPinned && current.IsPinned)
            {
                progress?.Report(new ExportProgress(++done, total));
                continue;
            }
            var outcome = await _delete.DeleteAsync(item.Id).ConfigureAwait(false);
            if (outcome.Deleted)
            {
                deleted.Add(item.Id);
                freed += current.TotalStoredBytes;
            }
            else
            {
                problems.Add($"{current.OriginalName}: {outcome.Message}");
            }
            progress?.Report(new ExportProgress(++done, total));
        }

        _log.Info($"Removed {deleted.Count} item(s) and {removedSessions.Count} working cop(ies); kept {keptSessions.Count} working cop(ies); {problems.Count} problem(s).");
        return new RemovalResult(deleted, removedSessions, keptSessions, freed, problems);
    }
}
