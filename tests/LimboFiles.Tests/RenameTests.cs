using System.IO.Compression;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;
using LimboFiles.Core.Util;

namespace LimboFiles.Tests;

public class RenameTests
{
    [Fact]
    public async Task Renaming_a_stored_file_renames_its_copy_and_keeps_the_source()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("photo.jpg");
        var item = (await env.Vault.Import.ImportAsync([source], ImportMode.Copy))[0].Item!;
        File.SetAttributes(env.Paths.OriginalFile(item.Id, "photo.jpg"), FileAttributes.ReadOnly);

        var outcome = await env.Vault.Rename.RenameStoredAsync(item.Id, "  holiday.jpg ");

        Assert.True(outcome.Renamed, outcome.Message);
        Assert.Equal("holiday.jpg", outcome.Item!.OriginalName);
        Assert.Equal("holiday.jpg", env.Vault.Items.Get(item.Id)!.OriginalName);
        Assert.True(File.Exists(env.Paths.OriginalFile(item.Id, "holiday.jpg")));
        Assert.False(File.Exists(env.Paths.OriginalFile(item.Id, "photo.jpg")));
        Assert.True(File.Exists(source)); // the user's own file is never touched
        Assert.Equal(item.Sha256, outcome.Item.Sha256);
    }

    [Fact]
    public async Task A_new_extension_changes_the_category_and_capitals_only_works()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("notes.txt")], ImportMode.Copy))[0].Item!;

        var renamed = await env.Vault.Rename.RenameStoredAsync(item.Id, "notes.json");
        Assert.True(renamed.Renamed, renamed.Message);
        Assert.Equal("json", renamed.Item!.Extension);
        Assert.Equal(FileCategory.Code, renamed.Item.Category);

        var capitals = await env.Vault.Rename.RenameStoredAsync(item.Id, "Notes.json");
        Assert.True(capitals.Renamed, capitals.Message);
        Assert.Equal("Notes.json", Path.GetFileName(Directory.GetFiles(env.Paths.OriginalDir(item.Id)).Single()));
    }

    [Fact]
    public async Task A_stored_folder_can_be_renamed_also_in_capitals_only()
    {
        using var env = new TestEnv();
        env.CreateSource(Path.Combine("Renders", "a.png"));
        var item = (await env.Vault.Import.ImportAsync([Path.Combine(env.SourceDir, "Renders")], ImportMode.Copy))[0].Item!;

        Assert.True((await env.Vault.Rename.RenameStoredAsync(item.Id, "Final renders")).Renamed);
        Assert.True(File.Exists(Path.Combine(env.Paths.OriginalFile(item.Id, "Final renders"), "a.png")));

        Assert.True((await env.Vault.Rename.RenameStoredAsync(item.Id, "FINAL renders")).Renamed);
        Assert.Equal("FINAL renders", Path.GetFileName(Directory.GetDirectories(env.Paths.OriginalDir(item.Id)).Single()));
        Assert.Equal("FINAL renders", env.Vault.Items.Get(item.Id)!.OriginalName);
    }

    [Fact]
    public async Task Archives_keep_their_extension_and_bad_names_are_refused()
    {
        using var env = new TestEnv();
        var zip = Path.Combine(env.SourceDir, "pack.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("a.txt");
        var item = (await env.Vault.Import.ImportAsync([zip], ImportMode.Copy))[0].Item!;

        Assert.False((await env.Vault.Rename.RenameStoredAsync(item.Id, "pack.txt")).Renamed);
        Assert.True((await env.Vault.Rename.RenameStoredAsync(item.Id, "assets.zip")).Renamed);
        foreach (var bad in new[] { "", "   ", "a/b.zip", "what?.zip", "CON.zip", "trailing.zip.", ".." })
            Assert.False((await env.Vault.Rename.RenameStoredAsync(item.Id, bad)).Renamed, bad);
        Assert.Equal("assets.zip", env.Vault.Items.Get(item.Id)!.OriginalName);
    }

    [Fact]
    public void Files_on_the_PC_are_renamed_on_disk_but_never_over_another_file()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.OutsideDir, "draft.txt");
        File.WriteAllText(file, "x");
        File.WriteAllText(Path.Combine(env.OutsideDir, "taken.txt"), "y");

        var refused = env.Vault.Rename.RenameOnDisk(file, "taken.txt");
        Assert.False(refused.Renamed);
        Assert.Equal("y", File.ReadAllText(Path.Combine(env.OutsideDir, "taken.txt")));

        var outcome = env.Vault.Rename.RenameOnDisk(file, "final.txt");
        Assert.True(outcome.Renamed, outcome.Message);
        Assert.Equal(Path.Combine(env.OutsideDir, "final.txt"), outcome.NewPath);
        Assert.False(File.Exists(file));

        var folder = Directory.CreateDirectory(Path.Combine(env.OutsideDir, "photos")).FullName;
        Assert.True(env.Vault.Rename.RenameOnDisk(folder, "Photos").Renamed);
        Assert.Equal("Photos", Path.GetFileName(Directory.GetDirectories(env.OutsideDir).Single()));
    }

    [Fact]
    public void The_folder_holding_the_storage_can_not_be_renamed()
    {
        using var env = new TestEnv();
        var parent = Path.GetDirectoryName(env.Root)!;
        Assert.False(env.Vault.Rename.RenameOnDisk(parent, "elsewhere").Renamed);
        Assert.True(Directory.Exists(env.Root));
    }

    [Fact]
    public async Task An_interrupted_rename_is_finished_at_start_up()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("old.png")], ImportMode.Copy))[0].Item!;
        // Crash between the disk rename and the database update:
        File.Move(env.Paths.OriginalFile(item.Id, "old.png"), env.Paths.OriginalFile(item.Id, "new.psd"));

        var report = env.Reopen().Recovery.Run();

        var fixedItem = env.Vault.Items.Get(item.Id)!;
        Assert.Equal("new.psd", fixedItem.OriginalName);
        Assert.Equal("psd", fixedItem.Extension);
        Assert.Equal(ItemState.Ready, fixedItem.State);
        Assert.Equal(0, report.MissingFiles);
    }

    [Theory]
    [InlineData("photo.jpg", null)]
    [InlineData("My Folder", null)]
    [InlineData("a:b", "characters")]
    [InlineData("nul.txt", "reserves")]
    [InlineData(" lead", "start")]
    public void Name_rules(string name, string? problemContains)
    {
        var problem = FileNames.Problem(name);
        if (problemContains is null) Assert.Null(problem);
        else Assert.Contains(problemContains, problem);
    }

    [Fact]
    public void Extension_change_detection()
    {
        Assert.True(RenameService.ChangesExtension("a.png", "a.jpg", isFolder: false));
        Assert.False(RenameService.ChangesExtension("a.png", "b.PNG", isFolder: false));
        Assert.False(RenameService.ChangesExtension("v1.0", "v2.0", isFolder: true));
    }
}
