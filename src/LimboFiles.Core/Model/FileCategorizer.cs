namespace LimboFiles.Core.Model;

/// <summary>Maps file extensions to sidebar categories. Unknown extensions are "Other" and still importable.</summary>
public static class FileCategorizer
{
    private static readonly Dictionary<string, FileCategory> Map = Build();

    private static Dictionary<string, FileCategory> Build()
    {
        var map = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        void Add(FileCategory category, params string[] extensions)
        {
            foreach (var ext in extensions) map[ext] = category;
        }

        Add(FileCategory.Image, "png", "jpg", "jpeg", "gif", "webp", "bmp", "tif", "tiff", "ico",
            "heic", "heif", "avif", "psd", "tga", "exr", "hdr", "dds");
        Add(FileCategory.Vector, "svg", "svgz", "eps", "ai");
        Add(FileCategory.Archive, "zip", "7z", "rar", "tar", "gz", "tgz", "bz2", "xz");
        Add(FileCategory.Document, "pdf", "doc", "docx", "txt", "md", "rtf", "odt", "xls", "xlsx",
            "csv", "ppt", "pptx", "odp", "ods", "json", "xml", "epub");
        Add(FileCategory.Video, "mp4", "mov", "avi", "mkv", "webm", "wmv", "m4v", "mpg", "mpeg");
        Add(FileCategory.Model3D, "fbx", "obj", "glb", "gltf", "blend", "stl", "3ds", "dae", "ply",
            "abc", "usd", "usda", "usdc", "usdz", "max", "ma", "mb");
        return map;
    }

    /// <summary>Lowercase extension without the dot, or "" when the file has none.</summary>
    public static string NormalizeExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(ext) ? "" : ext.TrimStart('.').ToLowerInvariant();
    }

    public static FileCategory Categorize(string extension) =>
        Map.TryGetValue(extension, out var category) ? category : FileCategory.Other;
}
