using System.Security.Cryptography;
using System.Text;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Models3D;

/// <summary>
/// Names of the stored pictures of 3D models. A stored model uses its item id; a model inside a zip or folder uses
/// the item id plus a short hash of its path, size and date, so a changed file gets a new picture.
/// </summary>
public static class ModelThumbnailKeys
{
    public static string ForItem(string itemId) =>
        VaultPaths.IsValidId(itemId) ? itemId : throw new ArgumentException("Invalid item id.", nameof(itemId));

    public static string ForEntry(string itemId, ItemEntry entry)
    {
        var text = $"{entry.Path}\n{entry.SizeBytes}\n{entry.ModifiedUtc?.ToUniversalTime().Ticks ?? 0}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        return ForItem(itemId) + "-" + hash;
    }

    /// <summary>Removes every model picture of an item (its own and those of files inside it), cache and chosen views.</summary>
    public static void DeleteAllFor(VaultPaths paths, string itemId)
    {
        if (!VaultPaths.IsValidId(itemId)) return;
        foreach (var directory in new[] { paths.ModelThumbsDir, paths.ThumbViewsDir })
        {
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, itemId + "*"))
            {
                try
                {
                    SafeDelete.DeleteFile(file, directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // a cache file; tried again next time
                }
            }
        }
    }
}

/// <summary>Which 3D files get a picture on their tile, and how large they may be.</summary>
public static class ModelThumbnailPolicy
{
    /// <summary>Rendered by LIMBOFILES' own 3D viewer in a hidden window.</summary>
    public const long MaxRenderBytes = 512L * 1024 * 1024;

    /// <summary>.blend files: only the first blocks are read, so size hardly matters.</summary>
    public const long MaxBlendBytes = 4L * 1024 * 1024 * 1024;

    public static bool IsCandidate(string extension, long sizeBytes) => ModelFormats.Of(extension) switch
    {
        ModelFormat.Blend => sizeBytes > 0 && sizeBytes <= MaxBlendBytes,
        ModelFormat.None => false,
        _ => sizeBytes > 0 && sizeBytes <= MaxRenderBytes,
    };

    public static bool IsBlend(string extension) => ModelFormats.Of(extension) == ModelFormat.Blend;
}
