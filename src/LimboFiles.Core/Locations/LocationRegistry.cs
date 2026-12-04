using System.Text.Json;
using LimboFiles.Core.Vault;
using Microsoft.Data.Sqlite;

namespace LimboFiles.Core.Locations;

/// <summary>One LIMBOFILES storage folder (a vault) the user knows about.</summary>
public sealed record StorageLocation(string Id, string Name, string Path);

/// <summary>All known storage locations; exactly one is active (open) at a time.</summary>
public sealed record LocationList(IReadOnlyList<StorageLocation> Locations, string ActiveId)
{
    public StorageLocation Active => Locations.FirstOrDefault(l => l.Id == ActiveId) ?? Locations[0];
}

/// <summary>Items and size of a location that isn't open, read without changing it.</summary>
public sealed record LocationSummary(int Items, long Bytes);

/// <summary>
/// The list of storage locations ("vaults"). It lives outside every vault (by default
/// %LOCALAPPDATA%\LIMBOFILES-locations.json), so switching only changes which folder LIMBOFILES opens.
/// Removing a location from the list never deletes its folder; activating another one "closes" the current one,
/// which stays listed so the user can always switch back.
/// </summary>
public sealed class LocationRegistry
{
    /// <summary>Environment variable that points the list somewhere else (testing).</summary>
    public const string FileOverrideVariable = "LIMBOFILES_LOCATIONS_FILE";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _gate = new();

