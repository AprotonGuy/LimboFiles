using System.IO.Compression;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;
using LimboFiles.Core.Workspace;

namespace LimboFiles.Tests;

/// <summary>Step F: Save (verified export), session-aware Delete and Empty LIMBOFILES.</summary>
public class StepFTests
{
    private static async Task<VaultItem> ImportAsync(TestEnv env, string path) =>
        (await env.Vault.Import.ImportAsync([path], ImportMode.Copy))[0].Item!;

    private static string MakeZip(TestEnv env)
    {
        var zip = Path.Combine(env.SourceDir, "kit.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }
        Add("Kit/scene.blend", "BLENDER");
        Add("Kit/textures/wood.png", "PNG-wood");
        Add("Kit/textures/metal.png", "PNG-metal");
        Add("Kit/readme.txt", "hello");
        return zip;
    }

    private static string NewDestination(TestEnv env, string name = "Saved")
    {
        var dir = Path.Combine(env.OutsideDir, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ===================== Save =====================

    [Fact]
    public async Task Save_copies_a_verified_normal_file_and_keeps_the_item()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("render.png", 5000, 7);
        var item = await ImportAsync(env, source);
        var destination = NewDestination(env);

        var result = await env.Vault.Export.SaveItemAsync(item, null, destination);

        Assert.True(result.IsComplete);
        var saved = Path.Combine(destination, "render.png");
        Assert.Equal(saved, Assert.Single(result.SavedPaths));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(saved));
        Assert.False(File.GetAttributes(saved).HasFlag(FileAttributes.ReadOnly), "Saved files are normal, editable files.");
        Assert.Empty(Directory.GetFiles(destination, "*.limbosave"));
        var fresh = env.Vault.Items.Get(item.Id)!;
        Assert.Equal(ItemState.Ready, fresh.State);                       // saving never removes anything
        Assert.Equal(saved, fresh.LastSavedTo);
        Assert.NotNull(fresh.LastSavedAtUtc);
    }

    [Fact]
    public async Task Save_never_overwrites_existing_files()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("notes.txt", 300, 1));
        var destination = NewDestination(env);
        File.WriteAllText(Path.Combine(destination, "notes.txt"), "mine — do not touch");

        var first = await env.Vault.Export.SaveItemAsync(item, null, destination);
        var second = await env.Vault.Export.SaveItemAsync(item, null, destination);

