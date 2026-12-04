using LimboFiles.Core.Data;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Services;

public sealed record StorageReport(
    string Root,
    int ItemCount,
    long OriginalBytes,
    long ExtractedBytes,
    long ThumbnailBytes,
    long LogBytes,
    long DatabaseBytes,
    long? FreeBytes)
{
    public long TotalBytes => OriginalBytes + ExtractedBytes + ThumbnailBytes + LogBytes + DatabaseBytes;
}

/// <summary>How much space LIMBOFILES uses, and where.</summary>
public static class StorageStats
{
    public static StorageReport Measure(VaultPaths paths, ItemRepository items, long? freeBytes)
    {
        var all = items.GetAll();
        return new StorageReport(
            paths.Root,
            all.Count,
            all.Sum(i => i.SizeBytes),
            all.Sum(i => i.ExtractedBytes),
            DirectorySize(paths.ThumbsDir),
            DirectorySize(paths.LogsDir),
            DirectorySize(paths.DatabaseDir),
            freeBytes);
    }

    private static long DirectorySize(string directory)
    {
        if (!Directory.Exists(directory)) return 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        return new DirectoryInfo(directory).EnumerateFiles("*", options).Sum(f => f.Length);
    }
}
