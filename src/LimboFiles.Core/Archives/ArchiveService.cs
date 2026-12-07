using System.Buffers;
using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;
using LimboFiles.Core.Vault;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace LimboFiles.Core.Archives;

/// <summary>An archive problem explained in words the user can act on.</summary>
public sealed class ArchiveException(string message, Exception? inner = null) : IOException(message, inner);

public sealed record ExtractionPlan(int FileCount, long DeclaredBytes, int BlockedCount, int AlreadyExtracted);

public sealed record ExtractionResult(int Extracted, int Blocked, long BytesWritten, IReadOnlyList<string> Problems, bool Cancelled);

public sealed record ExtractProgress(int Done, int Total, string? Current);

/// <summary>
/// Reads ZIP, 7Z, RAR, TAR and GZ (incl. .tar.gz/.tgz, .bz2, .xz) archives stored in the vault.
/// Listing never extracts anything. Extraction only ever writes inside Vault\{id}\extracted,
/// through <see cref="ArchiveEntrySanitizer"/> and <see cref="PathGuard"/>, counting real bytes
/// against <see cref="ArchiveLimits"/>. No links are ever created and nothing extracted is executed.
/// </summary>
public sealed class ArchiveService
{
    private const string PartialSuffix = ".limbopart";
    private static readonly string[] SequentialSuffixes = [".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz"];

    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;
    private readonly ArchiveLimits _limits;
    private readonly Func<string, long?> _freeSpace;
    private readonly long _reserveBytes;

    internal ArchiveService(VaultPaths paths, ItemRepository items, OperationJournal journal, ILimboLog log,
        ArchiveLimits limits, Func<string, long?> freeSpace, long reserveBytes)
    {
        _paths = paths;
        _items = items;
        _journal = journal;
        _log = log;
        _limits = limits;
        _freeSpace = freeSpace;
        _reserveBytes = reserveBytes;
    }

    public ArchiveLimits Limits => _limits;

