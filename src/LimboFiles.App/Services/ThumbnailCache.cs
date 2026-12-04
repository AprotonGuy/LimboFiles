using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.Core;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.App.Services;

/// <summary>
/// Thumbnails live in LIMBOFILES\Thumbs\{id}.jpg — a cache that can always be regenerated from the
/// stored original. Generation happens on background threads, at most two at a time.
/// </summary>
public sealed class ThumbnailCache(LimboVault vault, ILimboLog log)
{
    /// <summary>Longest side of a cached thumbnail, in pixels (sharp on tiles at 200% display scaling).</summary>
    public const int ThumbnailSide = 360;

    /// <summary>Background that transparent images are blended onto: Limbo.TileArt of the theme in use (dark or light).</summary>
    public static Color TileBackground => ThemeManager.TileBackground;

    private readonly SemaphoreSlim _gate = new(2);

    public bool IsCandidate(VaultItem item) =>
        item.State == ItemState.Ready && item.Kind is ItemKind.File or ItemKind.LinkedFile && item.ThumbState != ThumbState.Failed
        && ViewerFormats.KindOf(item.Extension) switch
        {
            ViewerKind.Raster or ViewerKind.AnimatedGif => ImageService.CanDecode(item),
            ViewerKind.Svg => item.SizeBytes <= SvgSanitizerLimit,
            ViewerKind.Pdf => item.SizeBytes <= VectorService.MaxPdfBytes,
            _ => false,
        };

    private const long SvgSanitizerLimit = LimboFiles.Core.Vector.SvgSanitizer.MaxSvgBytes;

    public async Task<BitmapSource?> GetAsync(VaultItem item, CancellationToken ct = default)
    {
        if (!IsCandidate(item)) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => GetOrCreate(item), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public BitmapSource? GetOrCreate(VaultItem item)
    {
        var paths = vault.Paths;
        var thumbPath = paths.ThumbFile(item.Id);

        if (File.Exists(thumbPath))
        {
            var cached = ImageService.Load(thumbPath, ThumbnailSide);
            if (cached is not null) return cached;
        }

        string original;
        try
        {
            // A file shown from e.g. Downloads is read where it is; its thumbnail is cached like any other.
            original = item.Kind == ItemKind.LinkedFile ? item.SourcePath! : paths.OriginalFile(item.Id, item.OriginalName);
        }
        catch (UnsafePathException)
        {
            return null;
        }
        if (!File.Exists(original)) return null;

        var image = PreviewRenderer.Render(item.Extension, original, null, ThumbnailSide);
        if (image is null)
        {
            log.Warn($"Could not create a thumbnail for '{item.OriginalName}' ({item.Id}).");
            TrySetState(item.Id, ThumbState.Failed);
            return null;
        }

        var flattened = ImageService.Flatten(image, TileBackground);
        try
        {
            var temp = PathGuard.EnsureInside(paths.ThumbsDir, thumbPath + ".tmp");
            ImageService.SaveJpeg(flattened, temp);
            File.Move(temp, PathGuard.EnsureInside(paths.ThumbsDir, thumbPath), overwrite: true);
            TrySetState(item.Id, ThumbState.Ready);
        }
        catch (Exception ex)
        {
            // The thumbnail is still shown this session; it'll be regenerated next time.
            log.Warn($"Could not save thumbnail for {item.Id}: {ex.Message}");
        }

        return flattened;
    }

    private void TrySetState(string id, ThumbState state)
    {
        try
        {
            vault.Items.SetThumbState(id, state);
        }
        catch (Exception ex)
        {
            log.Warn($"Could not record thumbnail state for {id}: {ex.Message}");
        }
    }
}
