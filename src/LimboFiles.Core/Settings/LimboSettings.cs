using System.Text.Json;
using System.Text.Json.Serialization;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core.Settings;

public enum ViewerBackground { Checkerboard, Dark, Slate, Light }

/// <summary>Colour theme. System follows Windows' light/dark app setting (read at start-up).</summary>
public enum AppTheme { Dark, Light, System }

/// <summary>User preferences, stored as JSON in LIMBOFILES\Settings\settings.json.</summary>
public sealed record LimboSettings
{
    /// <summary>Settings format. 2 (v0.2.6): background quick menu on by default — see <see cref="SettingsStore.Migrate"/>.</summary>
    public const int CurrentVersion = 2;

    /// <summary>Default system-wide shortcut for the floating quick menu.</summary>
    public const string DefaultGlobalHotkey = "Ctrl+Alt+L";

    public int Version { get; init; } = CurrentVersion;

    /// <summary>What a plain drag-and-drop does (Shift always does the other one).</summary>
    public ImportMode DefaultDropMode { get; init; } = ImportMode.Copy;

    /// <summary>Key that opens the quick menu inside LIMBOFILES, e.g. "Q" or "Ctrl+Space".</summary>
    public string QuickMenuKey { get; init; } = "Q";

    /// <summary>System-wide shortcut that opens the floating quick menu over any program (null = off).</summary>
    public string? GlobalHotkey { get; init; } = DefaultGlobalHotkey;

    /// <summary>Automatic cleanup is OFF by default and never touches pinned items.</summary>
    public bool AutoCleanupEnabled { get; init; }

    public int AutoCleanupDays { get; init; } = 30;

    /// <summary>When true (default) LIMBOFILES lists what it would delete and asks first.</summary>
    public bool AutoCleanupAsk { get; init; } = true;

    /// <summary>Closing the window keeps LIMBOFILES running in the notification area, so the shortcut keeps working (on by default).</summary>
    public bool KeepRunningInTray { get; init; } = true;

    public AppTheme Theme { get; init; } = AppTheme.Dark;

    public bool IsListView { get; init; }

    /// <summary>Inside zips and folders: list rows instead of tiles with large photo previews (tiles by default).</summary>
    public bool ContentsListView { get; init; }

    /// <summary>Width of the tiles in pixels (the size slider above the tiles), 120–300.</summary>
    public int TileSize { get; init; } = DefaultTileSize;

    public const int DefaultTileSize = 176;
    public const int MinTileSize = 120;
    public const int MaxTileSize = 300;

    public ItemSort Sort { get; init; } = ItemSort.NewestFirst;

    public ViewerBackground ViewerBackground { get; init; } = ViewerBackground.Checkerboard;

    /// <summary>3D viewer background and lighting preset (names as shown in the viewer).</summary>
    public string ModelBackground { get; init; } = "Grey";

    public string ModelLight { get; init; } = "Studio";

    /// <summary>
    /// .blend files without a real preview (none, or a screenshot of the Blender window) get a picture rendered by
    /// Blender in the background — invisible, one file at a time, never saving the file. On by default.
    /// </summary>
    public bool BlendPreviewsWithBlender { get; init; } = true;

    /// <summary>Folder the Save dialog opens in (the last one used).</summary>
    public string? LastSaveFolder { get; init; }

    /// <summary>
    /// Folders on the PC that LIMBOFILES shows directly (e.g. Downloads) — "Fetch" opens them; nothing is copied.
    /// Each storage location has its own list.
    /// </summary>
    public IReadOnlyList<string> LinkedFolders { get; init; } = [];

    /// <summary>
    /// Favourite (starred) files and folders shown from those folders, by full path. Stored items keep their star in the
    /// database instead. Each storage location has its own list.
    /// </summary>
    public IReadOnlyList<string> FavoritePaths { get; init; } = [];

    /// <summary>The user's folders inside Favorites (in their order). Favourites not in any group are listed below them.</summary>
    public IReadOnlyList<FavoriteGroup> FavoriteGroups { get; init; } = [];
}

/// <summary>
/// A folder inside Favorites. <see cref="Members"/> holds <see cref="FavoriteKeys"/> ("id:…" for stored items,
/// "path:…" for files shown from a folder). <see cref="Collapsed"/> remembers whether it is closed in the sidebar.
/// </summary>
public sealed record FavoriteGroup(string Name, IReadOnlyList<string> Members, bool Collapsed = false);

public static class FavoriteKeys
{
    public static string ForItem(string id) => "id:" + id;

    public static string ForPath(string path) => "path:" + path;