    /// <summary>TAR/GZ-style formats can only be read front to back; ZIP/7Z/RAR allow random access.</summary>
    public static bool IsSequentialFormat(VaultItem item) =>
        SequentialSuffixes.Any(s => item.OriginalName.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    // ===================== Listing =====================

    /// <summary>Entries of a folder or archive item; archives are read once and cached in the database.</summary>
    public IReadOnlyList<ItemEntry> GetEntries(VaultItem item, CancellationToken ct = default)
    {
        // A linked folder (e.g. Downloads) is read live from disk — nothing is stored.
        if (item.Kind == ItemKind.Linked) return Linked.LinkedFolder.Enumerate(item.SourcePath!, _paths.Root, ct);
        // An archive shown from a folder is never read in place: the app takes a copy into LIMBOFILES first.
        if (item.Kind == ItemKind.LinkedFile)
            throw new ArchiveException("This archive is shown from a folder on your PC. Open it from the library so LIMBOFILES can take a copy first.");
        if (!item.IsArchive || item.IndexState == IndexState.Indexed) return _items.GetEntries(item.Id);
        if (item.IndexState == IndexState.Failed) throw new ArchiveException(item.IndexError ?? "This archive couldn't be read.");
        return Index(item, ct);
    }

    /// <summary>Reads the archive's file list (no extraction) and stores it. Throws <see cref="ArchiveException"/> for damaged archives.</summary>
    public IReadOnlyList<ItemEntry> Index(VaultItem item, CancellationToken ct = default)
    {
        try
        {
            var raw = ReadRawEntries(item, ct);
            var entries = BuildEntries(raw, FallbackName(item), _limits);
            _items.ReplaceEntries(item.Id, entries);
            _items.SetIndexState(item.Id, IndexState.Indexed, null);
            _log.Info($"Indexed archive {item.Id} ('{item.OriginalName}'): {raw.Count} entries, {entries.Count(e => e.IsBlocked)} blocked.");
            return _items.GetEntries(item.Id);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = ex as ArchiveException ?? new ArchiveException(DescribeArchiveError(item, ex), ex);
            _items.SetIndexState(item.Id, IndexState.Failed, message.Message);
            _log.Warn($"Could not index archive {item.Id} ('{item.OriginalName}'): {ex.Message}");
            throw message;
        }
    }

    internal sealed record RawEntry(string? Key, bool IsDirectory, long Size, long Packed, DateTime? Modified, bool IsEncrypted, string? LinkTarget);

    /// <summary>
    /// The file list for the details panel when an archive or folder is selected. A zip shown from a folder on the PC
    /// (e.g. Downloads) is only read where it is — read-only, sharing it with other programs — and nothing is stored;
    /// opening it still takes a copy first, as before.
    /// </summary>
    public IReadOnlyList<ItemEntry> PeekEntries(VaultItem item, CancellationToken ct = default)
    {
        if (!item.IsLinkedArchive) return GetEntries(item, ct);
        using var stream = new FileStream(item.SourcePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
        return BuildEntries(ReadRawEntries(item, ct, stream), FallbackName(item), _limits);
    }

    private List<RawEntry> ReadRawEntries(VaultItem item, CancellationToken ct, Stream? source = null)
    {
        var list = new List<RawEntry>();
        using var owned = source is null ? OpenArchiveFile(item) : null;
        var stream = source ?? owned!;

        void Add(IEntry entry)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Count >= _limits.MaxEntries)
                throw new ArchiveException($"This archive lists more than {_limits.MaxEntries:N0} files. LIMBOFILES refuses it as a safety measure.");
            list.Add(new RawEntry(entry.Key, entry.IsDirectory, entry.Size, entry.CompressedSize,
                entry.LastModifiedTime?.ToUniversalTime(), entry.IsEncrypted,
                string.IsNullOrEmpty(entry.LinkTarget) ? null : entry.LinkTarget));
        }

        if (IsSequentialFormat(item))
        {
            using var reader = ReaderFactory.OpenReader(stream, Options());
            while (reader.MoveToNextEntry()) Add(reader.Entry);
        }
        else
        {
            using var archive = ArchiveFactory.OpenArchive(stream, Options());
            var expected = ExpectedType(item);
            if (expected is not null && archive.Type != expected)
                throw new ArchiveException($"This file is named .{item.Extension} but isn't really a {item.Extension.ToUpperInvariant()} archive " +
                                           $"(it looks like {archive.Type}). It may be damaged or disguised, so LIMBOFILES won't open it.");
            foreach (var entry in archive.Entries) Add(entry);
        }

        if (list.Count == 0)
            throw new ArchiveException($"This {item.Extension.ToUpperInvariant()} archive is empty, damaged, or not really an archive.");
        return list;
    }

    /// <summary>Sanitises names, blocks dangerous entries, renames collisions and adds implied folders.</summary>
    internal static List<ItemEntry> BuildEntries(IReadOnlyList<RawEntry> raw, string fallbackName, ArchiveLimits limits)
    {
        var result = new List<ItemEntry>();
        var directories = new Dictionary<string, RawEntry?>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(RawEntry Raw, string Key, string? Path, string? Reason)>();

        foreach (var entry in raw)
        {
            var key = string.IsNullOrEmpty(entry.Key) && raw.Count == 1 ? fallbackName : entry.Key ?? "";
            var sanitized = ArchiveEntrySanitizer.Sanitize(key);
            var reason = sanitized.RejectedReason;
            if (reason is null && entry.LinkTarget is not null) reason = "Link entry — LIMBOFILES never creates links.";
            if (reason is null && entry.IsEncrypted) reason = "Password-protected — not supported yet.";
            if (reason is null && !entry.IsDirectory && entry.Packed > 0 && entry.Size > limits.SuspiciousSizeBytes
                && entry.Size / (double)entry.Packed > limits.MaxCompressionRatio)
                reason = "Suspicious compression ratio — possible archive bomb.";

            if (sanitized.Path is { } path && reason is null)
            {
                if (entry.IsDirectory) directories.TryAdd(path, entry);
                AddParents(path, directories);
            }
            candidates.Add((entry, key, sanitized.Path, reason));
        }

        var usedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blockedNumber = 0;
        foreach (var (entry, key, path, reason) in candidates)
        {
            if (entry.IsDirectory && reason is null) continue;

            if (reason is not null || path is null)
            {
                // Shown (and explained) at the top level under a display-only name; never written to disk.
                blockedNumber++;
                var display = $"⚠ {key.Replace('/', '∕').Replace('\\', '∕')}";
                if (string.IsNullOrWhiteSpace(key)) display = $"⚠ unnamed entry {blockedNumber}";
                while (!usedFiles.Add(display)) display += "′";
                result.Add(new ItemEntry(display, false, Math.Max(0, entry.Size), entry.Modified, null, key,
                    Math.Max(0, entry.Packed), reason ?? "Unsafe name."));
                continue;
            }

            var finalPath = path;
            for (var n = 2; directories.ContainsKey(finalPath) || usedFiles.Contains(finalPath); n++)
                finalPath = ArchiveEntrySanitizer.WithSuffix(path, n);
            usedFiles.Add(finalPath);
            result.Add(new ItemEntry(finalPath, false, Math.Max(0, entry.Size), entry.Modified, null, key, Math.Max(0, entry.Packed)));
        }

        foreach (var (path, entry) in directories)
            result.Add(new ItemEntry(path, true, 0, entry?.Modified, null, entry?.Key));
        return result;
    }

