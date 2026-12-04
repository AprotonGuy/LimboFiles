using LimboFiles.Core.Model;

namespace LimboFiles.Tests;

public class RecoveryTests
{
    [Fact]
    public void Interrupted_import_is_discarded_and_reported()
    {
        using var env = new TestEnv();
        // Simulate a crash mid-import: row in Importing state, half-written staging file and item folder.
        var id = Guid.NewGuid().ToString("N");
        env.Vault.Items.Insert(new VaultItem(id, "half.mp4", "mp4", FileCategory.Video, 1000, null, DateTime.UtcNow,
            ItemState.Importing, false, ExtractState.None, 0, ThumbState.None, null, null));
        env.Vault.Journal.Begin(OperationKind.Import, id, @"C:\somewhere\half.mp4");
        File.WriteAllBytes(env.Paths.StagingFile(id), new byte[300]);
        Directory.CreateDirectory(env.Paths.OriginalDir(id));

        var report = env.Reopen().Recovery.Run();

        Assert.Equal(1, report.DiscardedImports);
        Assert.Contains(report.Messages, m => m.Contains("half.mp4"));
        Assert.Null(env.Vault.Items.Get(id));
        Assert.False(File.Exists(env.Paths.StagingFile(id)));
        Assert.False(Directory.Exists(env.Paths.ItemDir(id)));
        Assert.Empty(env.Vault.Journal.GetRunning());
    }

    [Fact]
    public void Unknown_folders_in_the_vault_are_reported_but_kept()
    {
        using var env = new TestEnv();
        var stray = Path.Combine(env.Paths.VaultDir, "something-else");
        Directory.CreateDirectory(stray);
        File.WriteAllText(Path.Combine(stray, "keep.txt"), "keep");

        var report = env.Vault.Recovery.Run();

        Assert.Equal(1, report.UnknownFolders);
        Assert.True(File.Exists(Path.Combine(stray, "keep.txt")));
    }

    [Fact]
    public async Task Ready_item_whose_file_vanished_is_flagged_not_dropped()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("gone.png")], ImportMode.Copy))[0].Item!;
        TestEnv.ForceDelete(env.Paths.OriginalFile(item.Id, "gone.png"));

        var report = env.Vault.Recovery.Run();

        Assert.Equal(1, report.MissingFiles);
        Assert.Equal(ItemState.Error, env.Vault.Items.Get(item.Id)!.State);

        var deleted = await env.Vault.Delete.DeleteAsync(item.Id);
        Assert.True(deleted.Deleted);
    }

    [Fact]
    public void Clean_vault_produces_no_messages()
    {
        using var env = new TestEnv();
        Assert.False(env.Vault.Recovery.Run().HasMessages);
    }
}