    /// <summary>Same item? Paths compare like Windows does (capitals and a trailing \ don't matter).</summary>
    public static bool Same(string a, string b)
    {
        if (a.StartsWith("path:", StringComparison.Ordinal) && b.StartsWith("path:", StringComparison.Ordinal))
            return string.Equals(Path.TrimEndingDirectorySeparator(a[5..]), Path.TrimEndingDirectorySeparator(b[5..]), StringComparison.OrdinalIgnoreCase);
        return string.Equals(a, b, StringComparison.Ordinal);
    }

    /// <summary>The group name problem, or null when the name can be used.</summary>
    public static string? GroupNameProblem(string? name, IEnumerable<FavoriteGroup> existing, string? except = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "The name can't be empty.";
        name = name.Trim();
        if (name.Length > 60) return "The name is too long (60 characters at most).";
        if (existing.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)
                              && !string.Equals(g.Name, except, StringComparison.OrdinalIgnoreCase)))
            return $"There is already a group called “{name}”.";
        return null;
    }

    /// <summary>Takes a key out of every group and, unless <paramref name="toGroup"/> is null, adds it to that group.</summary>
    public static IReadOnlyList<FavoriteGroup> Move(IReadOnlyList<FavoriteGroup> groups, string key, string? toGroup) =>
        groups.Select(g =>
        {
            var members = g.Members.Where(m => !Same(m, key)).ToList();
            if (toGroup is not null && string.Equals(g.Name, toGroup, StringComparison.OrdinalIgnoreCase)) members.Add(key);
            return g with { Members = members };
        }).ToList();

    /// <summary>A renamed file keeps its place in its group.</summary>
    public static IReadOnlyList<FavoriteGroup> Replace(IReadOnlyList<FavoriteGroup> groups, string oldKey, string newKey) =>
        groups.Select(g => g.Members.Any(m => Same(m, oldKey))
            ? g with { Members = g.Members.Select(m => Same(m, oldKey) ? newKey : m).ToList() }
            : g).ToList();
}

/// <summary>Loads and saves settings safely: a damaged file never stops LIMBOFILES and is kept for inspection.</summary>
public sealed class SettingsStore(VaultPaths paths, ILimboLog log)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _gate = new();

    public LimboSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(paths.SettingsPath)) return new LimboSettings();
                var settings = JsonSerializer.Deserialize<LimboSettings>(File.ReadAllText(paths.SettingsPath), Json);
                return Normalize(Migrate(settings ?? new LimboSettings()));
            }
            catch (Exception ex)
            {
                log.Warn($"Settings file unreadable, using defaults: {ex.Message}");
                try
                {
                    File.Copy(paths.SettingsPath, paths.SettingsPath + ".bad", overwrite: true);
                }
                catch
                {
                    // best effort
                }
                return new LimboSettings();
            }
        }
    }

    /// <summary>Writes to a temporary file first, then replaces — a crash never leaves half a settings file.</summary>
    public void Save(LimboSettings settings)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(paths.SettingsDir);
            var temp = PathGuard.EnsureInside(paths.Root, paths.SettingsPath + ".tmp");
            File.WriteAllText(temp, JsonSerializer.Serialize(Normalize(settings), Json));
            File.Move(temp, paths.SettingsPath, overwrite: true);
        }
    }

    /// <summary>
    /// Brings settings saved by an older LIMBOFILES up to date. Version 1 → 2: the background quick menu became the
    /// default, so the tray and the shortcut are switched on (an existing custom shortcut is kept). After that the
    /// user's own choices are left alone — switching the shortcut off stays off.
    /// </summary>
    internal static LimboSettings Migrate(LimboSettings s)
    {
        if (s.Version < 2)
        {
            s = s with
            {
                KeepRunningInTray = true,
                GlobalHotkey = string.IsNullOrWhiteSpace(s.GlobalHotkey) ? LimboSettings.DefaultGlobalHotkey : s.GlobalHotkey,
                Version = 2,
            };
        }
        return s;
    }

    private static LimboSettings Normalize(LimboSettings s) => s with
    {
        AutoCleanupDays = Math.Clamp(s.AutoCleanupDays, 1, 3650),
        TileSize = Math.Clamp(s.TileSize, LimboSettings.MinTileSize, LimboSettings.MaxTileSize),
        QuickMenuKey = string.IsNullOrWhiteSpace(s.QuickMenuKey) ? "Q" : s.QuickMenuKey.Trim(),
        GlobalHotkey = string.IsNullOrWhiteSpace(s.GlobalHotkey) ? null : s.GlobalHotkey.Trim(),
    };
}
