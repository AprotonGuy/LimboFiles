using LimboFiles.Core.Archives;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Models3D;

public enum ModelFormat { None, Glb, Gltf, Obj, Stl, Fbx, Blend, Dae, Ply }

public static class ModelFormats
{
    public static ModelFormat Of(string extension) => extension.ToLowerInvariant() switch
    {
        "glb" => ModelFormat.Glb,
        "gltf" => ModelFormat.Gltf,
        "obj" => ModelFormat.Obj,
        "stl" => ModelFormat.Stl,
        "fbx" => ModelFormat.Fbx,
        "blend" => ModelFormat.Blend,
        "dae" => ModelFormat.Dae,
        "ply" => ModelFormat.Ply,
        _ => ModelFormat.None,
    };

    /// <summary>Formats the built-in 3D viewer can render (BLEND only gets an explanation).</summary>
    public static bool IsViewable(string extension) => Of(extension) is not (ModelFormat.None or ModelFormat.Blend);

    public static bool IsModel(string extension) => Of(extension) != ModelFormat.None;
}

/// <summary>
/// Supplies a 3D model and the files it references (textures, .mtl, .bin) to the viewer.
/// Paths are relative to the item's root ("/"-separated). Every implementation refuses paths that would
/// leave the item: the viewer can never read anything else on the PC.
/// </summary>
public interface IModelFileSource
{
    /// <summary>Path of the main model file, relative to the item root.</summary>
    string MainPath { get; }

    long MainSize { get; }

    /// <summary>Opens a file the model refers to, or null when it doesn't exist or isn't allowed.</summary>
    Stream? Open(string relativePath);
}

internal static class ModelPaths
{
    /// <summary>Normalises a requested path; null when unsafe (traversal, drive, stream, device name…).</summary>
    public static string? Clean(string relativePath) =>
        ArchiveEntrySanitizer.Sanitize(Uri.UnescapeDataString(relativePath ?? "")).Path;

    public static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Just the file name of a requested path (e.g. an absolute texture path from the artist's PC),
    /// only if that name on its own is safe. Used for "same name anywhere inside this item" lookups.
    /// </summary>
    public static string? SafeFileName(string relativePath)
    {
        var decoded = Uri.UnescapeDataString(relativePath ?? "").Replace('\\', '/');
        var name = decoded[(decoded.LastIndexOf('/') + 1)..];
        return ArchiveEntrySanitizer.Sanitize(name).Path is { } safe && !safe.Contains('/') ? safe : null;
    }
}

/// <summary>A single model file stored in the vault. Only that one file can be served.</summary>
public sealed class SingleFileModelSource(string filePath) : IModelFileSource
{
    public string MainPath { get; } = Path.GetFileName(filePath);
    public long MainSize => new FileInfo(filePath).Length;

    public Stream? Open(string relativePath) =>
        ModelPaths.Clean(relativePath) is { } clean && string.Equals(clean, MainPath, StringComparison.OrdinalIgnoreCase)
            ? File.OpenRead(filePath)
            : null;
}

/// <summary>A model inside a folder item (or an extracted folder): textures next to it are found too.</summary>
public sealed class FolderModelSource : IModelFileSource
{
    private readonly string _root;
    private Dictionary<string, string>? _byName;

    public FolderModelSource(string rootDirectory, string mainRelativePath)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        MainPath = ModelPaths.Clean(mainRelativePath) ?? throw new ArgumentException("Unsafe model path.", nameof(mainRelativePath));
    }

    public string MainPath { get; }
    public long MainSize => new FileInfo(Resolve(MainPath)!).Length;

    public Stream? Open(string relativePath) => Resolve(relativePath) is { } path ? File.OpenRead(path) : null;

    private string? Resolve(string relativePath)
    {
        if (ModelPaths.Clean(relativePath) is { } clean)
        {
            try
            {
                var exact = PathGuard.EnsureInside(_root, Path.Combine(_root, clean.Replace('/', '\\')));
                if (File.Exists(exact)) return exact;
            }
            catch (UnsafePathException)
            {
                // fall through to the by-name lookup, which can only find files inside the item
            }
        }

        // Models often reference textures by an absolute path from the artist's PC ("C:\Work\tex.png")
        // or a different folder layout — fall back to a file with the same name anywhere in the item.
        if (ModelPaths.SafeFileName(relativePath) is not { } name) return null;
        _byName ??= IndexByName();
        return _byName.TryGetValue(name, out var found) ? found : null;
    }