    private static void AddParents(string path, Dictionary<string, RawEntry?> directories)
    {
        for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
            directories.TryAdd(path[..slash], null);
    }

    // ===================== Extraction =====================

    public ExtractionPlan Plan(VaultItem item, IReadOnlyCollection<string>? selection)
    {
        var selected = SelectFiles(GetEntries(item), selection);
        var pending = selected.Where(e => !e.IsBlocked && !IsExtractedOnDisk(item, e)).ToList();
        return new ExtractionPlan(pending.Count, pending.Sum(e => e.SizeBytes), selected.Count(e => e.IsBlocked),
            selected.Count(e => IsExtractedOnDisk(item, e)));
    }

    /// <summary>
    /// Extracts the selected entries (folders include everything below them; null = whole archive)
    /// into the item's own extracted folder. Already-extracted files are skipped.
    /// </summary>
    public async Task<ExtractionResult> ExtractAsync(VaultItem item, IReadOnlyCollection<string>? selection,
        IProgress<ExtractProgress>? progress = null, CancellationToken ct = default)
    {
        if (!item.IsArchive) throw new InvalidOperationException("Only archives can be extracted.");

        var entries = GetEntries(item, ct);
        var selected = SelectFiles(entries, selection);
        var blocked = selected.Count(e => e.IsBlocked);
        var todo = selected.Where(e => !e.IsBlocked && !IsExtractedOnDisk(item, e)).ToList();
        var problems = new List<string>(); // blocked files are reported via ExtractionResult.Blocked, not as problems
        if (todo.Count == 0) return new ExtractionResult(0, blocked, 0, problems, false);

        var declared = todo.Sum(e => e.SizeBytes);
        if (item.ExtractedBytes + declared > _limits.MaxTotalBytes)
            throw new ArchiveException($"Extracting would exceed LIMBOFILES' limit of {SizeFormatter.Format(_limits.MaxTotalBytes)} per archive.");
        if (_freeSpace(_paths.Root) is { } free && free - declared < _reserveBytes)
            throw new ArchiveException($"Not enough disk space: extracting needs about {SizeFormatter.Format(declared)}, {SizeFormatter.Format(free)} free.");

        var byKey = new Dictionary<string, Queue<ItemEntry>>(StringComparer.Ordinal);
        foreach (var entry in todo)
        {
            if (entry.SourceKey is not { } key) continue;
            if (!byKey.TryGetValue(key, out var queue)) byKey[key] = queue = new Queue<ItemEntry>();
            queue.Enqueue(entry);
        }

        var operation = _journal.Begin(OperationKind.Extract, item.Id, $"{todo.Count} files");
        _items.SetExtractState(item.Id, ExtractState.Extracting, item.ExtractedBytes);
        PathGuard.EnsureInside(_paths.VaultDir, _paths.ExtractedDir(item.Id));
        Directory.CreateDirectory(_paths.ExtractedDir(item.Id));

        var done = new List<(string, string)>();
        var counter = new ByteCounter();
        var remaining = todo.Count;
        var cancelled = false;
        var archivePath = ArchivePath(item);
        var fallback = FallbackName(item);

        try
        {
            await Task.Run(() =>
            {
                using var stream = OpenArchiveFile(item);
                ForEachFileEntry(item, stream,
                    entry => byKey.TryGetValue(KeyOf(entry, fallback), out var queue) && queue.Count > 0,
                    (entry, open) =>
                    {
                        var target = byKey[KeyOf(entry, fallback)].Dequeue();
                        remaining--;
                        try
                        {
                            WriteEntry(open, ExtractedFile(item, target.Path), _paths.VaultDir, target, archivePath, counter, readOnly: true, ct);
                            done.Add((target.Path, target.Path));
                            progress?.Report(new ExtractProgress(done.Count, todo.Count, target.Name));
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (StopExtractionException ex)
                        {
                            problems.Add($"{target.Path}: {ex.Message}");
                            throw;
                        }
                        catch (Exception ex)
                        {
                            problems.Add($"{target.Path}: {DescribeEntryError(ex)}");
                        }
                    },
                    () => remaining == 0, ct);
            }, ct);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (StopExtractionException)
        {
            // already reported
        }
        catch (Exception ex)
        {
            problems.Add(DescribeArchiveError(item, ex));
            _log.Warn($"Extraction from {item.Id} stopped: {ex.Message}");
        }
        finally
        {
            if (done.Count > 0) _items.MarkEntriesExtracted(item.Id, done);
            var total = item.ExtractedBytes + counter.Total;
            _items.SetExtractState(item.Id, total > 0 ? ExtractState.Extracted : ExtractState.None, total);
            if (problems.Count == 0 && !cancelled) _journal.Complete(operation);
            else _journal.Fail(operation, cancelled ? "Cancelled" : string.Join(" | ", problems.Take(5)));
        }

        if (!cancelled && remaining > 0 && problems.Count == 0)
            problems.Add($"{remaining} file(s) were not found while reading the archive — it may be damaged.");

        _log.Info($"Extracted {done.Count}/{todo.Count} files ({counter.Total} bytes) from {item.Id}{(cancelled ? " (cancelled)" : "")}.");
        return new ExtractionResult(done.Count, blocked, counter.Total, problems, cancelled);
    }

    private void WriteEntry(Func<Stream> open, string target, string mustBeInside, ItemEntry entry, string archivePath,
        ByteCounter counter, bool readOnly, CancellationToken ct)
    {
        PathGuard.EnsureInside(mustBeInside, target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        PathGuard.EnsureInside(mustBeInside, target); // re-check now that parent folders exist
        if (File.Exists(target)) return;

        var temp = target + PartialSuffix;
        var limit = entry.SizeBytes > 0 ? entry.SizeBytes : _limits.MaxUnknownEntryBytes;
        long written = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            using (var input = open())
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    written += read;
                    if (written > limit)
                        throw new IOException(entry.SizeBytes > 0
                            ? "The file is bigger than the archive claims — stopped (possible archive bomb)."
                            : $"The file grew beyond {SizeFormatter.Format(limit)} — stopped (possible archive bomb).");
                    if (counter.Total + written > _limits.MaxTotalBytes)
                        throw new StopExtractionException($"Stopped: more than {SizeFormatter.Format(_limits.MaxTotalBytes)} would be extracted (possible archive bomb).");
                    if (written % (64L << 20) < read && _freeSpace(_paths.Root) is { } free && free < _reserveBytes)
                        throw new StopExtractionException("Stopped: the disk is almost full.");
                    output.Write(buffer, 0, read);
                }
            }

            if (entry.SizeBytes > 0 && written != entry.SizeBytes)
                throw new IOException("The file is shorter than the archive claims — the archive may be damaged.");

            File.Move(temp, target);
            ZoneIdentifier.TryCopy(archivePath, target, _log);
            if (readOnly) File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.ReadOnly);
            counter.Total += written;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Writes selected entries (null = all) as normal, editable files under <paramref name="targetRoot"/>
    /// (which must be inside <paramref name="mustBeInside"/>), keeping their folder structure — used for
    /// Workspace copies. Files already extracted are copied from disk instead of decompressed again.
    /// </summary>
    public async Task<int> CopyEntriesToAsync(VaultItem item, IReadOnlyCollection<string>? selection, string targetRoot,
        string mustBeInside, Func<ItemEntry, string>? relativeTarget = null, CancellationToken ct = default)
    {
        var files = SelectFiles(GetEntries(item, ct), selection).Where(e => !e.IsBlocked).ToList();
        var declared = files.Sum(e => e.SizeBytes);
        if (_freeSpace(_paths.Root) is { } free && free - declared < _reserveBytes)
            throw new ArchiveException($"Not enough disk space: needs about {SizeFormatter.Format(declared)}, {SizeFormatter.Format(free)} free.");

        string TargetOf(ItemEntry e) => Path.Combine(targetRoot, (relativeTarget?.Invoke(e) ?? e.Path).Replace('/', '\\'));
        var counter = new ByteCounter();
        var written = 0;
        var pending = new Dictionary<string, Queue<ItemEntry>>(StringComparer.Ordinal);
        foreach (var entry in files)
        {
            if (GetEntryFilePath(item, entry) is { } onDisk)
            {
                var target = PathGuard.EnsureInside(mustBeInside, TargetOf(entry));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(onDisk, target, overwrite: false);
                File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
                written++;
            }
            else if (entry.SourceKey is { } key)
            {
                if (!pending.TryGetValue(key, out var queue)) pending[key] = queue = new Queue<ItemEntry>();
                queue.Enqueue(entry);
            }
        }
        if (pending.Count == 0) return written;

        var archivePath = ArchivePath(item);
        var fallback = FallbackName(item);
        var remaining = pending.Values.Sum(q => q.Count);
        await Task.Run(() =>
        {
            using var stream = OpenArchiveFile(item);
            ForEachFileEntry(item, stream,
                e => pending.TryGetValue(KeyOf(e, fallback), out var q) && q.Count > 0,
                (e, open) =>
                {
                    var entry = pending[KeyOf(e, fallback)].Dequeue();
                    remaining--;
                    WriteEntry(open, TargetOf(entry), mustBeInside, entry, archivePath, counter, readOnly: false, ct);
                    written++;
                },
                () => remaining == 0, ct);
        }, ct).ConfigureAwait(false);
        return written;
    }

    // ===================== Preview & paths =====================

    /// <summary>
    /// Reads one file from the archive into memory for previewing (no extraction). Null when it's blocked,
    /// a folder, or larger than <see cref="ArchiveLimits.MaxPreviewBytes"/>.
    /// </summary>
    public byte[]? ReadEntryBytes(VaultItem item, ItemEntry entry, CancellationToken ct = default)
    {
        if (entry.IsBlocked || entry.IsDirectory || entry.SizeBytes > _limits.MaxPreviewBytes) return null;
        if (GetEntryFilePath(item, entry) is { } onDisk) return File.ReadAllBytes(onDisk);
        if (!item.IsArchive || entry.SourceKey is null) return null;

        byte[]? result = null;
        var fallback = FallbackName(item);
        using var stream = OpenArchiveFile(item);
        ForEachFileEntry(item, stream,
            e => result is null && KeyOf(e, fallback) == entry.SourceKey,
            (_, open) =>
            {
                using var input = open();
                using var memory = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (memory.Length + read > _limits.MaxPreviewBytes) return;
                    memory.Write(buffer, 0, read);
                }
                result = memory.ToArray();
            },
            () => result is not null, ct);
        return result;
    }