    public LocationRegistry(string filePath, string defaultRoot)
    {
        FilePath = filePath;
        DefaultRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(defaultRoot));
    }

    public string FilePath { get; }

    /// <summary>The standard location (%LOCALAPPDATA%\LIMBOFILES), used when nothing else is known.</summary>
    public string DefaultRoot { get; }

    /// <summary>
    /// The real list, next to the default vault. With LIMBOFILES_VAULT_ROOT set (testing) the list sits next to that
    /// test vault instead, so tests never change the user's own list.
    /// </summary>
    public static LocationRegistry Default()
    {
        var overrideRoot = Environment.GetEnvironmentVariable(VaultPaths.RootOverrideVariable);
        var overrideFile = Environment.GetEnvironmentVariable(FileOverrideVariable);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        var defaultRoot = string.IsNullOrWhiteSpace(overrideRoot) ? Path.Combine(localAppData, "LIMBOFILES") : overrideRoot;
        var file = !string.IsNullOrWhiteSpace(overrideFile) ? overrideFile
            : !string.IsNullOrWhiteSpace(overrideRoot) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(overrideRoot)) + "-locations.json"
            : Path.Combine(localAppData, "LIMBOFILES-locations.json");
        return new LocationRegistry(file, defaultRoot);
    }

    // ===================== Load / save =====================

    public LocationList Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(FilePath) && JsonSerializer.Deserialize<StoredList>(File.ReadAllText(FilePath), Json) is { Locations.Count: > 0 } stored)
                {
                    var locations = stored.Locations
                        .Where(l => !string.IsNullOrWhiteSpace(l.Id) && !string.IsNullOrWhiteSpace(l.Path))
                        .Select(l => new StorageLocation(l.Id, string.IsNullOrWhiteSpace(l.Name) ? System.IO.Path.GetFileName(l.Path) : l.Name.Trim(), Normalize(l.Path)))
                        .GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                        .ToList();
                    if (locations.Count > 0)
                        return new LocationList(locations, locations.Any(l => l.Id == stored.ActiveId) ? stored.ActiveId! : locations[0].Id);
                }
            }
            catch
            {
                TryKeepBadCopy();
            }
            // Stable id, so the first-run list is the same every time it's read before anything is saved.
            var main = new StorageLocation(MainId, "Main", DefaultRoot);
            return new LocationList([main], main.Id);
        }
    }

    public void Save(LocationList list)
    {
        lock (_gate)
        {
            var directory = System.IO.Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new StoredList
            {
                ActiveId = list.ActiveId,
                Locations = list.Locations.Select(l => new StoredLocation { Id = l.Id, Name = l.Name, Path = l.Path }).ToList(),
            }, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    // ===================== Changes =====================

    /// <summary>
    /// The location to open at start-up: the active one if its folder is there, otherwise the first one that is
    /// (a disconnected drive must never turn into an empty new vault). The notice explains a fallback.
    /// </summary>
    public (StorageLocation Location, string? Notice) ResolveStartup()
    {
        var list = Load();
        var active = list.Active;
        if (IsAvailable(active)) return (active, null);
        var fallback = list.Locations.FirstOrDefault(IsAvailable)
                       ?? list.Locations.FirstOrDefault(l => SamePath(l.Path, DefaultRoot))
                       ?? new StorageLocation(list.Locations.Any(l => l.Id == MainId) ? NewId() : MainId, "Main", DefaultRoot);
        if (!list.Locations.Contains(fallback)) list = list with { Locations = [.. list.Locations, fallback] };
        Save(list with { ActiveId = fallback.Id });
        return (fallback, $"The storage location “{active.Name}” ({active.Path}) isn't available — is the drive connected? LIMBOFILES opened “{fallback.Name}” instead. Switch back under Settings → Storage locations once it's available.");
    }

    public LocationList Add(string name, string path, bool activate)
    {
        var list = Load();
        var root = Normalize(path);
        if (list.Locations.FirstOrDefault(l => SamePath(l.Path, root)) is { } existing)
            return activate ? Activate(existing.Id) : list;
        var location = new StorageLocation(NewId(), string.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileName(root) : name.Trim(), root);
        var updated = new LocationList([.. list.Locations, location], activate ? location.Id : list.ActiveId);
        Save(updated);
        return updated;
    }

    public LocationList Rename(string id, string name)
    {
        var list = Load();
        if (string.IsNullOrWhiteSpace(name)) return list;
        var updated = list with { Locations = list.Locations.Select(l => l.Id == id ? l with { Name = name.Trim() } : l).ToList() };
        Save(updated);
        return updated;
    }

    /// <summary>Takes a location off the list. Its folder and files stay on disk. The active one can't be removed.</summary>
    public LocationList Remove(string id)
    {
        var list = Load();
        if (id == list.ActiveId) throw new InvalidOperationException("The open storage location can't be removed. Activate another one first.");
        var updated = list with { Locations = list.Locations.Where(l => l.Id != id).ToList() };
        Save(updated);
        return updated;
    }

    public LocationList Activate(string id)
    {
        var list = Load();
        if (list.Locations.All(l => l.Id != id)) throw new InvalidOperationException("That storage location isn't in the list any more.");
        var updated = list with { ActiveId = id };
        Save(updated);
        return updated;
    }

    // ===================== Checks =====================

    public bool IsAvailable(StorageLocation location) =>
        Directory.Exists(location.Path) || SamePath(location.Path, DefaultRoot) && DriveReady(location.Path);

    /// <summary>True when the folder already holds a LIMBOFILES vault.</summary>
    public static bool IsVault(string path) => File.Exists(System.IO.Path.Combine(path, "Database", "limbofiles.db"));

    /// <summary>Network folders can't hold the database safely (SQLite needs a local disk).</summary>
    public static bool IsNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try
        {
            return System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path)) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Works out the folder a NEW location will use, or explains why the choice can't be used. An empty folder is used
    /// as it is; a folder with other files gets a "LIMBOFILES" sub-folder, so nobody's files get mixed in.
    /// </summary>
    public static (string? Root, string? Problem) PrepareNewRoot(string chosen, IEnumerable<StorageLocation> existing)
    {
        string full;
        try
        {
            full = Normalize(chosen);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
        if (IsNetworkPath(full)) return (null, "LIMBOFILES can't keep its storage on a network folder (its database needs a local drive). Choose a folder on this PC or an external drive.");
        if (IsVault(full)) return (null, "That folder already is a LIMBOFILES storage location — use “Add existing…” instead.");

        var root = full;
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
        {
            root = System.IO.Path.Combine(full, "LIMBOFILES");
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any() && !IsVault(root))
                return (null, $"“{root}” already exists and holds other files. Choose an empty folder.");
            if (IsVault(root)) return (null, $"“{root}” already is a LIMBOFILES storage location — use “Add existing…” instead.");
        }
        return CheckOverlap(root, existing) is { } overlap ? (null, overlap) : (root, null);
    }

    /// <summary>Checks a folder picked with "Add existing…".</summary>
    public static string? CheckExisting(string chosen, IEnumerable<StorageLocation> existing)
    {
        var full = Normalize(chosen);
        if (IsNetworkPath(full)) return "LIMBOFILES can't use a storage location on a network folder (its database needs a local drive).";
        if (!IsVault(full)) return "That folder isn't a LIMBOFILES storage location (it has no LIMBOFILES database). Use “New location…” to start one.";
        var list = existing.ToList();
        return list.Any(l => SamePath(l.Path, full)) ? null : CheckOverlap(full, list);
    }

    private static string? CheckOverlap(string root, IEnumerable<StorageLocation> existing)
    {
        foreach (var location in existing)
        {
            if (SamePath(location.Path, root)) return $"“{location.Name}” already uses that folder.";
            if (IsInside(root, location.Path)) return $"That folder is inside “{location.Name}” ({location.Path}). Choose a folder outside it.";
            if (IsInside(location.Path, root)) return $"That folder contains “{location.Name}” ({location.Path}). Choose another folder.";
        }
        return null;
    }

    /// <summary>Items and size of any location, read-only (the database isn't upgraded or changed). Null if unreadable.</summary>
    public static LocationSummary? Summarize(string root)
    {
        var db = System.IO.Path.Combine(root, "Database", "limbofiles.db");
        if (!File.Exists(db)) return Directory.Exists(root) ? new LocationSummary(0, 0) : null;
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            using var connection = new SqliteConnection(cs);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*), COALESCE(SUM(size_bytes + extracted_bytes), 0) FROM items WHERE state = 1";
            using var reader = command.ExecuteReader();
            return reader.Read() ? new LocationSummary(reader.GetInt32(0), reader.GetInt64(1)) : null;
        }
        catch
        {
            return null;
        }
    }

    // ===================== Helpers =====================

    /// <summary>"Downloads", "Desktop" or "Documents" when the path is (inside) one of them — storage never goes there.</summary>
    public static string? PersonalFolderOf(string path)
    {
        var full = Normalize(path);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = new (string Name, string Path)[]
        {
            ("Downloads", System.IO.Path.Combine(profile, "Downloads")),
            ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        foreach (var (name, folder) in folders)
        {
            if (string.IsNullOrEmpty(folder)) continue;
            if (SamePath(full, folder) || IsInside(full, folder)) return name;
        }
        return null;
    }

    public static string Normalize(string path) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    private static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string path, string folder) =>
        Normalize(path).StartsWith(Normalize(folder) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool DriveReady(string path)
    {
        try
        {
            return System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path)) is { Length: > 0 } root && Directory.Exists(root);
        }
        catch
        {
            return false;
        }
    }

    private const string MainId = "main";

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private void TryKeepBadCopy()
    {
        try
        {
            if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bad", overwrite: true);
        }
        catch
        {
            // best effort
        }
    }

    private sealed class StoredList
    {
        public string? ActiveId { get; set; }
        public List<StoredLocation> Locations { get; set; } = [];
    }

    private sealed class StoredLocation
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
    }
}
