using System.IO;

namespace LimboFiles.App.Services;

/// <summary>
/// Turns "a file LIMBOFILES can show" into a <see cref="CompareSource"/>. Files that exist on disk (stored originals,
/// linked files, folder items, extracted entries) are compared in place, read-only. A file that only exists inside
/// an archive is copied to a throw-away folder in Windows' temp folder, removed again when the compare window closes
/// (and leftovers older than a day on the next comparison).
/// </summary>
public static class CompareFiles
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "LIMBOFILES", "compare");
    private static bool _purged;

    public static async Task<CompareSource?> CreateAsync(string name, Func<string?> filePath, Func<byte[]?> readBytes)
    {
        var path = await Task.Run(() =>
        {
            try { return filePath(); }
            catch (Exception) { return null; }
        });
        if (path is not null && File.Exists(path)) return new CompareSource(name, path, new FileInfo(path).Length);

        var bytes = await Task.Run(() =>
        {
            try { return readBytes(); }
            catch (Exception) { return null; }
        });
        if (bytes is null) return null;

        return await Task.Run(() =>
        {
            PurgeOld();
            var folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, SafeFileName(name));
            File.WriteAllBytes(file, bytes);
            return new CompareSource(name, file, bytes.LongLength, folder);
        });
    }

    /// <summary>Removes a throw-away folder made by <see cref="CreateAsync"/>; never anything outside the compare folder.</summary>
    public static void Remove(string? folder)
    {
        if (folder is null) return;
        try
        {
            var full = Path.GetFullPath(folder);
            if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        }
        catch (Exception)
        {
            // still in use (e.g. a picture being read): removed with the leftovers next time
        }
    }

    private static void PurgeOld()
    {
        if (_purged) return;
        _purged = true;
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var folder in Directory.EnumerateDirectories(Root))
                if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-1)) Remove(folder);
        }
        catch (Exception)
        {
            // best effort
        }
    }

    /// <summary>The entry's own file name (extension kept, so the right viewer is used), safe for Windows.</summary>
    private static string SafeFileName(string name)
    {
        var plain = Path.GetFileName(name.Replace('/', '\\'));
        foreach (var c in Path.GetInvalidFileNameChars()) plain = plain.Replace(c, '_');
        return string.IsNullOrWhiteSpace(plain) ? "file" : plain;
    }
}