    /// <summary>Real file on disk for an entry: inside a folder item, or an already-extracted archive file.</summary>
    public string? GetEntryFilePath(VaultItem item, ItemEntry entry)
    {
        if (entry.IsBlocked || entry.IsDirectory) return null;
        if (item.Kind == ItemKind.Linked)
        {
            var real = Linked.LinkedFolder.FullPath(item.SourcePath!, entry.Path);
            return File.Exists(real) ? real : null;
        }
        if (item.Kind == ItemKind.Folder)
        {
            var path = PathGuard.EnsureInside(_paths.VaultDir,
                Path.Combine(_paths.OriginalFile(item.Id, item.OriginalName), entry.Path.Replace('/', '\\')));
            return File.Exists(path) ? path : null;
        }
        return IsExtractedOnDisk(item, entry) ? ExtractedFile(item, entry.ExtractedPath!) : null;
    }

    /// <summary>Removes everything extracted from an archive; the archive itself stays.</summary>
    public long ClearExtracted(VaultItem item)
    {
        var freed = item.ExtractedBytes;
        SafeDelete.DeleteDirectoryTree(_paths.ExtractedDir(item.Id), _paths.VaultDir);
        _items.ClearExtractedMarks(item.Id);
        _items.SetExtractState(item.Id, ExtractState.None, 0);
        _log.Info($"Cleared extracted files of {item.Id} ({freed} bytes).");
        return freed;
    }

