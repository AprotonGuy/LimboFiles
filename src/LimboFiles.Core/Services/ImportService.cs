using System.Buffers;
using System.Security.Cryptography;
using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

public enum ImportStatus
{
    Imported,
    /// <summary>"Move" was requested: the file is safely in LIMBOFILES but the original could not be removed.</summary>
    ImportedSourceKept,
    /// <summary>Stored, with something worth telling the user (e.g. links inside a folder were skipped).</summary>
    ImportedWithNotes,
    Skipped,
    Failed,
}

public sealed record ImportOutcome(string SourcePath, VaultItem? Item, ImportStatus Status, string? Message);

public sealed record ImportProgress(int Completed, int Total, string? LastFile);

/// <summary>
/// Copies files into the vault safely:
/// DB row (Importing) → stream to Staging with SHA-256 → verify size → move into the item folder
/// → (Move mode: re-verify) → DB row Ready → (Move mode: remove the original).
/// The original is only touched after LIMBOFILES's copy is verified and recorded as Ready.
/// </summary>
public sealed class ImportService
{
    private const int BufferSize = 1 << 20; // 1 MB — files are streamed, never loaded whole.

    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;
    private readonly VaultOptions _options;
    private long _reservedBytes;

    internal ImportService(VaultPaths paths, ItemRepository items, OperationJournal journal, ILimboLog log, VaultOptions options)
    {
        _paths = paths;
        _items = items;
        _journal = journal;
        _log = log;
        _options = options;
    }

