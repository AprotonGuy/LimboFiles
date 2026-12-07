using LimboFiles.Core.Linked;
using LimboFiles.Core.Locations;
using LimboFiles.Core.Model;
using LimboFiles.Core.Workspace;

namespace LimboFiles.Tests;

/// <summary>Storage locations (switching between vaults) and folders shown directly (Fetch).</summary>
public class LocationsAndLinkedFolderTests
{
    private static LocationRegistry Registry(TestEnv env) =>
        new(Path.Combine(env.OutsideDir, "locations.json"), env.Root);

    // ===================== Storage locations =====================

    [Fact]
    public void First_start_has_one_main_location_at_the_default_folder()
    {
        using var env = new TestEnv();
        var list = Registry(env).Load();
        var main = Assert.Single(list.Locations);
        Assert.Equal("Main", main.Name);
        Assert.Equal(env.Root, main.Path, ignoreCase: true);
        Assert.Equal(main.Id, list.ActiveId);
    }

    [Fact]
    public void Locations_can_be_added_renamed_activated_and_removed_without_touching_their_folders()
    {
        using var env = new TestEnv();
        var registry = Registry(env);
        var mainId = registry.Load().ActiveId;
        var second = Path.Combine(env.OutsideDir, "Project");
        Directory.CreateDirectory(second);

        var list = registry.Add("Project", second, activate: true);
        var project = list.Locations.Single(l => l.Name == "Project");
        Assert.Equal(project.Id, list.ActiveId);
        Assert.Throws<InvalidOperationException>(() => registry.Remove(project.Id)); // the open one can't be removed

        registry.Rename(mainId, "Everyday");
        registry.Activate(mainId);
        list = registry.Remove(project.Id);

        Assert.Equal("Everyday", Assert.Single(list.Locations).Name);
        Assert.True(Directory.Exists(second));                              // removed from the list, never deleted
        Assert.Equal(mainId, new LocationRegistry(registry.FilePath, env.Root).Load().ActiveId); // saved
    }

    [Fact]
    public void A_missing_drive_never_becomes_an_empty_vault()
    {
        using var env = new TestEnv();
        var registry = Registry(env);
        var gone = Path.Combine(env.OutsideDir, "UnpluggedDrive", "LIMBOFILES");
        var list = registry.Add("Archive", gone, activate: true);

        var (location, notice) = registry.ResolveStartup();

        Assert.Equal(env.Root, location.Path, ignoreCase: true);   // falls back to Main
        Assert.Contains("isn't available", notice);
        Assert.False(Directory.Exists(gone));                      // nothing was created there
        Assert.Equal(location.Id, registry.Load().ActiveId);
        Assert.Contains(registry.Load().Locations, l => l.Name == "Archive"); // still listed
    }

    [Fact]
    public void New_locations_use_empty_folders_and_never_mix_with_other_files()
    {
        using var env = new TestEnv();
        var existing = Registry(env).Load().Locations;
        var empty = Path.Combine(env.OutsideDir, "Empty");
        Directory.CreateDirectory(empty);
        var busy = Path.Combine(env.OutsideDir, "Busy");
        Directory.CreateDirectory(busy);
        File.WriteAllText(Path.Combine(busy, "holiday.jpg"), "x");

        Assert.Equal(empty, LocationRegistry.PrepareNewRoot(empty, existing).Root, ignoreCase: true);
        Assert.Equal(Path.Combine(busy, "LIMBOFILES"), LocationRegistry.PrepareNewRoot(busy, existing).Root, ignoreCase: true);
        Assert.NotNull(LocationRegistry.PrepareNewRoot(env.Root, existing).Problem);                         // already a vault
        Assert.NotNull(LocationRegistry.PrepareNewRoot(Path.Combine(env.Root, "Inside"), existing).Problem); // inside a location
        Assert.NotNull(LocationRegistry.PrepareNewRoot(@"\\server\share\LIMBOFILES", existing).Problem);    // network
        Assert.NotNull(LocationRegistry.CheckExisting(busy, existing));                                      // not a vault
    }

    [Fact]
    public async Task Summary_of_a_closed_location_is_read_without_changing_it()
    {
        using var env = new TestEnv();
        await env.Vault.Import.ImportAsync([env.CreateSource("a.bin", 1000), env.CreateSource("b.bin", 3000, 2)], ImportMode.Copy);

        var summary = LocationRegistry.Summarize(env.Root);

        Assert.Equal(2, summary!.Items);
        Assert.Equal(4000, summary.Bytes);
        Assert.Null(LocationRegistry.Summarize(Path.Combine(env.OutsideDir, "nowhere")));
    }

