using System.Windows;
using System.Windows.Media;
using LimboFiles.Core.Model;

namespace LimboFiles.App.ViewModels;

/// <summary>
/// Coloured file-type icons (Themes/TypeIcons.xaml), shown where a file has no preview picture and for zips.
/// The drawings themselves can be changed in that XAML file without touching code.
/// </summary>
public static class TypeIcons
{
    private static readonly HashSet<string> Sheets = new(StringComparer.OrdinalIgnoreCase) { "xls", "xlsx", "xlsm", "csv", "ods", "numbers" };
    private static readonly HashSet<string> Slides = new(StringComparer.OrdinalIgnoreCase) { "ppt", "pptx", "odp", "key" };
    private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase) { "mp3", "wav", "flac", "ogg", "oga", "m4a", "aac", "wma", "opus", "aif", "aiff", "mid", "midi" };

    /// <summary>Resource key, e.g. "TypeIcon.Pdf". Extension without the dot.</summary>
    public static string KeyFor(bool isFolder, FileCategory category, string extension)
    {
        if (isFolder) return "TypeIcon.Folder";
        var ext = extension.TrimStart('.');
        var name = category switch
        {
            FileCategory.Archive => "Zip",
            FileCategory.Document when ext.Equals("pdf", StringComparison.OrdinalIgnoreCase) => "Pdf",
            FileCategory.Document when Sheets.Contains(ext) => "Sheet",
            FileCategory.Document when Slides.Contains(ext) => "Slides",
            FileCategory.Document => "Document",
            FileCategory.Code => "Code",
            FileCategory.Image => "Image",
            FileCategory.Vector => "Vector",
            FileCategory.Video => "Video",
            FileCategory.Model3D => "Model",
            _ when Sheets.Contains(ext) => "Sheet",
            _ when Slides.Contains(ext) => "Slides",
            _ when Audio.Contains(ext) => "Audio",
            _ => "Other",
        };
        return "TypeIcon." + name;
    }

    public static ImageSource? For(bool isFolder, FileCategory category, string extension) =>
        Application.Current?.TryFindResource(KeyFor(isFolder, category, extension)) as ImageSource;

    public static ImageSource? For(VaultItem item) =>
        For(item.Kind is ItemKind.Folder or ItemKind.Linked, item.Category, item.Extension);
}
