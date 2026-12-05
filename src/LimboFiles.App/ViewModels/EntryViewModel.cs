using CommunityToolkit.Mvvm.ComponentModel;
using LimboFiles.App.Services;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;

namespace LimboFiles.App.ViewModels;

/// <summary>One row in the contents browser: a file or folder inside an archive or folder item.</summary>
public sealed partial class EntryViewModel(ItemEntry entry, long folderBytes, int folderChildren, bool inArchive, long maxPreviewBytes,
    Func<EntryViewModel, Task<System.Windows.Media.ImageSource?>>? thumbnailLoader = null)
    : ObservableObject
{
    private System.Windows.Media.ImageSource? _thumbnail;
    private bool _thumbnailRequested;

    /// <summary>Small thumbnail, requested only when the row becomes visible.</summary>
    public System.Windows.Media.ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested && thumbnailLoader is not null && CanPreview && !IsModel && ViewerFormats.KindOf(Extension) is not (ViewerKind.Eps or ViewerKind.Code))
            {
                _thumbnailRequested = true;
                _ = LoadThumbnailAsync(thumbnailLoader);
            }
            return _thumbnail;
        }
    }

    public bool HasThumbnail => _thumbnail is not null;

    private async Task LoadThumbnailAsync(Func<EntryViewModel, Task<System.Windows.Media.ImageSource?>> loader)
    {
        try
        {
            _thumbnail = await loader(this);
            if (_thumbnail is null) return;
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(HasThumbnail));
        }
        catch
        {
            // icon stays
        }
    }

    [ObservableProperty]
    private ItemEntry _entry = entry;

    partial void OnEntryChanged(ItemEntry value) => OnPropertyChanged(string.Empty);

    public string Path => Entry.Path;
    public string Name => Entry.Name;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsBlocked => Entry.IsBlocked;
    public string Extension => IsDirectory ? "" : FileCategorizer.NormalizeExtension(Entry.Name);
    public FileCategory Category => IsDirectory ? FileCategory.Other : FileCategorizer.Categorize(Extension);
    public string Glyph => IsDirectory ? Glyphs.Folder : IsBlocked ? "" : Glyphs.For(Category);
    public long SizeBytes => IsDirectory ? folderBytes : Entry.SizeBytes;
    public string SizeText => SizeFormatter.Format(SizeBytes);

    /// <summary>Tile tag: "PNG", "FOLDER"…</summary>
    public string ExtensionLabel => IsDirectory ? "FOLDER" : IsBlocked ? "BLOCKED" : Extension.Length == 0 ? "FILE" : Extension.ToUpperInvariant();

    public string TileSubtitle => IsDirectory ? $"{folderChildren:N0} item{(folderChildren == 1 ? "" : "s")} · {SizeText}" : SizeText;
    public string PackedText => inArchive && !IsDirectory && Entry.PackedBytes > 0 ? SizeFormatter.Format(Entry.PackedBytes) : "";
    public string ModifiedText => Entry.ModifiedUtc?.ToLocalTime().ToString("d MMM yyyy, HH:mm") ?? "";

    public string StatusText => IsBlocked ? "Blocked"
        : IsDirectory ? $"{folderChildren:N0} item{(folderChildren == 1 ? "" : "s")}"
        : Entry.IsExtracted ? "Extracted"
        : inArchive ? "In archive" : "";

    public bool IsWarning => IsBlocked;
    public bool IsExtracted => Entry.IsExtracted;
    public string? ToolTip => IsBlocked ? $"Blocked: {Entry.RejectedReason}" : Path;

    /// <summary>Files the built-in viewer handles (images, GIF, SVG, PDF/AI), small enough to read for a preview.</summary>
    public bool CanPreview => !IsDirectory && !IsBlocked && Entry.SizeBytes <= maxPreviewBytes
                              && (ViewerFormats.CanView(Extension) || LimboFiles.Core.Models3D.ModelFormats.IsModel(Extension))
                              && (!IsCodeFile || Entry.SizeBytes <= LimboFiles.Core.Code.CodeFormats.MaxPreviewBytes);

    private bool IsCodeFile => ViewerFormats.KindOf(Extension) == ViewerKind.Code;

    /// <summary>HTML, CSS, scripts, JSON, text…: shown as coloured, read-only code.</summary>
    public bool IsCodePreview => CanPreview && IsCodeFile;

    public bool IsModel => LimboFiles.Core.Models3D.ModelFormats.IsModel(Extension);

    public IReadOnlyList<InfoRow> Info
    {
        get
        {
            var rows = new List<InfoRow>
            {
                new("Path", Path, Path),
                new("Type", IsDirectory ? "Folder" : $"{Glyphs.Label(Category)} ({(Extension.Length == 0 ? "FILE" : Extension.ToUpperInvariant())})"),
                new("Size", IsDirectory ? $"{SizeText} in {folderChildren:N0} items" : $"{SizeText} ({Entry.SizeBytes:N0} bytes)"),
            };
            if (PackedText.Length > 0) rows.Add(new("Packed", PackedText));
            if (ModifiedText.Length > 0) rows.Add(new("Modified", ModifiedText));
            if (Entry.Sha256 is { Length: > 16 } sha) rows.Add(new("SHA-256", sha[..16] + "…", sha));
            // Stored folder items hash every file; files in a linked folder (e.g. Downloads) have no hash — they aren't copied.
            rows.Add(new("Status", IsBlocked ? $"Blocked — {Entry.RejectedReason}"
                : StatusText.Length > 0 ? StatusText
                : Entry.Sha256 is null ? "In the folder (not copied)" : "Stored"));
            return rows;
        }
    }
}

public sealed record Crumb(string Name, string Path);