    [Fact]
    public void Downloads_Desktop_and_Documents_are_recognised_but_allowed_as_storage()
    {
        using var env = new TestEnv();
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Assert.Equal("Downloads", LocationRegistry.PersonalFolderOf(downloads));
        Assert.Equal("Downloads", LocationRegistry.PersonalFolderOf(Path.Combine(downloads, "LIMBOFILES")));
        Assert.Equal("Documents", LocationRegistry.PersonalFolderOf(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "x")));
        Assert.Null(LocationRegistry.PersonalFolderOf(env.OutsideDir));
        Assert.Null(LocationRegistry.PrepareNewRoot(Path.Combine(env.OutsideDir, "x"), Registry(env).Load().Locations).Problem); // the app asks show-or-store instead of refusing
    }

    // ===================== Folders shown directly (Fetch) =====================

    private static string MakeFolder(TestEnv env)
    {
        var root = Path.Combine(env.OutsideDir, "Downloads-like");
        Directory.CreateDirectory(Path.Combine(root, "Brush kit", "textures"));
        File.WriteAllText(Path.Combine(root, "poster.psd"), "psd");
        File.WriteAllText(Path.Combine(root, "Brush kit", "readme.txt"), "hi");
        File.WriteAllText(Path.Combine(root, "Brush kit", "textures", "wood.png"), "png");
        var hidden = Path.Combine(root, "secret.tmp");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        return root;
    }

    [Fact]
    public void A_linked_folder_lists_every_file_and_sub_folder_without_copying()
    {
        using var env = new TestEnv();
        var root = MakeFolder(env);
        var item = LinkedFolder.ItemFor(root);

        var entries = env.Vault.Archives.GetEntries(item);

        Assert.Equal(ItemKind.Linked, item.Kind);
        Assert.True(item.IsBrowsable);
        Assert.Equal(
            ["Brush kit", "Brush kit/readme.txt", "Brush kit/textures", "Brush kit/textures/wood.png", "poster.psd"],
            entries.Select(e => e.Path).Order(StringComparer.Ordinal));
        Assert.True(entries.Single(e => e.Path == "Brush kit/textures").IsDirectory);
        Assert.Equal(Path.Combine(root, "Brush kit", "textures", "wood.png"),
            env.Vault.Archives.GetEntryFilePath(item, entries.Single(e => e.Path.EndsWith("wood.png"))));
        Assert.Empty(env.Vault.Items.GetAll());                                   // nothing stored
        Assert.Empty(Directory.GetFileSystemEntries(env.Paths.VaultDir));         // nothing copied
        Assert.Equal(LinkedFolder.IdFor(root), LinkedFolder.ItemFor(root + "\\").Id);
    }

    [Fact]
    public void The_top_of_a_linked_folder_goes_into_the_library_sorted_by_type_without_copying()
    {
        using var env = new TestEnv();
        var root = MakeFolder(env);
        File.WriteAllText(Path.Combine(root, "photo.jpg"), "jpg");
        File.WriteAllText(Path.Combine(root, "pack.zip"), "zip");

        var items = LinkedFolder.ListTopLevel(root);

        Assert.Equal(["Brush kit", "pack.zip", "photo.jpg", "poster.psd"], items.Select(i => i.OriginalName).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(items, i => i.OriginalName == "secret.tmp");                  // hidden stays hidden
        var photo = items.Single(i => i.OriginalName == "photo.jpg");
        Assert.Equal(ItemKind.LinkedFile, photo.Kind);
        Assert.Equal(FileCategory.Image, photo.Category);
        Assert.Equal(Path.Combine(root, "photo.jpg"), photo.SourcePath);
        Assert.True(photo.IsLinked);
        Assert.Equal(0, photo.TotalStoredBytes);
        var zip = items.Single(i => i.OriginalName == "pack.zip");
        Assert.Equal(FileCategory.Archive, zip.Category);
        Assert.True(zip.IsLinkedArchive);                                          // can be opened (after taking a copy)
        Assert.True(zip.IsBrowsable);
        Assert.False(zip.IsArchive);                                               // never indexed in place
        Assert.False(photo.IsBrowsable);
        Assert.Throws<LimboFiles.Core.Archives.ArchiveException>(() => env.Vault.Archives.GetEntries(zip));
        var folder = items.Single(i => i.OriginalName == "Brush kit");
        Assert.Equal(ItemKind.Linked, folder.Kind);
        Assert.Equal(5, folder.SizeBytes);                                         // readme.txt + wood.png
        Assert.Equal(photo.Id, LinkedFolder.ListTopLevel(root).Single(i => i.OriginalName == "photo.jpg").Id); // stable id
        Assert.Empty(env.Vault.Items.GetAll());
        Assert.Empty(Directory.GetFileSystemEntries(env.Paths.VaultDir));
    }

    [Fact]
    public void Linked_sub_folders_that_point_elsewhere_are_listed_but_not_entered()
    {
        using var env = new TestEnv();
        var root = MakeFolder(env);
        var elsewhere = Path.Combine(env.OutsideDir, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "private.txt"), "not here");
        TestEnv.CreateJunction(Path.Combine(root, "shortcut-folder"), elsewhere);

        var entries = LinkedFolder.Enumerate(root);

        Assert.Contains(entries, e => e.Path == "shortcut-folder" && e.IsDirectory);
        Assert.DoesNotContain(entries, e => e.Path.Contains("private.txt"));
    }

    [Fact]
    public void Paths_can_not_escape_a_linked_folder()
    {
        using var env = new TestEnv();
        var root = MakeFolder(env);
        Assert.Throws<LimboFiles.Core.Vault.UnsafePathException>(() => LinkedFolder.FullPath(root, "../Inbox/x.txt"));
        Assert.Throws<LimboFiles.Core.Vault.UnsafePathException>(() => LinkedFolder.FullPath(root, @"C:\Windows\win.ini"));
        Assert.Equal(Path.Combine(root, "poster.psd"), LinkedFolder.FullPath(root, "poster.psd"));
    }

    [Fact]
    public void Storage_folders_and_missing_folders_can_not_be_shown_but_drives_can()
    {
        using var env = new TestEnv();
        Assert.NotNull(LinkedFolder.CheckFolder(env.Paths.VaultDir, env.Paths));
        Assert.NotNull(LinkedFolder.CheckFolder(env.Root, env.Paths));
        Assert.NotNull(LinkedFolder.CheckFolder(Path.Combine(env.OutsideDir, "missing"), env.Paths));
        Assert.Null(LinkedFolder.CheckFolder(Path.GetPathRoot(env.OutsideDir)!, env.Paths));
        Assert.Null(LinkedFolder.CheckFolder(Path.GetDirectoryName(env.Root)!, env.Paths));
        Assert.Null(LinkedFolder.CheckFolder(MakeFolder(env), env.Paths));
    }

    [Fact]
    public void A_folder_around_the_storage_hides_it_and_can_not_delete_it()
    {
        using var env = new TestEnv();
        var around = Path.GetDirectoryName(env.Root)!;
        var storageName = Path.GetFileName(env.Root);
        Assert.DoesNotContain(LinkedFolder.Enumerate(around, env.Root), e => e.Path.Split('/')[0].Equals(storageName, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(LinkedFolder.ListTopLevel(around, env.Root), i => string.Equals(i.SourcePath, env.Root, StringComparison.OrdinalIgnoreCase));
        Assert.True(LinkedFolder.HoldsStorage(env.Root, env.Paths));
        Assert.True(LinkedFolder.HoldsStorage(around, env.Paths));
        Assert.True(LinkedFolder.HoldsStorage(Path.GetPathRoot(env.Root)!, env.Paths));
        Assert.False(LinkedFolder.HoldsStorage(MakeFolder(env), env.Paths));
    }

    [Fact]
    public void Paths_inside_a_whole_drive_resolve()
    {
        var drive = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(Path.Combine(drive, "Users", "x.txt"), LinkedFolder.FullPath(drive, "Users/x.txt"));
        Assert.Throws<LimboFiles.Core.Vault.UnsafePathException>(() => LinkedFolder.FullPath(drive, ".."));
        Assert.Throws<LimboFiles.Core.Vault.UnsafePathException>(() => LinkedFolder.FullPath(drive, ""));
    }

    [Fact]
    public void Linked_folders_are_remembered_per_storage_location()
    {
        using var env = new TestEnv();
        var root = MakeFolder(env);
        env.Vault.Settings.Save(new LimboFiles.Core.Settings.LimboSettings { LinkedFolders = [root] });
        Assert.Equal([root], env.Reopen().Settings.Load().LinkedFolders);
    }
}