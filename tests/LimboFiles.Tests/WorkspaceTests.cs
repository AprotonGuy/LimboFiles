using System.IO.Compression;
using LimboFiles.Core.Model;
using LimboFiles.Core.Workspace;

namespace LimboFiles.Tests;

public class WorkspaceTests
{
    private static async Task<VaultItem> ImportAsync(TestEnv env, string path) =>
        (await env.Vault.Import.ImportAsync([path], ImportMode.Copy))[0].Item!;

    private static string MakeKitZip(TestEnv env)
    {
        var zip = Path.Combine(env.SourceDir, "kit.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        void Add(string name, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }
        Add("Kit/scene.blend", "BLENDER-v300");
        Add("Kit/textures/wood.png", "PNG-wood");
        Add("Kit/readme.txt", "hello");
        return zip;
    }

    [Fact]
    public async Task Working_copy_is_editable_and_the_vault_original_never_changes()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("poster.psd", 2000));
        var original = env.Paths.OriginalFile(item.Id, "poster.psd");
        var before = File.ReadAllBytes(original);

        var session = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        var copy = env.Vault.Workspace.MainFilePath(session);

        Assert.StartsWith(env.Paths.SessionsDir, copy);
        Assert.False(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
        File.WriteAllText(copy, "edited in Photoshop");                     // an external app saves
        Assert.Equal(before, File.ReadAllBytes(original));                 // vault original untouched
        Assert.True(File.GetAttributes(original).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public async Task Project_file_in_archive_gets_the_whole_archive_so_linked_textures_keep_their_paths()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, MakeKitZip(env));
        env.Vault.Archives.GetEntries(item);
        item = env.Vault.Items.Get(item.Id)!;

        Assert.Equal(WorkspaceScope.WholeItem, WorkspaceService.DefaultScope(item, "Kit/scene.blend"));
        Assert.Equal(WorkspaceScope.SingleFile, WorkspaceService.DefaultScope(item, "Kit/readme.txt"));

        var session = await env.Vault.Workspace.CreateAsync(item, "Kit/scene.blend", WorkspaceScope.WholeItem, SessionKind.OpenWith);
        var dir = env.Vault.Workspace.SessionPath(session);

        Assert.Equal("Kit/scene.blend", session.MainRelativePath);
        Assert.Equal("PNG-wood", File.ReadAllText(Path.Combine(dir, "Kit", "textures", "wood.png")));
        Assert.Equal("BLENDER-v300", File.ReadAllText(env.Vault.Workspace.MainFilePath(session)));
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)), "The archive itself was not extracted into the vault.");

        var single = await env.Vault.Workspace.CreateAsync(item, "Kit/readme.txt", WorkspaceScope.SingleFile, SessionKind.OpenWith);
        Assert.Equal("readme.txt", single.MainRelativePath);
        Assert.Single(Directory.GetFiles(env.Vault.Workspace.SessionPath(single), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Folder_item_project_file_copies_the_folder_tree()
    {
        using var env = new TestEnv();
        env.CreateSource(@"Ship\ship.obj", 50, 1);
        env.CreateSource(@"Ship\maps\hull.png", 60, 2);
        var item = await ImportAsync(env, Path.Combine(env.SourceDir, "Ship"));

        var session = await env.Vault.Workspace.CreateAsync(item, "ship.obj", WorkspaceScope.WholeItem, SessionKind.OpenWith);

        Assert.Equal("Ship/ship.obj", session.MainRelativePath);
        Assert.True(File.Exists(Path.Combine(env.Vault.Workspace.SessionPath(session), "Ship", "maps", "hull.png")));
        Assert.False(File.GetAttributes(env.Vault.Workspace.MainFilePath(session)).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public async Task Changes_are_detected_imported_back_as_new_items_and_not_offered_twice()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, MakeKitZip(env));
        var session = await env.Vault.Workspace.CreateAsync(env.Vault.Items.Get(item.Id)!, "Kit/scene.blend", WorkspaceScope.WholeItem, SessionKind.OpenWith);
        var dir = env.Vault.Workspace.SessionPath(session);

        Assert.False((await env.Vault.Workspace.ScanAsync(session.Id)).HasChanges);

        File.WriteAllText(Path.Combine(dir, "Kit", "scene.blend"), "BLENDER-v300 + my edits");
        File.WriteAllText(Path.Combine(dir, "Kit", "scene.blend1"), "backup");    // Blender writes a backup file
        File.Delete(Path.Combine(dir, "Kit", "readme.txt"));
        var scan = await env.Vault.Workspace.ScanAsync(session.Id);

        Assert.Equal(1, scan.Modified);
        Assert.Equal(1, scan.New);
        Assert.Equal(1, scan.Missing);
        Assert.True(env.Vault.Workspace.HasUnimportedChanges(session.Id));

        var before = env.Vault.Items.GetAll().Count;
        var outcomes = await env.Vault.Workspace.ImportChangesAsync(session.Id, ["Kit/scene.blend"]);

        var imported = Assert.Single(outcomes).Item!;
        Assert.Equal("scene.blend", imported.OriginalName);
        Assert.Equal(before + 1, env.Vault.Items.GetAll().Count);                    // new item; the archive is untouched
        Assert.Equal("BLENDER-v300 + my edits", File.ReadAllText(env.Paths.OriginalFile(imported.Id, "scene.blend")));
        var files = env.Vault.Sessions.GetFiles(session.Id);
        Assert.Equal(SessionFileStatus.ImportedBack, files.Single(f => f.RelativePath == "Kit/scene.blend").Status);
        Assert.Equal(SessionFileStatus.New, files.Single(f => f.RelativePath == "Kit/scene.blend1").Status);

        // Rescanning doesn't flag the imported file again; editing it again does.
        var again = await env.Vault.Workspace.ScanAsync(session.Id);
        Assert.Equal(0, again.Modified);
        File.WriteAllText(Path.Combine(dir, "Kit", "scene.blend"), "second round of edits");
        Assert.Equal(1, (await env.Vault.Workspace.ScanAsync(session.Id)).Modified);
    }

    [Fact]
    public async Task Discard_removes_only_that_session_folder()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("a.png"));
        var one = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        var two = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.DragOut);

        env.Vault.Workspace.Discard(one.Id);

        Assert.False(Directory.Exists(env.Vault.Workspace.SessionPath(one)));
        Assert.True(Directory.Exists(env.Vault.Workspace.SessionPath(two)));
        Assert.True(File.Exists(env.Paths.OriginalFile(item.Id, "a.png")));
        Assert.Null(env.Vault.Sessions.Get(one.Id));
    }

    [Fact]
    public async Task Unchanged_drag_out_copy_is_reused_but_an_edited_one_is_not()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("tex.png"));
        var first = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.DragOut);

        Assert.Equal(first.Id, (await env.Vault.Workspace.FindReusableDragOutAsync(item.Id, null))?.Id);

        File.WriteAllText(env.Vault.Workspace.MainFilePath(first), "painted over");
        Assert.Null(await env.Vault.Workspace.FindReusableDragOutAsync(item.Id, null));
    }

    [Fact]
    public async Task Sessions_survive_restart_and_reconcile_forgets_missing_folders_but_keeps_unknown_ones()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("a.txt"));
        var kept = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        var gone = await env.Vault.Workspace.CreateAsync(item, null, WorkspaceScope.SingleFile, SessionKind.OpenWith);
        Directory.Delete(env.Vault.Workspace.SessionPath(gone), recursive: true);
        var stray = Path.Combine(env.Paths.SessionsDir, "not-a-session");
        Directory.CreateDirectory(stray);

        var vault = env.Reopen();
        var messages = vault.Workspace.Reconcile();

        Assert.NotNull(vault.Sessions.Get(kept.Id));
        Assert.Null(vault.Sessions.Get(gone.Id));
        Assert.True(Directory.Exists(stray));
        Assert.Single(messages);
    }

    [Fact]
    public void Preferred_apps_are_remembered_per_extension()
    {
        using var env = new TestEnv();
        env.Vault.Sessions.SetPreference(".BLEND".TrimStart('.'), @"C:\Program Files\Blender\blender.exe", "Blender");

        Assert.Equal("Blender", env.Reopen().Sessions.GetPreference("blend")!.AppName);
        env.Vault.Sessions.SetPreference("blend", null, null);
        Assert.Null(env.Vault.Sessions.GetPreference("blend"));
    }
}
