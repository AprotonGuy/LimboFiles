using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LimboFiles.App.Services;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;

namespace LimboFiles.App.ViewModels;

public sealed record InfoRow(string Label, string Value, string? ToolTip = null);

public sealed partial class ItemViewModel(VaultItem item, ThumbnailCache? thumbnails = null) : ObservableObject
{
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;

    [ObservableProperty]
    private VaultItem _item = item;

    /// <summary>"1920 × 1080 px" once known (read when the item is selected).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Info))]
    private string? _dimensions;

    /// <summary>"12 files in 3 folders" for folder items (read when selected).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Info))]
    private string? _contentsSummary;

    /// <summary>Ctrl/Shift-clicked in the sidebar's Favorites, to drag or move several at once.</summary>
    [ObservableProperty]
    private bool _isFavoriteMarked;

    // Every displayed value derives from Item, so refresh them all.
    partial void OnItemChanged(VaultItem value) => OnPropertyChanged(string.Empty);

    public string Id => Item.Id;
    public string Name => Item.OriginalName;
    public FileCategory Category => Item.Category;
    public long SizeBytes => Item.SizeBytes;
    public DateTime ImportedAtUtc => Item.ImportedAtUtc;
    public string Glyph => Glyphs.For(Item);

    /// <summary>Coloured type icon, shown when there is no preview picture.</summary>
    public ImageSource? TypeIcon => TypeIcons.For(Item);
    public string TypeLabel => Glyphs.Label(Item);
    public bool IsFolder => Item.Kind is ItemKind.Folder or ItemKind.Linked;
    public bool IsPinned => Item.IsPinned;

    /// <summary>Starred: listed in the sidebar's Favorites section.</summary>
    public bool IsFavorite => Item.IsFavorite;

    public string FavoriteLabel => IsFavorite ? "Remove from Favorites" : "Add to Favorites";

    /// <summary>Shown from a folder on the PC (e.g. Downloads) where it is — not stored in LIMBOFILES.</summary>
    public bool IsLinked => Item.IsLinked;

    public bool IsStored => !IsLinked;

    /// <summary>Tooltip on the name in the details panel.</summary>
    public string RenameHint => IsLinked ? "Click to rename (F2) — renames the real file on your PC" : "Click to rename (F2) — the name in LIMBOFILES";

    /// <summary>"Downloads" for a file shown from C:\…\Downloads.</summary>
    public string? LinkedFolderName => IsLinked && Item.SourcePath is { } path ? Path.GetFileName(Path.GetDirectoryName(path)) : null;

    /// <summary>One line under the name in the details panel: where this item really is.</summary>
    public string OriginText => IsLinked
        ? $"The real file in {LinkedFolderName ?? "its folder"} — not copied"
        : Item.IsArchive ? "Stored copy — open it to drag files straight out of the zip"
        : "Stored copy — the original is kept read-only";
    public string ExtensionLabel => IsFolder ? "FOLDER" : Item.Extension.Length == 0 ? "FILE" : Item.Extension.ToUpperInvariant();
    public string SizeText => SizeFormatter.Format(Item.SizeBytes);
    public string ImportedText => Item.ImportedAtUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm");
    public string ImportedShortText => Item.ImportedAtUtc.ToLocalTime().ToString("d MMM");
    public string TileSubtitle => LinkedFolderName is { } folder ? $"{SizeText} · {folder}" : $"{SizeText} · {ImportedShortText}";
    public string QuickSubtitle => LinkedFolderName is { } folder ? $"{TypeLabel} · {SizeText} · in {folder}" : $"{TypeLabel} · {SizeText} · {ImportedShortText}";
    public bool IsAvailable => Item.State == ItemState.Ready;

    /// <summary>Anything stored can be opened: other apps always get a working copy, never the original.</summary>
    public bool CanOpen => IsAvailable;

    /// <summary>Working copies of this item currently in the workspace.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Info))]
    private int _sessionCount;

    /// <summary>Archives and folders can be browsed without extracting anything.</summary>
    public bool CanBrowse => IsAvailable && Item.IsBrowsable && Item.IndexState != IndexState.Failed;

    /// <summary>Files LIMBOFILES can show in its own viewer (no external program involved).</summary>
    public bool CanPreview => IsAvailable && !IsFolder && ViewerFormats.KindOf(Item.Extension) switch
    {
        ViewerKind.Raster or ViewerKind.AnimatedGif => Item.ThumbState != ThumbState.Failed && ImageService.CanDecode(Item),
        ViewerKind.None => LimboFiles.Core.Models3D.ModelFormats.IsModel(Item.Extension), // 3D viewer (BLEND gets an explanation)
        ViewerKind.Code => Item.SizeBytes <= LimboFiles.Core.Code.CodeFormats.MaxPreviewBytes,
        _ => true, // SVG, PDF/AI, EPS (the viewer explains when it can't show something)
    };

