using System.Security.Cryptography;
using LimboFiles.Core.Archives;
using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;
using LimboFiles.Core.Util;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Workspace;

/// <summary>
/// Working copies for other apps. External apps never receive a vault original: LIMBOFILES copies the file —
/// or, for project files like .blend/.fbx/.obj/.gltf, the whole folder or archive so linked textures keep
/// their relative paths — into Workspace\Sessions\{id}. Changes are detected by comparing with a baseline
/// (size, time, SHA-256). Nothing in a session is ever deleted without an explicit request.
/// </summary>
public sealed class WorkspaceService
{
    /// <summary>File types that usually reference other files (textures, libraries) by relative path.</summary>
    private static readonly HashSet<string> ProjectExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "blend", "gltf", "obj", "fbx", "dae", "usd", "usda", "usdc", "max", "ma", "mb", "c4d", "skp", "3ds",
        "spp", "sbs", "sbsar", "uproject", "aep", "prproj", "psb", "kra", "html", "htm",
    };

    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly SessionRepository _sessions;
    private readonly ArchiveService _archives;
    private readonly ImportService _import;
    private readonly ILimboLog _log;
    private readonly Func<string, long?> _freeSpace;
    private readonly long _reserveBytes;

    internal WorkspaceService(VaultPaths paths, ItemRepository items, SessionRepository sessions, ArchiveService archives,
        ImportService import, ILimboLog log, Func<string, long?> freeSpace, long reserveBytes)
    {
        _paths = paths;
        _items = items;
        _sessions = sessions;
        _archives = archives;
        _import = import;
        _log = log;
        _freeSpace = freeSpace;
        _reserveBytes = reserveBytes;
    }

    public SessionRepository Sessions => _sessions;

    /// <summary>Project files inside folders/archives get their whole item copied; everything else just the file.</summary>
    public static WorkspaceScope DefaultScope(VaultItem item, string? entryPath) =>
        entryPath is not null && item.IsBrowsable && ProjectExtensions.Contains(FileCategorizer.NormalizeExtension(entryPath))
            ? WorkspaceScope.WholeItem
            : WorkspaceScope.SingleFile;

    public string SessionPath(WorkspaceSession session) => _paths.SessionDir(session.Id);

    public string MainFilePath(WorkspaceSession session) =>
        PathGuard.EnsureInside(_paths.SessionsDir, Path.Combine(SessionPath(session), session.MainRelativePath.Replace('/', '\\')));

    // ===================== Create =====================

    /// <summary>
    /// Copies an item (or one file inside a folder/archive item) into a new session folder as normal, editable files.
    /// </summary>
    public async Task<WorkspaceSession> CreateAsync(VaultItem item, string? entryPath, WorkspaceScope scope, SessionKind kind,
        CancellationToken ct = default)
    {
        if (item.State != ItemState.Ready) throw new InvalidOperationException("This item isn't available right now.");
        if (entryPath is null) scope = WorkspaceScope.SingleFile;

        var id = Guid.NewGuid().ToString("N");
        var dir = PathGuard.EnsureInside(_paths.SessionsDir, _paths.SessionDir(id));
        Directory.CreateDirectory(dir);
        string mainRelative;
        try
        {
            if (item.Kind == ItemKind.Folder)
            {
                var root = _paths.OriginalFile(item.Id, item.OriginalName);
                if (entryPath is null || scope == WorkspaceScope.WholeItem)
                {
                    CheckSpace(DirectorySize(root));
                    await Task.Run(() => CopyTree(root, Path.Combine(dir, item.OriginalName), dir, ct), ct).ConfigureAwait(false);
                    mainRelative = entryPath is null ? item.OriginalName : $"{item.OriginalName}/{entryPath}";
                }
                else
                {
                    var entry = FindEntry(item, entryPath);
                    var source = _archives.GetEntryFilePath(item, entry) ?? throw new FileNotFoundException("The file is missing from the folder.");
                    CheckSpace(new FileInfo(source).Length);
                    CopyFile(source, Path.Combine(dir, entry.Name), dir);
                    mainRelative = entry.Name;
                }
            }
            else if (item.IsArchive && entryPath is not null)
            {
                var entry = FindEntry(item, entryPath);
                if (scope == WorkspaceScope.WholeItem)
                {
                    await _archives.CopyEntriesToAsync(item, null, dir, _paths.SessionsDir, ct: ct).ConfigureAwait(false);
                    mainRelative = entry.Path;
                }
                else
                {
                    await _archives.CopyEntriesToAsync(item, [entry.Path], dir, _paths.SessionsDir, e => e.Name, ct).ConfigureAwait(false);
                    mainRelative = entry.Name;
                }
            }
            else
            {
                var original = _paths.OriginalFile(item.Id, item.OriginalName);
                CheckSpace(new FileInfo(original).Length);
                await Task.Run(() => CopyFile(original, Path.Combine(dir, item.OriginalName), dir), ct).ConfigureAwait(false);
                mainRelative = item.OriginalName;
            }

            var baseline = await Task.Run(() => Snapshot(dir, ct), ct).ConfigureAwait(false);
            var displayName = entryPath is null ? item.OriginalName : entryPath[(entryPath.LastIndexOf('/') + 1)..];
            var session = new WorkspaceSession(id, item.Id, entryPath, displayName, mainRelative, scope, kind,
                null, null, null, DateTime.UtcNow, DateTime.UtcNow);
            _sessions.Insert(session, baseline.Values);
            _log.Info($"Workspace session {id} for '{displayName}' ({scope}, {baseline.Count} files).");
            return session;
        }
        catch
        {
            TryDelete(dir);
            throw;
        }
    }

    /// <summary>Reuses an earlier drag-out copy of the same file if nobody changed it — avoids piling up copies.</summary>
    public async Task<WorkspaceSession?> FindReusableDragOutAsync(string itemId, string? entryPath, CancellationToken ct = default)
    {
        foreach (var session in _sessions.GetAll().Where(s => s.Kind == SessionKind.DragOut && s.ItemId == itemId && s.EntryPath == entryPath))
        {
            if (!Directory.Exists(SessionPath(session))) continue;
            var scan = await ScanAsync(session.Id, ct).ConfigureAwait(false);
            if (!scan.HasChanges) return session;
        }
        return null;
    }

    public void RecordLaunch(string sessionId, string? appPath, string? appName, int? processId) =>
        _sessions.SetApp(sessionId, appPath, appName, processId);

    // ===================== Change detection =====================

    /// <summary>Compares the session folder with its baseline. Only files whose size or time changed are re-hashed.</summary>
    public async Task<SessionScan> ScanAsync(string sessionId, CancellationToken ct = default)
    {
        var session = _sessions.Get(sessionId) ?? throw new InvalidOperationException("This session no longer exists.");
        var dir = SessionPath(session);
        var previous = _sessions.GetFiles(sessionId).ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);

        var updated = await Task.Run(() =>
        {
            var list = new List<SessionFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (relative, info) in EnumerateFiles(dir))
            {
                ct.ThrowIfCancellationRequested();
                seen.Add(relative);
                var modified = info.LastWriteTimeUtc;
                if (!previous.TryGetValue(relative, out var before))
                {
                    list.Add(new SessionFile(relative, null, 0, info.Length, modified, SessionFileStatus.New));
                    continue;
                }
                if (before.SeenSize == info.Length && before.SeenModifiedUtc == modified && before.Status != SessionFileStatus.Missing)
                {
                    list.Add(before);
                    continue;
                }
                var hash = Hash(info.FullName);
                var status = before.BaselineSha256 is null ? SessionFileStatus.New
                    : hash == before.BaselineSha256 ? (before.Status == SessionFileStatus.ImportedBack ? SessionFileStatus.ImportedBack : SessionFileStatus.Unchanged)
                    : SessionFileStatus.Modified;
                list.Add(before with { SeenSize = info.Length, SeenModifiedUtc = modified, Status = status });
            }
            foreach (var missing in previous.Values.Where(f => !seen.Contains(f.RelativePath) && f.BaselineSha256 is not null))
                list.Add(missing with { Status = SessionFileStatus.Missing });
            return list;
        }, ct).ConfigureAwait(false);

        _sessions.ReplaceFiles(sessionId, updated, DateTime.UtcNow);
        return Summarize(updated);
    }

    public static SessionScan Summarize(IEnumerable<SessionFile> files)
    {
        int unchanged = 0, modified = 0, added = 0, missing = 0;
        foreach (var f in files)
        {
            switch (f.Status)
            {
                case SessionFileStatus.Modified: modified++; break;
                case SessionFileStatus.New: added++; break;
                case SessionFileStatus.Missing: missing++; break;
                default: unchanged++; break;
            }
        }
        return new SessionScan(unchanged, modified, added, missing);
    }

    // ===================== Import back / discard =====================

    /// <summary>
    /// Imports changed or new files from a session as NEW items (the original item is never overwritten).
    /// Imported files are marked so they aren't offered again unless they change once more.
    /// </summary>
    public async Task<IReadOnlyList<ImportOutcome>> ImportChangesAsync(string sessionId, IReadOnlyCollection<string> relativePaths,
        CancellationToken ct = default)
    {
        var session = _sessions.Get(sessionId) ?? throw new InvalidOperationException("This session no longer exists.");
        var dir = SessionPath(session);
        var sources = relativePaths
            .Select(r => PathGuard.EnsureInside(dir, Path.Combine(dir, r.Replace('/', '\\'))))
            .Where(File.Exists)
            .ToList();
        var outcomes = await _import.ImportAsync(sources, ImportMode.Copy, null, ct).ConfigureAwait(false);

        var imported = outcomes.Where(o => o.Item is not null)
            .Select(o => Path.GetRelativePath(dir, o.SourcePath).Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = _sessions.GetFiles(sessionId).Select(f =>
        {
            if (!imported.Contains(f.RelativePath)) return f;
            var full = Path.Combine(dir, f.RelativePath.Replace('/', '\\'));
            var info = new FileInfo(full);
            return f with { BaselineSha256 = Hash(full), BaselineSize = info.Length, SeenSize = info.Length, SeenModifiedUtc = info.LastWriteTimeUtc, Status = SessionFileStatus.ImportedBack };
        }).ToList();
        _sessions.ReplaceFiles(sessionId, files, DateTime.UtcNow);
        _log.Info($"Imported {imported.Count} changed file(s) back from session {sessionId}.");
        return outcomes;
    }

    /// <summary>
    /// After changed files were saved to a permanent folder they count as kept, like imported files:
    /// they no longer block deleting the working copy unless they change again.
    /// </summary>
    public void MarkSaved(string sessionId, IReadOnlyCollection<string> relativePaths)
    {
        var session = _sessions.Get(sessionId) ?? throw new InvalidOperationException("This session no longer exists.");
        var dir = SessionPath(session);
        var saved = relativePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = _sessions.GetFiles(sessionId).Select(f =>
        {
            if (!saved.Contains(f.RelativePath)) return f;
            var full = PathGuard.EnsureInside(dir, Path.Combine(dir, f.RelativePath.Replace('/', '\\')));
            if (!File.Exists(full)) return f;
            var info = new FileInfo(full);
            return f with { BaselineSha256 = Hash(full), BaselineSize = info.Length, SeenSize = info.Length, SeenModifiedUtc = info.LastWriteTimeUtc, Status = SessionFileStatus.ImportedBack };
        }).ToList();
        _sessions.ReplaceFiles(sessionId, files, DateTime.UtcNow);
    }

    /// <summary>True when the session holds edits that were never imported back.</summary>
    public bool HasUnimportedChanges(string sessionId) =>
        _sessions.GetFiles(sessionId).Any(f => f.Status is SessionFileStatus.Modified or SessionFileStatus.New);

    /// <summary>Deletes the session's working copies. Only ever touches Workspace\Sessions\{id}.</summary>
    public void Discard(string sessionId)
    {
        SafeDelete.DeleteDirectoryTree(_paths.SessionDir(sessionId), _paths.SessionsDir);
        _sessions.Delete(sessionId);
        _log.Info($"Workspace session {sessionId} removed.");
    }

    public IReadOnlyList<WorkspaceSession> ForItem(string itemId) => _sessions.GetAll().Where(s => s.ItemId == itemId).ToList();

    public long WorkspaceBytes() => DirectorySize(_paths.SessionsDir);

    public long SessionBytes(WorkspaceSession session) => DirectorySize(SessionPath(session));

    /// <summary>Startup check: forget sessions whose folder is gone; report folders nobody knows (kept).</summary>
    public IReadOnlyList<string> Reconcile()
    {
        var messages = new List<string>();
        var known = _sessions.GetAll();
        foreach (var session in known.Where(s => !Directory.Exists(SessionPath(s))))
            _sessions.Delete(session.Id);
        var ids = known.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_paths.SessionsDir))
        {
            foreach (var directory in Directory.GetDirectories(_paths.SessionsDir).Where(d => !ids.Contains(Path.GetFileName(d))))
            {
                messages.Add($"A workspace folder without a session was left untouched: {directory}");
                _log.Warn($"Unknown workspace folder kept: {directory}");
            }
        }
        return messages;
    }

    // ===================== Helpers =====================

    private ItemEntry FindEntry(VaultItem item, string entryPath) =>
        _archives.GetEntries(item).FirstOrDefault(e => !e.IsDirectory && !e.IsBlocked && string.Equals(e.Path, entryPath, StringComparison.OrdinalIgnoreCase))
        ?? throw new FileNotFoundException($"\"{entryPath}\" isn't in this item.");

    private void CheckSpace(long bytes)
    {
        if (_freeSpace(_paths.Root) is { } free && free - bytes < _reserveBytes)
            throw new IOException($"Not enough disk space for a working copy: needs {SizeFormatter.Format(bytes)}, {SizeFormatter.Format(free)} free.");
    }

    private static void CopyFile(string source, string target, string mustBeInside)
    {
        PathGuard.EnsureInside(mustBeInside, target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: false); // also keeps the download mark (Zone.Identifier)
        File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly); // working copies are editable
    }

    private static void CopyTree(string sourceRoot, string targetRoot, string mustBeInside, CancellationToken ct)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        Directory.CreateDirectory(PathGuard.EnsureInside(mustBeInside, targetRoot));
        foreach (var directory in Directory.EnumerateDirectories(sourceRoot, "*", options))
            Directory.CreateDirectory(PathGuard.EnsureInside(mustBeInside, Path.Combine(targetRoot, Path.GetRelativePath(sourceRoot, directory))));
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            CopyFile(file, Path.Combine(targetRoot, Path.GetRelativePath(sourceRoot, file)), mustBeInside);
        }
    }

    private static Dictionary<string, SessionFile> Snapshot(string dir, CancellationToken ct)
    {
        var map = new Dictionary<string, SessionFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (relative, info) in EnumerateFiles(dir))
        {
            ct.ThrowIfCancellationRequested();
            map[relative] = new SessionFile(relative, Hash(info.FullName), info.Length, info.Length, info.LastWriteTimeUtc, SessionFileStatus.Unchanged);
        }
        return map;
    }

    private static IEnumerable<(string Relative, FileInfo Info)> EnumerateFiles(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var info in new DirectoryInfo(dir).EnumerateFiles("*", options))
            yield return (Path.GetRelativePath(dir, info.FullName).Replace('\\', '/'), info);
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static long DirectorySize(string dir) => EnumerateFiles(dir).Sum(f => f.Info.Length);

    private void TryDelete(string dir)
    {
        try
        {
            SafeDelete.DeleteDirectoryTree(dir, _paths.SessionsDir);
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not remove incomplete session folder '{dir}': {ex.Message}");
        }
    }
}