    public async Task<IReadOnlyList<ImportOutcome>> ImportAsync(
        IReadOnlyList<string> sources,
        ImportMode mode,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new ImportOutcome[sources.Count];
        var completed = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(Math.Max(1, _options.MaxParallelImports));
        progress?.Report(new ImportProgress(0, sources.Count, null));

        var tasks = new List<Task>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            var index = i;
            var source = sources[i];
            var isDuplicate = !seen.Add(SafeFullPath(source) ?? source);
            tasks.Add(Task.Run(async () =>
            {
                if (isDuplicate)
                {
                    results[index] = new ImportOutcome(source, null, ImportStatus.Skipped, "This file was listed twice; imported once.");
                }
                else
                {
                    try
                    {
                        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        results[index] = Cancelled(source);
                        Report();
                        return;
                    }

                    try
                    {
                        results[index] = await ImportOneAsync(source, mode, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
                Report();

                void Report()
                {
                    var done = Interlocked.Increment(ref completed);
                    progress?.Report(new ImportProgress(done, sources.Count, Path.GetFileName(source)));
                }
            }, CancellationToken.None));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private async Task<ImportOutcome> ImportOneAsync(string source, ImportMode mode, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Cancelled(source);

        var full = SafeFullPath(source);
        if (full is null) return Failed(source, "This is not a valid file path.");
        var isFolder = Directory.Exists(full);
        if (!isFolder && !File.Exists(full)) return Failed(source, "The file no longer exists.");
        // Workspace copies (files edited in other apps) may be imported back; everything else inside LIMBOFILES is skipped.
        if (_paths.Contains(full) && !IsInWorkspace(full)) return Skipped(source, "This is already inside LIMBOFILES.");

        FolderScan? scan = null;
        long size;
        string name;
        if (isFolder)
        {
            var root = new DirectoryInfo(full);
            if (root.Parent is null) return Skipped(source, "A whole drive can't be imported — choose a folder on it.");
            if (root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Skipped(source, "This folder is a link; import the folder it points to instead.");
            if (_paths.Root.StartsWith(Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return Skipped(source, "This folder contains LIMBOFILES' own storage and can't be imported.");
            try
            {
                scan = ScanFolder(root, ct);
            }
            catch (OperationCanceledException)
            {
                return Cancelled(source);
            }
            catch (Exception ex)
            {
                return Failed(source, "LIMBOFILES couldn't read this folder: " + Describe(ex));
            }
            size = scan.TotalBytes;
            name = root.Name;
        }
        else
        {
            var info = new FileInfo(full);
            size = info.Length;
            name = info.Name;
        }

        // Reserve space so parallel imports can't jointly overfill the drive.
        var reservedByOthers = Interlocked.Add(ref _reservedBytes, size) - size;
        try
        {
            var free = GetFreeSpace();
            if (free is { } freeBytes && freeBytes - reservedByOthers < size + _options.FreeSpaceReserveBytes)
            {
                return Failed(source,
                    $"Not enough disk space: needs {SizeFormatter.Format(size)}, " +
                    $"{SizeFormatter.Format(Math.Max(0, freeBytes - reservedByOthers))} free " +
                    $"(LIMBOFILES keeps {SizeFormatter.Format(_options.FreeSpaceReserveBytes)} spare).");
            }

            return await CopyIntoVaultAsync(source, full, name, size, scan, mode, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Add(ref _reservedBytes, -size);
        }
    }

    private async Task<ImportOutcome> CopyIntoVaultAsync(
        string source, string full, string name, long size, FolderScan? scan, ImportMode mode, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N");
        var isFolder = scan is not null;
        var extension = isFolder ? "" : FileCategorizer.NormalizeExtension(name);
        var category = isFolder ? scan!.DominantCategory : FileCategorizer.Categorize(extension);
        var item = new VaultItem(id, name, extension, category, size, null, DateTime.UtcNow, ItemState.Importing,
            !isFolder && category == FileCategory.Archive, ExtractState.None, 0, ThumbState.None, null, null,
            Kind: isFolder ? ItemKind.Folder : ItemKind.File, SourcePath: full,
            IndexState: isFolder ? IndexState.Indexed : IndexState.None);

        _items.Insert(item);
        var operation = _journal.Begin(OperationKind.Import, id, full);

        try
        {
            string? hash = isFolder
                ? await CopyFolderAsync(id, name, scan!, mode, ct).ConfigureAwait(false)
                : await CopyFileAsync(id, full, name, size, mode, ct).ConfigureAwait(false);

            _items.MarkReady(id, size, hash);
            _journal.Complete(operation);
            item = item with { State = ItemState.Ready, Sha256 = hash };
        }
        catch (Exception ex)
        {
            CleanUpFailedImport(id);
            TryRun(() => _items.Delete(id));
            TryRun(() => _journal.Fail(operation, ex.Message));

            if (ex is OperationCanceledException) return Cancelled(source);
            _log.Error($"Import failed for '{full}'", ex);
            return Failed(source, Describe(ex));
        }

        _log.Info($"Imported '{full}' as {id} ({size} bytes, {(isFolder ? $"folder, {scan!.FileCount} files" : "file")}, {mode}).");

        string? note = scan is { SkippedLinks: > 0 }
            ? $"{scan.SkippedLinks} shortcut link(s) inside the folder were skipped (links are never followed)."
            : null;

        if (mode == ImportMode.Move)
        {
            try
            {
                (_options.RemoveSource ?? DefaultRemoveSource)(full);
                _log.Info($"Removed original '{full}' after verified move.");
            }
            catch (Exception ex)
            {
                _log.Warn($"Imported '{full}' but could not remove the original: {ex.Message}");
                return new ImportOutcome(source, item, ImportStatus.ImportedSourceKept,
                    $"Stored in LIMBOFILES, but the original couldn't be removed: {ex.Message}");
            }
        }

        return new ImportOutcome(source, item, note is null ? ImportStatus.Imported : ImportStatus.ImportedWithNotes, note);
    }

    /// <summary>Staging → vault (atomic rename), download mark, verification (Move), read-only.</summary>
    private async Task<string> CopyFileAsync(string id, string full, string name, long size, ImportMode mode, CancellationToken ct)
    {
        var staging = _paths.StagingFile(id);
        var hash = await CopyWithHashAsync(full, staging, size, ct).ConfigureAwait(false);

        Directory.CreateDirectory(_paths.OriginalDir(id));
        var final = PathGuard.EnsureInside(_paths.VaultDir, _paths.OriginalFile(id, name));
        File.Move(staging, final); // same volume: an atomic rename

        ZoneIdentifier.TryCopy(full, final, _log);
        if (mode == ImportMode.Move) await VerifyAsync(final, hash, ct).ConfigureAwait(false);
        MakeReadOnly(final);
        return hash;
    }

    /// <summary>Copies a whole folder tree (structure preserved) and records every entry with its hash.</summary>
    private async Task<string?> CopyFolderAsync(string id, string name, FolderScan scan, ImportMode mode, CancellationToken ct)
    {
        var staging = PathGuard.EnsureInside(_paths.StagingDir, _paths.StagingFile(id));
        Directory.CreateDirectory(staging);

        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in scan.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var target = PathGuard.EnsureInside(_paths.StagingDir, Path.Combine(staging, entry.RelativePath));
            if (entry.Info is DirectoryInfo)
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                hashes[entry.RelativePath] = await CopyWithHashAsync(
                    entry.Info.FullName, target, ((FileInfo)entry.Info).Length, ct).ConfigureAwait(false);
            }
        }

        Directory.CreateDirectory(_paths.OriginalDir(id));
        var final = PathGuard.EnsureInside(_paths.VaultDir, _paths.OriginalFile(id, name));
        Directory.Move(staging, final); // same volume: an atomic rename

        var records = new List<ItemEntry>(scan.Entries.Count);
        foreach (var entry in scan.Entries)
        {
            var stored = Path.Combine(final, entry.RelativePath);
            var hash = hashes.GetValueOrDefault(entry.RelativePath);
            if (entry.Info is FileInfo)
            {
                ZoneIdentifier.TryCopy(entry.Info.FullName, stored, _log);
                if (mode == ImportMode.Move) await VerifyAsync(stored, hash!, ct).ConfigureAwait(false);
                MakeReadOnly(stored);
            }
            records.Add(new ItemEntry(entry.RelativePath.Replace('\\', '/'), entry.Info is DirectoryInfo,
                entry.Info is FileInfo f ? f.Length : 0, entry.Info.LastWriteTimeUtc, hash));
        }
        _items.InsertEntries(id, records);
        return null; // a folder has per-file hashes in the entries table
    }

    internal sealed record FolderEntry(string RelativePath, FileSystemInfo Info);

    internal sealed record FolderScan(List<FolderEntry> Entries, long TotalBytes, int FileCount, int SkippedLinks, FileCategory DominantCategory);

    /// <summary>Lists a folder tree without following links (junctions/symlinks are skipped and counted).</summary>
    internal static FolderScan ScanFolder(DirectoryInfo root, CancellationToken ct)
    {
        var entries = new List<FolderEntry>();
        var categories = new HashSet<FileCategory>();
        long total = 0;
        int files = 0, skipped = 0;
        var options = new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = false, IgnoreInaccessible = false };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var info in pending.Pop().EnumerateFileSystemInfos("*", options))
            {
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    skipped++;
                    continue;
                }
                entries.Add(new FolderEntry(Path.GetRelativePath(root.FullName, info.FullName), info));
                if (info is DirectoryInfo directory)
                {
                    pending.Push(directory);
                }
                else
                {
                    total += ((FileInfo)info).Length;
                    files++;
                    categories.Add(FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(info.Name)));
                }
            }
        }
        var dominant = categories.Count == 1 ? categories.First() : FileCategory.Other;
        return new FolderScan(entries, total, files, skipped, dominant);
    }

    private static async Task VerifyAsync(string path, string expectedHash, CancellationToken ct)
    {
        var check = await HashFileAsync(path, ct).ConfigureAwait(false);
        if (!string.Equals(check, expectedHash, StringComparison.Ordinal))
            throw new IOException($"Verification failed: LIMBOFILES' copy of '{Path.GetFileName(path)}' does not match the original.");
    }

    /// <summary>Vault originals are read-only so no app can save over them by accident.</summary>
    private static void MakeReadOnly(string path) =>
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

    private static void DefaultRemoveSource(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else File.Delete(path);
    }

    private static async Task<string> CopyWithHashAsync(string source, string destination, long expectedSize, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;

            // FileShare.Read: if another program still writes the file (e.g. a download in progress),
            // opening fails with a sharing violation instead of importing half a file.
            await using (var input = new FileStream(source, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                BufferSize = 0,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            }))
            await using (var output = new FileStream(destination, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 0,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                PreallocationSize = expectedSize, // fails fast when the disk is too full
            }))
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    total += read;
                }

                if (total != expectedSize || input.Length != expectedSize)
                    throw new IOException("The file changed while it was being imported (is it still downloading?). Nothing was stored.");

                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = BufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });
        var bytes = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(bytes);
    }

    private void CleanUpFailedImport(string id)
    {
        TryRun(() => SafeDelete.DeleteFile(_paths.StagingFile(id), _paths.StagingDir));
        TryRun(() => SafeDelete.DeleteDirectoryTree(_paths.StagingFile(id), _paths.StagingDir));
        TryRun(() => SafeDelete.DeleteDirectoryTree(_paths.ItemDir(id), _paths.VaultDir));
    }

    private void TryRun(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _log.Warn($"Cleanup step failed: {ex.Message}");
        }
    }

    private long? GetFreeSpace()
    {
        if (_options.FreeSpaceProvider is { } provider) return provider(_paths.Root);
        try
        {
            return new DriveInfo(Path.GetPathRoot(_paths.Root)!).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }

    private bool IsInWorkspace(string fullPath) =>
        fullPath.StartsWith(_paths.SessionsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A short, human explanation of a file error (disk full, file in use, access denied…).</summary>
    public static string Describe(Exception ex)
    {
        const int ErrorSharingViolation = 0x20;
        const int ErrorLockViolation = 0x21;
        const int ErrorHandleDiskFull = 0x27;
        const int ErrorDiskFull = 0x70;

        var code = ex.HResult & 0xFFFF;
        return ex switch
        {
            IOException when code is ErrorDiskFull or ErrorHandleDiskFull =>
                "Not enough disk space to store this file.",
            IOException when code is ErrorSharingViolation or ErrorLockViolation =>
                "The file is in use by another program (it may still be downloading). Try again when it's finished.",
            UnauthorizedAccessException => "Windows denied access to this file.",
            PathTooLongException => "The file path is too long.",
            _ => ex.Message,
        };
    }

    private static ImportOutcome Failed(string source, string message) =>
        new(source, null, ImportStatus.Failed, message);

    private static ImportOutcome Skipped(string source, string message) =>
        new(source, null, ImportStatus.Skipped, message);

    private static ImportOutcome Cancelled(string source) =>
        new(source, null, ImportStatus.Skipped, "Cancelled — nothing was changed.");
}
