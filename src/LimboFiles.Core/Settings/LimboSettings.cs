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
    public int Version { get; init; } = 1;

    /// <summary>What a plain drag-and-drop does (Shift always does the other one).</summary>
    public ImportMode DefaultDropMode { get; init; } = ImportMode.Copy;

    /// <summary>Key that opens the quick menu inside LIMBOFILES, e.g. "Q" or "Ctrl+Space".</summary>
    public string QuickMenuKey { get; init; } = "Q";

    /// <summary>Optional system-wide shortcut that brings LIMBOFILES forward with the quick menu open (null = off).</summary>
    public string? GlobalHotkey { get; init; }

    /// <summary>Automatic cleanup is OFF by default and never touches pinned items.</summary>
    public bool AutoCleanupEnabled { get; init; }

    public int AutoCleanupDays { get; init; } = 30;

    /// <summary>When true (default) LIMBOFILES lists what it would delete and asks first.</summary>
    public bool AutoCleanupAsk { get; init; } = true;

    /// <summary>Closing the window keeps LIMBOFILES running in the notification area (off by default).</summary>
    public bool KeepRunningInTray { get; init; }

    public AppTheme Theme { get; init; } = AppTheme.Dark;

    public bool IsListView { get; init; }

    /// <summary>Inside zips and folders: list rows instead of tiles with large photo previews (tiles by default).</summary>
    public bool ContentsListView { get; init; }

    public ItemSort Sort { get; init; } = ItemSort.NewestFirst;

    public ViewerBackground ViewerBackground { get; init; } = ViewerBackground.Checkerboard;

    /// <summary>3D viewer background and lighting preset (names as shown in the viewer).</summary>
    public string ModelBackground { get; init; } = "Dark";

    public string ModelLight { get; init; } = "Studio";

    /// <summary>Folder the Save dialog opens in (the last one used).</summary>
    public string? LastSaveFolder { get; init; }

    /// <summary>
    /// Folders on the PC that LIMBOFILES shows directly (e.g. Downloads) — "Fetch" opens them; nothing is copied.
    /// Each storage location has its own list.
    /// </summary>
    public IReadOnlyList<string> LinkedFolders { get; init; } = [];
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
                return Normalize(settings ?? new LimboSettings());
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

    private static LimboSettings Normalize(LimboSettings s) => s with
    {
        AutoCleanupDays = Math.Clamp(s.AutoCleanupDays, 1, 3650),
        QuickMenuKey = string.IsNullOrWhiteSpace(s.QuickMenuKey) ? "Q" : s.QuickMenuKey.Trim(),
        GlobalHotkey = string.IsNullOrWhiteSpace(s.GlobalHotkey) ? null : s.GlobalHotkey.Trim(),
    };
}