        Assert.Equal("mine — do not touch", File.ReadAllText(Path.Combine(destination, "notes.txt")));
        Assert.Equal(Path.Combine(destination, "notes (2).txt"), first.SavedPaths[0]);
        Assert.Equal(Path.Combine(destination, "notes (3).txt"), second.SavedPaths[0]);
    }

    [Fact]
    public async Task Save_folder_item_keeps_structure_and_empty_folders()
    {
        using var env = new TestEnv();
        env.CreateSource(@"Ship\ship.obj", 50, 1);
        env.CreateSource(@"Ship\maps\hull.png", 60, 2);
        Directory.CreateDirectory(Path.Combine(env.SourceDir, "Ship", "empty"));
        var item = await ImportAsync(env, Path.Combine(env.SourceDir, "Ship"));
        var destination = NewDestination(env);

        var result = await env.Vault.Export.SaveItemAsync(item, null, destination);

        Assert.True(result.IsComplete, string.Join("; ", result.Problems));
        Assert.Equal(2, result.Files);
        Assert.Equal(File.ReadAllBytes(Path.Combine(env.SourceDir, "Ship", "maps", "hull.png")),
            File.ReadAllBytes(Path.Combine(destination, "Ship", "maps", "hull.png")));
        Assert.True(Directory.Exists(Path.Combine(destination, "Ship", "empty")));
    }

    [Fact]
    public async Task Save_selected_archive_entries_without_extracting_into_the_vault()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, MakeZip(env));
        env.Vault.Archives.GetEntries(item);
        item = env.Vault.Items.Get(item.Id)!;
        var destination = NewDestination(env);

        var result = await env.Vault.Export.SaveItemAsync(item, ["Kit/textures", "Kit/readme.txt"], destination);

        Assert.True(result.IsComplete, string.Join("; ", result.Problems));
        Assert.Equal(3, result.Files);
        Assert.Equal("PNG-metal", File.ReadAllText(Path.Combine(destination, "textures", "metal.png")));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(destination, "readme.txt")));
        Assert.False(File.Exists(Path.Combine(destination, "scene.blend")));
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)));
        Assert.Empty(Directory.GetFileSystemEntries(env.Paths.StagingDir)); // temporary unpack folder cleaned up
    }

    [Fact]
    public async Task Save_refuses_a_damaged_stored_copy_and_leaves_nothing_behind()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("photo.jpg", 4000, 3));
        var stored = env.Paths.OriginalFile(item.Id, "photo.jpg");
        File.SetAttributes(stored, FileAttributes.Normal);
        File.WriteAllText(stored, "bit rot");                              // vault copy no longer matches its import hash
        var destination = NewDestination(env);

        var result = await env.Vault.Export.SaveItemAsync(item, null, destination);

        Assert.False(result.IsComplete);
        Assert.Contains("no longer matches", Assert.Single(result.Problems));
        Assert.Empty(Directory.GetFileSystemEntries(destination));
    }

    [Fact]
    public async Task Save_refuses_destinations_inside_LIMBOFILES()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("a.txt", 10));
        await Assert.ThrowsAsync<IOException>(() => env.Vault.Export.SaveItemAsync(item, null, env.Paths.VaultDir));
    }

    [Fact]
    public async Task Saving_session_changes_counts_as_kept()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("doc.txt", 100));
        var session = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        File.WriteAllText(env.Vault.Workspace.MainFilePath(session), "edited");
        await env.Vault.Workspace.ScanAsync(session.Id);
        Assert.True(env.Vault.Workspace.HasUnimportedChanges(session.Id));
        var destination = NewDestination(env);

        var result = await env.Vault.Export.SaveFilesAsync(env.Vault.Workspace.SessionPath(session), ["doc.txt"], destination);
        env.Vault.Workspace.MarkSaved(session.Id, ["doc.txt"]);

        Assert.True(result.IsComplete);
        Assert.Equal("edited", File.ReadAllText(Path.Combine(destination, "doc.txt")));
        Assert.False(env.Vault.Workspace.HasUnimportedChanges(session.Id));
        File.WriteAllText(env.Vault.Workspace.MainFilePath(session), "edited again");
        await env.Vault.Workspace.ScanAsync(session.Id);
        Assert.True(env.Vault.Workspace.HasUnimportedChanges(session.Id)); // a new edit is protected again
    }

    // ===================== Delete =====================

    [Fact]
    public async Task Delete_removes_clean_working_copies_but_keeps_edited_and_running_ones()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("art.psd", 500));
        var clean = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.DragOut);
        var edited = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        var running = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        File.WriteAllText(env.Vault.Workspace.MainFilePath(edited), "painted");
        bool IsRunning(WorkspaceSession s) => s.Id == running.Id;

        var plan = await env.Vault.Removal.PlanDeleteAsync([item.Id], IsRunning);

        Assert.Equal(item.Id, Assert.Single(plan.Items).Id);
        Assert.Equal(clean.Id, Assert.Single(plan.RemovedSessions).Session.Id);
        Assert.Equal(SessionKeepReason.UnimportedChanges, plan.Sessions.Single(s => s.Session.Id == edited.Id).KeepReason);
        Assert.Equal(SessionKeepReason.AppRunning, plan.Sessions.Single(s => s.Session.Id == running.Id).KeepReason);

        var result = await env.Vault.Removal.ExecuteAsync(plan, IsRunning);

        Assert.Empty(result.Problems);
        Assert.Null(env.Vault.Items.Get(item.Id));
        Assert.False(Directory.Exists(env.Paths.ItemDir(item.Id)));
        Assert.False(Directory.Exists(env.Vault.Workspace.SessionPath(clean)));
        Assert.Equal("painted", File.ReadAllText(env.Vault.Workspace.MainFilePath(edited)));  // never lost
        Assert.True(File.Exists(env.Vault.Workspace.MainFilePath(running)));
    }

    [Fact]
    public async Task Edits_made_after_the_confirmation_are_still_protected()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("model.blend", 300));
        var session = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        var plan = await env.Vault.Removal.PlanDeleteAsync([item.Id], _ => false);
        Assert.Single(plan.RemovedSessions);

        File.WriteAllText(env.Vault.Workspace.MainFilePath(session), "saved in Blender while the dialog was open");
        var result = await env.Vault.Removal.ExecuteAsync(plan, _ => false);

        Assert.Contains(session.Id, result.KeptSessionIds);
        Assert.True(File.Exists(env.Vault.Workspace.MainFilePath(session)));
    }

    // ===================== Empty =====================

    [Fact]
    public async Task Empty_shows_totals_keeps_pinned_items_on_request_and_removes_the_rest()
    {
        using var env = new TestEnv();
        var a = await ImportAsync(env, env.CreateSource("a.bin", 1000, 1));
        var b = await ImportAsync(env, env.CreateSource("b.bin", 2000, 2));
        var pinned = await ImportAsync(env, env.CreateSource("fav.bin", 3000, 3));
        env.Vault.Items.SetPinned(pinned.Id, true);
        var orphanSession = await env.Vault.Workspace.CreateAsync(a, null, WorkspaceScope.SingleFile, SessionKind.DragOut);
        var pinnedSession = await env.Vault.Workspace.CreateAsync(env.Vault.Items.Get(pinned.Id)!, null, WorkspaceScope.SingleFile, SessionKind.DragOut);

        var keep = await env.Vault.Removal.PlanEmptyAsync(keepPinned: true, _ => false);
        var all = await env.Vault.Removal.PlanEmptyAsync(keepPinned: false, _ => false);

        Assert.Equal(2, keep.Items.Count);
        Assert.Equal(3000, keep.ItemBytes);
        Assert.Equal(pinned.Id, Assert.Single(keep.KeptItems).Id);
        Assert.Equal(SessionKeepReason.ItemKept, keep.Sessions.Single(s => s.Session.Id == pinnedSession.Id).KeepReason);
        Assert.Equal(3, all.Items.Count);
        Assert.Equal(2, all.RemovedSessions.Count);
        Assert.True(all.TotalBytes > all.ItemBytes);                       // working copies count too

        var result = await env.Vault.Removal.ExecuteAsync(keep, _ => false);

        Assert.Equal(2, result.DeletedItemIds.Count);
        Assert.NotNull(env.Vault.Items.Get(pinned.Id));
        Assert.Null(env.Vault.Items.Get(b.Id));
        Assert.False(Directory.Exists(env.Vault.Workspace.SessionPath(orphanSession)));
        Assert.True(Directory.Exists(env.Vault.Workspace.SessionPath(pinnedSession)));
        Assert.True(File.Exists(Path.Combine(env.SourceDir, "a.bin")));    // originals outside LIMBOFILES untouched
    }

    [Fact]
    public async Task Empty_never_deletes_a_working_copy_with_unsaved_edits()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("scene.blend", 400));
        var session = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        File.WriteAllText(env.Vault.Workspace.MainFilePath(session), "unsaved work");

        var plan = await env.Vault.Removal.PlanEmptyAsync(keepPinned: false, _ => false);
        var result = await env.Vault.Removal.ExecuteAsync(plan, _ => false);

        Assert.Single(result.DeletedItemIds);
        Assert.Contains(session.Id, result.KeptSessionIds);
        Assert.Equal("unsaved work", File.ReadAllText(env.Vault.Workspace.MainFilePath(session)));
        Assert.NotNull(env.Vault.Sessions.Get(session.Id));                // still listed under Sessions
    }

    [Fact]
    public async Task Pinning_while_the_empty_dialog_is_open_still_protects_the_item()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("late.bin", 100));
        var plan = await env.Vault.Removal.PlanEmptyAsync(keepPinned: true, _ => false);
        env.Vault.Items.SetPinned(item.Id, true);

        var result = await env.Vault.Removal.ExecuteAsync(plan, _ => false);

        Assert.Empty(result.DeletedItemIds);
        Assert.NotNull(env.Vault.Items.Get(item.Id));
    }

    [Fact]
    public void Theme_and_save_folder_settings_survive_a_restart()
    {
        using var env = new TestEnv();
        env.Vault.Settings.Save(new LimboFiles.Core.Settings.LimboSettings { Theme = LimboFiles.Core.Settings.AppTheme.Light, LastSaveFolder = env.OutsideDir });
        var loaded = env.Reopen().Settings.Load();
        Assert.Equal(LimboFiles.Core.Settings.AppTheme.Light, loaded.Theme);
        Assert.Equal(env.OutsideDir, loaded.LastSaveFolder);
        Assert.Equal(LimboFiles.Core.Settings.AppTheme.Dark, new LimboFiles.Core.Settings.LimboSettings().Theme); // existing users keep dark
    }

    [Fact]
    public async Task Saving_several_items_into_one_folder_keeps_every_name()
    {
        using var env = new TestEnv();
        var a = await ImportAsync(env, env.CreateSource(@"one\same.txt", 10, 1));
        var b = await ImportAsync(env, env.CreateSource(@"two\same.txt", 20, 2));
        var destination = NewDestination(env);

        var first = await env.Vault.Export.SaveItemAsync(a, null, destination);
        var second = await env.Vault.Export.SaveItemAsync(b, null, destination);

        Assert.True(first.IsComplete && second.IsComplete);
        Assert.Equal(10, new FileInfo(Path.Combine(destination, "same.txt")).Length);
        Assert.Equal(20, new FileInfo(Path.Combine(destination, "same (2).txt")).Length);
    }
}