    private Dictionary<string, string> IndexByName()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(_root, "*", options))
            map.TryAdd(Path.GetFileName(file), file);
        return map;
    }
}

/// <summary>A model inside an archive: served straight from the archive (or its extracted copy) — no extraction needed.</summary>
public sealed class ArchiveModelSource : IModelFileSource
{
    private readonly VaultItem _item;
    private readonly ArchiveService _archives;
    private readonly Dictionary<string, ItemEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ItemEntry> _byName = new(StringComparer.OrdinalIgnoreCase);

    public ArchiveModelSource(VaultItem item, IReadOnlyList<ItemEntry> entries, ItemEntry main, ArchiveService archives)
    {
        _item = item;
        _archives = archives;
        foreach (var entry in entries.Where(e => !e.IsDirectory && !e.IsBlocked))
        {
            _byPath.TryAdd(entry.Path, entry);
            _byName.TryAdd(entry.Name, entry);
        }
        MainPath = main.Path;
        MainSize = main.SizeBytes;
    }

    public string MainPath { get; }
    public long MainSize { get; }

    public Stream? Open(string relativePath)
    {
        ItemEntry? entry = null;
        if (ModelPaths.Clean(relativePath) is { } clean) _byPath.TryGetValue(clean, out entry);
        if (entry is null && ModelPaths.SafeFileName(relativePath) is { } name) _byName.TryGetValue(name, out entry);
        if (entry is null) return null;
        if (_archives.GetEntryFilePath(_item, entry) is { } onDisk) return File.OpenRead(onDisk);
        return _archives.ReadEntryBytes(_item, entry) is { } bytes ? new MemoryStream(bytes, writable: false) : null;
    }
}

/// <summary>
/// Two models for the side-by-side compare: the left one's files are served under "a/", the right one's under "b/".
/// Each side can only reach its own files; anything without one of those prefixes is refused.
/// </summary>
public sealed class PairModelSource(IModelFileSource left, IModelFileSource right) : IModelFileSource
{
    public const string LeftPrefix = "a/";
    public const string RightPrefix = "b/";

    public string LeftPath => LeftPrefix + left.MainPath;
    public string RightPath => RightPrefix + right.MainPath;

    public string MainPath => LeftPath;
    public long MainSize => left.MainSize;

    public Stream? Open(string relativePath)
    {
        var path = (relativePath ?? "").Replace('\\', '/');
        if (path.StartsWith(LeftPrefix, StringComparison.OrdinalIgnoreCase)) return left.Open(path[LeftPrefix.Length..]);
        if (path.StartsWith(RightPrefix, StringComparison.OrdinalIgnoreCase)) return right.Open(path[RightPrefix.Length..]);
        return null;
    }
}

/// <summary>Which web requests the 3D viewer may make. Everything else (internet, other files) is blocked.</summary>
public static class ViewerRequestPolicy
{
    public const string AppHost = "app.limbofiles";
    public const string ModelHost = "model.limbofiles";

    public enum Decision { AllowViewerApp, ServeModelFile, Block }

    public static (Decision Decision, string? ModelPath) Classify(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (Decision.Block, null);
        if (uri.Scheme is "data" or "blob") return (Decision.AllowViewerApp, null); // in-memory textures of GLB files
        if (uri.Scheme != Uri.UriSchemeHttps) return (Decision.Block, null);
        if (uri.Host.Equals(AppHost, StringComparison.OrdinalIgnoreCase)) return (Decision.AllowViewerApp, null);
        if (uri.Host.Equals(ModelHost, StringComparison.OrdinalIgnoreCase))
            return (Decision.ServeModelFile, uri.AbsolutePath.TrimStart('/'));
        return (Decision.Block, null);
    }

    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".gltf" => "model/gltf+json",
        ".glb" => "model/gltf-binary",
        ".bin" => "application/octet-stream",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".tga" => "image/x-tga",
        ".ktx2" => "image/ktx2",
        ".mtl" or ".obj" => "text/plain",
        ".dae" => "model/vnd.collada+xml",
        _ => "application/octet-stream",
    };
}
