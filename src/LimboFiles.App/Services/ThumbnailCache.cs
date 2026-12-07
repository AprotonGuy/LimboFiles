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
/// 3D models get their pictures from <see cref="ModelThumbnails"/> (rendered or read from the .blend).
/// </summary>
public sealed class ThumbnailCache(LimboVault vault, ILimboLog log, ModelThumbnails? models = null)
{
    public ModelThumbnails? Models => models;

    /// <summary>Longest side of a cached thumbnail, in pixels (sharp on tiles at 200% display scaling).</summary>
    public const int ThumbnailSide = 360;

    /// <summary>Background that transparent images are blended onto: Limbo.TileArt of the theme in use (dark or light).</summary>
    public static Color TileBackground => ThemeManager.TileBackground;

    private readonly SemaphoreSlim _gate = new(2);

    public bool IsCandidate(VaultItem item) => IsModelCandidate(item) || IsImageCandidate(item);

    /// <summary>3D files: FBX, GLB/GLTF, OBJ, STL are rendered; .blend files show the preview saved in them.</summary>
    public bool IsModelCandidate(VaultItem item) =>
        models is not null && item.State == ItemState.Ready && item.Kind is ItemKind.File or ItemKind.LinkedFile
        && ModelThumbnails.IsCandidate(item.Extension, item.SizeBytes);

    /// <summary>The request for a stored 3D file (or one shown from a folder such as Downloads).</summary>
    public ModelThumbnailRequest ModelRequest(VaultItem item)
    {
        string FilePath() => item.Kind == ItemKind.LinkedFile ? item.SourcePath! : vault.Paths.OriginalFile(item.Id, item.OriginalName);
        return new ModelThumbnailRequest(LimboFiles.Core.Models3D.ModelThumbnailKeys.ForItem(item.Id), item.OriginalName, item.Extension, item.SizeBytes,
            () => new LimboFiles.Core.Models3D.SingleFileModelSource(FilePath()), FilePath, () => null);
    }

    private bool IsImageCandidate(VaultItem item) =>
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
        if (IsModelCandidate(item)) return await models!.GetAsync(ModelRequest(item));
        if (!IsImageCandidate(item)) return null;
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
        if (!IsImageCandidate(item)) return null;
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
