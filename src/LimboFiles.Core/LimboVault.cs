using LimboFiles.Core.Archives;
using LimboFiles.Core.Data;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Services;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Vault;

namespace LimboFiles.Core;

public sealed class VaultOptions
{
    /// <summary>Free bytes on the vault's drive. Replaceable for tests.</summary>
    public Func<string, long>? FreeSpaceProvider { get; init; }

    /// <summary>
    /// How an original is removed after a verified "Move into LIMBOFILES".
    /// The desktop app sends it to the Recycle Bin; the default deletes it.
    /// </summary>
    public Action<string>? RemoveSource { get; init; }

    public int MaxParallelImports { get; init; } = 3;

    /// <summary>LIMBOFILES refuses imports that would leave less than this free on the drive.</summary>
    public long FreeSpaceReserveBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Archive-bomb and extraction limits.</summary>
    public ArchiveLimits ArchiveLimits { get; init; } = new();
}

/// <summary>Entry point to a LIMBOFILES vault: creates folders, migrates the database and wires the services.</summary>
public sealed class LimboVault
{
    private LimboVault(VaultPaths paths, ILimboLog log, VaultOptions options)
    {
        Paths = paths;
        Log = log;
        Database = new LimboDatabase(paths.DatabasePath);
        Items = new ItemRepository(Database);
        Journal = new OperationJournal(Database);
        Import = new ImportService(paths, Items, Journal, log, options);
        Delete = new DeleteService(paths, Items, Journal, log);
        Recovery = new RecoveryService(paths, Items, Journal, log);
        Archives = new ArchiveService(paths, Items, Journal, log, options.ArchiveLimits,
            root => options.FreeSpaceProvider is { } provider ? provider(root) : GetFreeSpace(),
            options.FreeSpaceReserveBytes);
        Settings = new SettingsStore(paths, log);
        Sessions = new SessionRepository(Database);
        Workspace = new Workspace.WorkspaceService(paths, Items, Sessions, Archives, Import, log,
            root => options.FreeSpaceProvider is { } provider ? provider(root) : GetFreeSpace(),
            options.FreeSpaceReserveBytes);
        Cleanup = new CleanupService(Items, Delete, log);
        Export = new ExportService(paths, Items, Archives, Journal, log);
        Removal = new RemovalService(Items, Delete, Workspace, log);
        Rename = new RenameService(paths, Items, Journal, log);
        Replace = new ReplaceService(paths, Items, Journal, log);
    }

    public VaultPaths Paths { get; }
    public ILimboLog Log { get; }
    public LimboDatabase Database { get; }
    public ItemRepository Items { get; }
    public OperationJournal Journal { get; }
    public ImportService Import { get; }
    public DeleteService Delete { get; }
    public RecoveryService Recovery { get; }
    public ArchiveService Archives { get; }
    public SettingsStore Settings { get; }
    public SessionRepository Sessions { get; }
    public Workspace.WorkspaceService Workspace { get; }
    public CleanupService Cleanup { get; }
    public ExportService Export { get; }
    public RemovalService Removal { get; }
    public RenameService Rename { get; }
    public ReplaceService Replace { get; }

    public static LimboVault Open(VaultPaths paths, ILimboLog log, VaultOptions? options = null)
    {
        paths.EnsureCreated();
        var vault = new LimboVault(paths, log, options ?? new VaultOptions());
        vault.Database.Migrate();
        return vault;
    }

    /// <summary>Free bytes on the drive that holds the vault, or null if unknown.</summary>
    public long? GetFreeSpace()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Paths.Root)!).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }
}