    // ===================== Helpers =====================

    private static List<ItemEntry> SelectFiles(IReadOnlyList<ItemEntry> entries, IReadOnlyCollection<string>? selection)
    {
        var files = entries.Where(e => !e.IsDirectory);
        if (selection is null) return files.ToList();
        return files.Where(e => selection.Any(s =>
            string.Equals(e.Path, s, StringComparison.OrdinalIgnoreCase)
            || e.Path.StartsWith(s + "/", StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private bool IsExtractedOnDisk(VaultItem item, ItemEntry entry) =>
        entry.ExtractedPath is { } rel && File.Exists(ExtractedFile(item, rel));

    private string ExtractedFile(VaultItem item, string relativePath) =>
        PathGuard.EnsureInside(_paths.VaultDir, Path.Combine(_paths.ExtractedDir(item.Id), relativePath.Replace('/', '\\')));

    private string ArchivePath(VaultItem item) => _paths.OriginalFile(item.Id, item.OriginalName);

    private Stream OpenArchiveFile(VaultItem item) =>
        new FileStream(ArchivePath(item), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);

    private static ReaderOptions Options() => new() { LeaveStreamOpen = true };

    /// <summary>The archive format a random-access file must really be, judging by its extension.</summary>
    private static ArchiveType? ExpectedType(VaultItem item) => item.Extension switch
    {
        "zip" => ArchiveType.Zip,
        "7z" => ArchiveType.SevenZip,
        "rar" => ArchiveType.Rar,
        _ => null,
    };

    /// <summary>A plain .gz has a single entry that may carry no name: use the archive name minus ".gz".</summary>
    private static string FallbackName(VaultItem item)
    {
        var name = Path.GetFileNameWithoutExtension(item.OriginalName);
        return string.IsNullOrWhiteSpace(name) ? "content" : name;
    }

    private static string KeyOf(IEntry entry, string fallback) => string.IsNullOrEmpty(entry.Key) ? fallback : entry.Key;

    /// <summary>
    /// Visits file entries in archive order. Solid and stream formats are read front to back
    /// (the only efficient way); other archives use random access.
    /// </summary>
    private static void ForEachFileEntry(VaultItem item, Stream stream, Func<IEntry, bool> wants,
        Action<IEntry, Func<Stream>> handle, Func<bool> finished, CancellationToken ct)
    {
        void Walk(IReader reader)
        {
            while (!finished() && reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                if (!entry.IsDirectory && wants(entry)) handle(entry, reader.OpenEntryStream);
            }
        }

        if (IsSequentialFormat(item))
        {
            using var reader = ReaderFactory.OpenReader(stream, Options());
            Walk(reader);
            return;
        }

        using var archive = ArchiveFactory.OpenArchive(stream, Options());
        if (archive.IsSolid)
        {
            using var reader = archive.ExtractAllEntries();
            Walk(reader);
            return;
        }

        foreach (var entry in archive.Entries)
        {
            if (finished()) break;
            ct.ThrowIfCancellationRequested();
            if (!entry.IsDirectory && wants(entry)) handle(entry, entry.OpenEntryStream);
        }
    }

    internal static string DescribeArchiveError(VaultItem item, Exception ex)
    {
        if (ex is ArchiveException) return ex.Message;
        var kind = item.Extension.Length > 0 ? item.Extension.ToUpperInvariant() : "archive";
        var message = ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
            ? "This archive is password-protected, which LIMBOFILES doesn't support yet."
            : $"LIMBOFILES couldn't read this {kind}. It may be damaged, incomplete, or not really a {kind} file.";
        return $"{message} ({ex.GetType().Name}: {ex.Message})";
    }

    private static string DescribeEntryError(Exception ex) =>
        ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
            ? "password-protected (not supported yet)"
            : ex.Message;

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not remove partial file '{path}': {ex.Message}");
        }
    }

    private sealed class ByteCounter
    {
        public long Total;
    }

    private sealed class StopExtractionException(string message) : IOException(message);
}
