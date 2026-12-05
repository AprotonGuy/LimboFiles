using LimboFiles.Core.Model;

namespace LimboFiles.App.ViewModels;

/// <summary>Icon codes from Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets (Windows 10).</summary>
public static class Glyphs
{
    public const string All = "\uE71D";
    public const string Image = "\uEB9F";
    public const string Archive = "\uF012";
    public const string Document = "\uE8A5";
    public const string Video = "\uE714";
    public const string Model3D = "\uE7B8";
    public const string Vector = "\uE790";
    public const string Other = "\uE7C3";
    public const string Folder = "\uE8B7";
    public const string Code = "\uE943";

    public static string For(VaultItem item) => item.Kind is ItemKind.Folder or ItemKind.Linked ? Folder : For(item.Category);

    public static string For(FileCategory category) => category switch
    {
        FileCategory.Image => Image,
        FileCategory.Archive => Archive,
        FileCategory.Document => Document,
        FileCategory.Video => Video,
        FileCategory.Model3D => Model3D,
        FileCategory.Vector => Vector,
        FileCategory.Code => Code,
        _ => Other,
    };

    public static string Label(VaultItem item) => item.Kind is ItemKind.Folder or ItemKind.Linked ? "Folder" : Label(item.Category);

    public static string Label(FileCategory category) => category switch
    {
        FileCategory.Image => "Image",
        FileCategory.Archive => "Archive",
        FileCategory.Document => "Document",
        FileCategory.Video => "Video",
        FileCategory.Model3D => "3D model",
        FileCategory.Vector => "Vector",
        FileCategory.Code => "Code",
        _ => "File",
    };
}
