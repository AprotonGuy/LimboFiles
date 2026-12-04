using LimboFiles.Core.Model;
using LimboFiles.Core.Vault;

namespace LimboFiles.Tests;

public class DeleteAndSafetyTests
{
    [Fact]
    public async Task Delete_removes_folder_thumbnail_and_row_but_never_the_source()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("photo.jpg");
        var item = (await env.Vault.Import.ImportAsync([source], ImportMode.Copy))[0].Item!;
        File.WriteAllText(env.Paths.ThumbFile(item.Id), "thumb");
        Directory.CreateDirectory(Path.Combine(env.Paths.ExtractedDir(item.Id), "nested", "deeper"));
        File.WriteAllText(Path.Combine(env.Paths.ExtractedDir(item.Id), "nested", "deeper", "inner.png"), "x");
        File.SetAttributes(env.Paths.OriginalFile(item.Id, "photo.jpg"), FileAttributes.ReadOnly);

        var outcome = await env.Vault.Delete.DeleteAsync(item.Id);

        Assert.True(outcome.Deleted, outcome.Message);
        Assert.False(Directory.Exists(env.Paths.ItemDir(item.Id)));
        Assert.False(File.Exists(env.Paths.ThumbFile(item.Id)));
        Assert.Null(env.Vault.Items.Get(item.Id));
        Assert.True(File.Exists(source));
        Assert.True(Directory.Exists(env.Paths.VaultDir));
    }

    [Fact]
    public async Task Delete_with_locked_file_leaves_item_pending_and_recovery_finishes_it()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("locked.png")], ImportMode.Copy))[0].Item!;
        var stored = env.Paths.OriginalFile(item.Id, "locked.png");

        using (new FileStream(stored, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var outcome = await env.Vault.Delete.DeleteAsync(item.Id);
            Assert.False(outcome.Deleted);
            Assert.Equal(ItemState.Deleting, env.Vault.Items.Get(item.Id)!.State);
        }

        var report = env.Reopen().Recovery.Run();

        Assert.Equal(1, report.CompletedDeletes);
        Assert.Null(env.Vault.Items.Get(item.Id));
        Assert.False(Directory.Exists(env.Paths.ItemDir(item.Id)));
    }

    [Theory]
    [InlineData(@"..\outside.txt")]
    [InlineData(@"Vault\..\..\outside.txt")]
    [InlineData(@"C:\Windows\notepad.exe")]
    [InlineData("")]
    public void PathGuard_rejects_paths_outside_the_root(string relative)
    {
        using var env = new TestEnv();
        var candidate = Path.IsPathRooted(relative) ? relative : Path.Combine(env.Root, relative);
        Assert.Throws<UnsafePathException>(() => PathGuard.EnsureInside(env.Root, candidate));
    }

    [Fact]
    public void PathGuard_rejects_a_sibling_folder_with_the_same_prefix()
    {
        using var env = new TestEnv();
        Assert.Throws<UnsafePathException>(() => PathGuard.EnsureInside(env.Root, env.Root + "2\\file.txt"));
        Assert.Throws<UnsafePathException>(() => PathGuard.EnsureInside(env.Root, env.Root));
    }

    [Fact]
    public void PathGuard_rejects_paths_through_a_junction()
    {
        using var env = new TestEnv();
        var link = Path.Combine(env.Paths.VaultDir, "sneaky");
        TestEnv.CreateJunction(link, env.OutsideDir);
        try
        {
            Assert.Throws<UnsafePathException>(() => PathGuard.EnsureInside(env.Paths.VaultDir, Path.Combine(link, "x.txt")));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void Deleting_a_tree_that_contains_a_junction_never_touches_the_target()
    {
        using var env = new TestEnv();
        var precious = Path.Combine(env.OutsideDir, "precious.txt");
        File.WriteAllText(precious, "do not delete");
        var itemDir = env.Paths.ItemDir(Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(itemDir, "extracted"));
        TestEnv.CreateJunction(Path.Combine(itemDir, "extracted", "link"), env.OutsideDir);

        SafeDelete.DeleteDirectoryTree(itemDir, env.Paths.VaultDir);

        Assert.False(Directory.Exists(itemDir));
        Assert.True(File.Exists(precious));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(@"..\..\Windows")]
    [InlineData("not-a-guid")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    public void Invalid_item_ids_can_never_form_a_path(string id)
    {
        using var env = new TestEnv();
        Assert.Throws<UnsafePathException>(() => env.Paths.ItemDir(id));
    }
}
