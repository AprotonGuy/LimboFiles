using System.Security.Cryptography;
using LimboFiles.Core.Archives;
using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

/// <summary>What a Save produced.</summary>
/// <param name="SavedPaths">Top-level files/folders created in the destination.</param>
public sealed record ExportResult(
    string Destination,
    IReadOnlyList<string> SavedPaths,
    int Files,
    long Bytes,
    IReadOnlyList<string> Problems,
    bool Cancelled)
{
    /// <summary>Everything was copied and verified.</summary>
    public bool IsComplete => Problems.Count == 0 && !Cancelled && SavedPaths.Count > 0;
}

public sealed record ExportProgress(int Done, int Total);

/// <summary>
/// "Save": copies an item — or files inside it, or files from a working copy — to a folder the user picked.
/// Every file is written to a temporary name, re-read and compared (SHA-256) with the source before it gets its
/// real name. Existing files are never overwritten: name clashes get " (2)", " (3)", …
/// Saving never removes anything from LIMBOFILES; that is a separate, explicit choice.
/// </summary>
public sealed class ExportService
{
    private const string TempSuffix = ".limbosave";

    private readonly VaultPaths _paths;
    private readonly ItemRepository _items;
    private readonly ArchiveService _archives;
    private readonly OperationJournal _journal;
    private readonly ILimboLog _log;

    internal ExportService(VaultPaths paths, ItemRepository items, ArchiveService archives, OperationJournal journal, ILimboLog log)
    {
        _paths = paths;
        _items = items;
        _archives = archives;
        _journal = journal;
        _log = log;
    }

    private sealed record Job(string Source, string Relative, string? ExpectedSha256);

    /// <summary>
    /// Saves a whole item (<paramref name="entryPaths"/> null) or the selected files/folders inside a folder or
    /// archive item. Selected entries are saved with the structure below their own parent folder.
    /// </summary>
    public async Task<ExportResult> SaveItemAsync(VaultItem item, IReadOnlyCollection<string>? entryPaths, string destination,
        IProgress<ExportProgress>? progress = null, CancellationToken ct = default)
    {
        if (item.State != ItemState.Ready) throw new InvalidOperationException("This item isn't available right now.");
        destination = CheckDestination(destination);

        var operation = _journal.Begin(OperationKind.Export, item.Id, $"{item.OriginalName} → {destination}");
        string? staging = null;
        try
        {
            var jobs = new List<Job>();
            var folders = new List<string>();
            if (entryPaths is null || !item.IsBrowsable)
            {
                if (item.Kind == ItemKind.Folder)
                {
                    var root = _paths.OriginalFile(item.Id, item.OriginalName);
                    folders.Add(item.OriginalName);
                    foreach (var entry in _archives.GetEntries(item, ct).Where(e => !e.IsBlocked))
                    {
                        if (entry.IsDirectory)
                            folders.Add($"{item.OriginalName}/{entry.Path}");
                        else
                            jobs.Add(new Job(
                                PathGuard.EnsureInside(_paths.VaultDir, Path.Combine(root, entry.Path.Replace('/', '\\'))),
                                $"{item.OriginalName}/{entry.Path}", entry.Sha256));
                    }
                }
                else
                {
                    jobs.Add(new Job(_paths.OriginalFile(item.Id, item.OriginalName), item.OriginalName, item.Sha256));
                }
            }
            else
            {
                var entries = _archives.GetEntries(item, ct);
                var selected = SelectWithRelative(entries, entryPaths);
                folders.AddRange(selected.Where(s => s.Entry.IsDirectory).Select(s => s.Relative));
                var files = selected.Where(s => !s.Entry.IsDirectory && !s.Entry.IsBlocked).ToList();

                if (item.Kind == ItemKind.Folder)
                {
                    foreach (var (entry, relative) in files)
                    {
                        var source = _archives.GetEntryFilePath(item, entry) ?? throw new FileNotFoundException($"\"{entry.Path}\" is missing from the folder.");
                        jobs.Add(new Job(source, relative, entry.Sha256));
                    }
                }
                else
                {
                    // Archive entries are unpacked into LIMBOFILES' own staging folder first, then copied and verified like any file.
                    staging = Path.Combine(_paths.StagingDir, "save-" + Guid.NewGuid().ToString("N"));
                    var byPath = files.ToDictionary(f => f.Entry.Path, f => f.Relative, StringComparer.Ordinal);
                    await _archives.CopyEntriesToAsync(item, files.Select(f => f.Entry.Path).ToList(), staging, _paths.StagingDir,
                        e => byPath[e.Path], ct).ConfigureAwait(false);
                    foreach (var (entry, relative) in files)
                        jobs.Add(new Job(Path.Combine(staging, relative.Replace('/', '\\')), relative, entry.Sha256));
                }
            }

            var result = await Task.Run(() => Run(jobs, folders, destination, progress, ct), CancellationToken.None).ConfigureAwait(false);
            if (result.SavedPaths.Count > 0)
                _items.SetLastSaved(item.Id, result.SavedPaths.Count == 1 ? result.SavedPaths[0] : destination, DateTime.UtcNow);
            if (result.IsComplete) _journal.Complete(operation);
            else _journal.Fail(operation, result.Cancelled ? "Cancelled" : string.Join(" | ", result.Problems.Take(3)));
            _log.Info($"Saved '{item.OriginalName}' to '{destination}': {result.Files} file(s), {result.Problems.Count} problem(s){(result.Cancelled ? ", cancelled" : "")}.");
            return result;
        }
        catch (Exception ex)
        {
            _journal.Fail(operation, ex.Message);
            _log.Error($"Saving '{item.OriginalName}' to '{destination}' failed", ex);
            throw;
        }
        finally
        {
            if (staging is not null)
            {
                try
                {
                    SafeDelete.DeleteDirectoryTree(staging, _paths.StagingDir);
                }
                catch (Exception ex)
                {
                    _log.Warn($"Could not remove save staging folder '{staging}': {ex.Message}");
                }
            }
        }
    }