    /// <summary>HTML, CSS, scripts, JSON, text…: shown as coloured, read-only code.</summary>
    public bool IsCodePreview => CanPreview && ViewerFormats.KindOf(Item.Extension) == ViewerKind.Code;

    /// <summary>
    /// Requested lazily the first time a visible tile binds to it, so scrolling through
    /// thousands of items only decodes what is actually on screen.
    /// </summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested && thumbnails is not null && thumbnails.IsCandidate(Item))
            {
                _thumbnailRequested = true;
                _ = LoadThumbnailAsync(thumbnails);
            }
            return _thumbnail;
        }
    }

    public bool HasThumbnail => _thumbnail is not null;

    /// <summary>FBX, GLB/GLTF, OBJ, STL or .blend: its tile shows a picture of the model.</summary>
    public bool IsModelFile => !IsFolder && LimboFiles.Core.Models3D.ModelFormats.IsModel(Item.Extension);

    private ModelThumbnails? Models => thumbnails?.Models;

    /// <summary>A .blend without a proper picture: the details panel offers "Make preview" (Blender, in the background).</summary>
    public bool CanMakePreview => Models is { } models && IsAvailable && !models.IsMaking(Id) && models.NeedsBlenderPreview(Id, Item.Extension);

    public bool IsMakingPreview => Models?.IsMaking(Id) == true;

    /// <summary>The picture changed (a view chosen in the 3D viewer, a Blender preview…): load it again.</summary>
    public void RefreshThumbnail()
    {
        _thumbnailRequested = false;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(CanMakePreview));
        OnPropertyChanged(nameof(IsMakingPreview));
        OnPropertyChanged(nameof(Info));
    }

    public string? BadgeText => Item.State switch
    {
        ItemState.Deleting => "Pending delete",
        ItemState.Error => "File missing",
        _ when Item.IndexState == IndexState.Failed => "Unreadable archive",
        _ => null,
    };

    public bool HasBadge => BadgeText is not null;

    public IReadOnlyList<InfoRow> Info
    {
        get
        {
            var rows = new List<InfoRow>
            {
                new("Type", IsFolder ? TypeLabel : $"{TypeLabel} ({ExtensionLabel})"),
                new("Size", $"{SizeText} ({Item.SizeBytes:N0} bytes)"),
            };
            if (Dimensions is not null) rows.Add(new("Dimensions", Dimensions));
            if (IsModelFile && Models is { } models)
            {
                var picture = models.IsMaking(Id) ? "Blender is making one…" : models.Describe(Id, Item.Extension);
                if (picture is not null) rows.Add(new("Thumbnail", picture));
            }
            if (ContentsSummary is not null) rows.Add(new("Contains", ContentsSummary));
            if (Item.ExtractedBytes > 0) rows.Add(new("Extracted", SizeFormatter.Format(Item.ExtractedBytes) + " (inside LIMBOFILES)"));
            if (Item.IndexState == IndexState.Failed && Item.IndexError is { } error) rows.Add(new("Problem", error));
            if (SessionCount > 0) rows.Add(new("In use", $"{SessionCount} working cop{(SessionCount == 1 ? "y" : "ies")} — see Sessions"));
            if (IsLinked && Item.SourcePath is { } real)
            {
                rows.Add(new("Where", $"{real}  (shown directly — not copied into LIMBOFILES)", real));
                rows.Add(new("Modified", ImportedText));
                return rows;
            }
            rows.Add(new("Imported", ImportedText));
            if (Item.LastSavedTo is { } saved)
                rows.Add(new("Saved to", $"{saved} ({Item.LastSavedAtUtc?.ToLocalTime():d MMM yyyy, HH:mm})", saved));
            if (Item.SourcePath is { } source)
                rows.Add(new("From", Path.GetFileName(Path.GetDirectoryName(source)) is { Length: > 0 } parent ? parent : source, source));
            if (Item.Sha256 is { Length: > 16 } sha) rows.Add(new("SHA-256", sha[..16] + "…", sha));
            return rows;
        }
    }

    private async Task LoadThumbnailAsync(ThumbnailCache cache)
    {
        try
        {
            var image = await cache.GetAsync(Item);
            if (image is null)
            {
                // Couldn't be decoded: reflect that so Preview is disabled for this item. (3D files: their icon stays,
                // and a later picture — Blender preview, chosen view — arrives through RefreshThumbnail.)
                if (cache.IsCandidate(Item) && !cache.IsModelCandidate(Item)) Item = Item with { ThumbState = ThumbState.Failed };
                return;
            }
            _thumbnail = image;
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(HasThumbnail));
            if (IsModelFile) OnPropertyChanged(nameof(Info));
        }
        catch
        {
            // A missing thumbnail just shows the file-type icon.
        }
    }
}
