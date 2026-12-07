namespace LimboFiles.Core.Vault;

/// <summary>
/// Every location LIMBOFILES writes to. Everything lives under <see cref="Root"/>
/// (by default %LOCALAPPDATA%\LIMBOFILES) — never Desktop, Documents or Downloads.
/// </summary>
public sealed class VaultPaths
{
    public VaultPaths(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        DatabaseDir = Path.Combine(Root, "Database");
        DatabasePath = Path.Combine(DatabaseDir, "limbofiles.db");
        SettingsDir = Path.Combine(Root, "Settings");
        SettingsPath = Path.Combine(SettingsDir, "settings.json");
        VaultDir = Path.Combine(Root, "Vault");
        StagingDir = Path.Combine(Root, "Staging");
        ThumbsDir = Path.Combine(Root, "Thumbnails");
        LogsDir = Path.Combine(Root, "Logs");
        WorkspaceDir = Path.Combine(Root, "Workspace");
        SessionsDir = Path.Combine(WorkspaceDir, "Sessions");
    }

    /// <summary>Editable working copies handed to other apps (never the vault originals).</summary>
    public string WorkspaceDir { get; }
    public string SessionsDir { get; }

    public string SessionDir(string sessionId) => Path.Combine(SessionsDir, ValidateId(sessionId));

    public string DatabaseDir { get; }
    public string SettingsDir { get; }

    /// <summary>Environment variable that points LIMBOFILES at a different vault (testing only).</summary>
    public const string RootOverrideVariable = "LIMBOFILES_VAULT_ROOT";

    public static VaultPaths Default()
    {
        var overrideRoot = Environment.GetEnvironmentVariable(RootOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return new VaultPaths(overrideRoot);

        return new VaultPaths(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.Create),
            "LIMBOFILES"));
    }

    public string Root { get; }
    public string DatabasePath { get; }
    public string SettingsPath { get; }
    public string VaultDir { get; }
    public string StagingDir { get; }
    public string ThumbsDir { get; }
    public string LogsDir { get; }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(DatabaseDir);
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(VaultDir);
        Directory.CreateDirectory(StagingDir);
        Directory.CreateDirectory(ThumbsDir);
        Directory.CreateDirectory(ModelThumbsDir);
        Directory.CreateDirectory(ThumbViewsDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(SessionsDir);
    }

    public string ItemDir(string id) => Path.Combine(VaultDir, ValidateId(id));
    public string OriginalDir(string id) => Path.Combine(ItemDir(id), "original");
    public string ExtractedDir(string id) => Path.Combine(ItemDir(id), "extracted");
    public string StagingFile(string id) => Path.Combine(StagingDir, ValidateId(id) + ".partial");
    public string ThumbFile(string id) => Path.Combine(ThumbsDir, ValidateId(id) + ".jpg");

    /// <summary>Pictures of 3D models made by LIMBOFILES (transparent PNG, regenerable cache).</summary>
    public string ModelThumbsDir => Path.Combine(ThumbsDir, "Models");

    /// <summary>Tile pictures the user chose ("Use this view as thumbnail") or had Blender make — kept, not a cache.</summary>
    public string ThumbViewsDir => Path.Combine(ThumbsDir, "Views");

    public string ModelThumbFile(string key) => Path.Combine(ModelThumbsDir, ValidateThumbKey(key) + ".png");

    public string ThumbViewFile(string key, bool madeByBlender = false) =>
        Path.Combine(ThumbViewsDir, ValidateThumbKey(key) + (madeByBlender ? ".blender.png" : ".png"));

    /// <summary>An item id, optionally followed by "-" and 16 lowercase hex characters (a file inside a zip or folder).</summary>
    public static bool IsValidThumbKey(string key) =>
        key.Length >= 32 && IsValidId(key[..32])
        && (key.Length == 32 || (key.Length == 49 && key[32] == '-' && key[33..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')));

    private static string ValidateThumbKey(string key) =>
        IsValidThumbKey(key) ? key : throw new UnsafePathException($"Invalid thumbnail key: '{key}'.");

    /// <summary>Full path of the stored original file of an item.</summary>
    public string OriginalFile(string id, string originalName)
    {
        // Names come from FileInfo.Name, but never trust a name to stay a single segment.
        var name = Path.GetFileName(originalName);
        if (string.IsNullOrWhiteSpace(name) || name != originalName)
            throw new UnsafePathException($"Invalid stored file name: '{originalName}'.");
        return Path.Combine(OriginalDir(id), name);
    }

    /// <summary>True when <paramref name="path"/> is LIMBOFILES's root or anywhere inside it.</summary>
    public bool Contains(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return full.Equals(Root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Item ids are 32-char lowercase GUIDs, so they can never form a path.</summary>
    public static bool IsValidId(string id) =>
        id.Length == 32 && Guid.TryParseExact(id, "N", out _) && id == id.ToLowerInvariant();

    private static string ValidateId(string id) =>
        IsValidId(id) ? id : throw new UnsafePathException($"Invalid item id: '{id}'.");
}