    /// <summary>Saves files from a folder inside LIMBOFILES (a working copy) keeping their relative paths.</summary>
    public Task<ExportResult> SaveFilesAsync(string sourceRoot, IReadOnlyCollection<string> relativePaths, string destination,
        IProgress<ExportProgress>? progress = null, CancellationToken ct = default)
    {
        sourceRoot = PathGuard.EnsureInside(_paths.Root, sourceRoot);
        destination = CheckDestination(destination);
        var jobs = relativePaths
            .Select(r => new Job(PathGuard.EnsureInside(sourceRoot, Path.Combine(sourceRoot, r.Replace('/', '\\'))), r.Replace('\\', '/'), null))
            .ToList();
        return Task.Run(() => Run(jobs, [], destination, progress, ct), CancellationToken.None);
    }

    // ===================== Core copy loop =====================

    private ExportResult Run(IReadOnlyList<Job> jobs, IReadOnlyList<string> folders, string destination,
        IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        var problems = new List<string>();
        var saved = new List<string>();
        long bytes = 0;
        var done = 0;
        var cancelled = false;

        // Each top-level name gets a free name in the destination once; everything below it lands inside.
        var topLevel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Map(string relative)
        {
            var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (!topLevel.TryGetValue(parts[0], out var mapped))
            {
                mapped = FreeName(destination, parts[0], isFile: parts.Length == 1 && !folders.Contains(relative, StringComparer.OrdinalIgnoreCase));
                topLevel[parts[0]] = mapped;
                saved.Add(Path.Combine(destination, mapped));
            }
            parts[0] = mapped;
            return PathGuard.EnsureInside(destination, Path.Combine([destination, .. parts]));
        }

        foreach (var folder in folders)
        {
            try
            {
                Directory.CreateDirectory(Map(folder));
            }
            catch (Exception ex)
            {
                problems.Add($"{folder}: {ImportService.Describe(ex)}");
            }
        }

        foreach (var job in jobs)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            try
            {
                var target = Map(job.Relative);
                bytes += CopyVerified(job.Source, target, job.ExpectedSha256, ct);
                done++;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                problems.Add($"{job.Relative}: {(ex is ExportVerificationException ? ex.Message : ImportService.Describe(ex))}");
                _log.Warn($"Save of '{job.Relative}' failed: {ex.Message}");
            }
            progress?.Report(new ExportProgress(done + problems.Count, jobs.Count));
        }

        return new ExportResult(destination, saved, done, bytes, problems, cancelled);
    }

    /// <summary>Copies to a temporary name, re-reads the copy and compares hashes, then renames. Returns the bytes copied.</summary>
    private long CopyVerified(string source, string target, string? expectedSha256, CancellationToken ct)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("The file is missing from LIMBOFILES.", source);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + TempSuffix;
        try
        {
            string sourceHash;
            long length;
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 20];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
                output.Flush(flushToDisk: true);
                length = output.Length;
                sourceHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            if (expectedSha256 is not null && !string.Equals(expectedSha256, sourceHash, StringComparison.OrdinalIgnoreCase))
                throw new ExportVerificationException("LIMBOFILES' stored copy no longer matches what was imported (the file may be damaged). It was not saved.");

            string copyHash;
            using (var check = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                copyHash = Convert.ToHexStringLower(SHA256.HashData(check));
            if (copyHash != sourceHash)
                throw new ExportVerificationException("The saved copy didn't match the original after writing (disk or network problem). It was removed — please try again.");

            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            ZoneIdentifier.TryCopy(source, temp, _log);
            File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.ReadOnly); // saved files are normal files again
            File.Move(temp, target, overwrite: false);
            return length;
        }
        catch
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // best effort; the temp name makes the leftover recognisable
            }
            throw;
        }
    }

    // ===================== Helpers =====================

    private string CheckDestination(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) throw new ArgumentException("No folder was chosen.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (_paths.Contains(full))
            throw new IOException("Choose a folder outside LIMBOFILES' own storage.");
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"The folder \"{full}\" doesn't exist.");
        return full;
    }

    /// <summary>"name.ext", "name (2).ext", … — the first name not used by a file or folder.</summary>
    internal static string FreeName(string directory, string name, bool isFile)
    {
        var stem = isFile ? Path.GetFileNameWithoutExtension(name) : name;
        var extension = isFile ? Path.GetExtension(name) : "";
        var candidate = name;
        for (var n = 2; Exists(candidate); n++) candidate = $"{stem} ({n}){extension}";
        return candidate;

        bool Exists(string c)
        {
            var full = Path.Combine(directory, c);
            return File.Exists(full) || Directory.Exists(full) || File.Exists(full + TempSuffix);
        }
    }

    /// <summary>Expands a selection (files and folders) to entries with paths relative to each selected entry's parent.</summary>
    private static List<(ItemEntry Entry, string Relative)> SelectWithRelative(IReadOnlyList<ItemEntry> entries, IReadOnlyCollection<string> selection)
    {
        var result = new List<(ItemEntry, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var selected in selection)
        {
            var slash = selected.LastIndexOf('/');
            var parentLength = slash < 0 ? 0 : slash + 1;
            foreach (var entry in entries)
            {
                if (entry.Path != selected && !entry.Path.StartsWith(selected + "/", StringComparison.Ordinal)) continue;
                if (!seen.Add(entry.Path)) continue;
                result.Add((entry, entry.Path[parentLength..]));
            }
        }
        return result;
    }
}

/// <summary>A saved copy didn't match its source.</summary>
public sealed class ExportVerificationException(string message) : IOException(message);
