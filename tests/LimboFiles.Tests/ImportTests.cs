using System.Security.Cryptography;
using LimboFiles.Core;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;

namespace LimboFiles.Tests;

public class ImportTests
{
    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public async Task Single_image_is_copied_into_its_own_folder_with_original_name_and_source_kept()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("holiday photo.png", 50_000);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Copy));

        Assert.Equal(ImportStatus.Imported, result.Status);
        var item = result.Item!;
        Assert.Equal("holiday photo.png", item.OriginalName);
        Assert.Equal("png", item.Extension);
        Assert.Equal(FileCategory.Image, item.Category);
        Assert.Equal(ItemState.Ready, item.State);
        Assert.Equal(50_000, item.SizeBytes);

        var stored = env.Paths.OriginalFile(item.Id, item.OriginalName);
        Assert.True(File.Exists(stored));
        Assert.StartsWith(env.Paths.VaultDir, stored);
        Assert.Equal(Sha(source), Sha(stored));
        Assert.Equal(Sha(source), item.Sha256);
        Assert.True(File.Exists(source), "Copy mode must leave the original in place.");

        var row = env.Vault.Items.Get(item.Id)!;
        Assert.Equal(ItemState.Ready, row.State);
        Assert.Empty(Directory.GetFiles(env.Paths.StagingDir));
    }

    [Fact]
    public async Task Hundred_files_import_in_one_batch()
    {
        using var env = new TestEnv();
        var sources = Enumerable.Range(0, 100).Select(i => env.CreateSource($"img_{i:000}.jpg", 4096 + i, i)).ToList();
        var progressReports = 0;

        var results = await env.Vault.Import.ImportAsync(sources, ImportMode.Copy,
            new SyncProgress<ImportProgress>(_ => Interlocked.Increment(ref progressReports)));

        Assert.All(results, r => Assert.Equal(ImportStatus.Imported, r.Status));
        Assert.Equal(100, env.Vault.Items.GetAll().Count);
        Assert.Equal(100, Directory.GetDirectories(env.Paths.VaultDir).Length);
        Assert.Equal(101, progressReports); // initial report + one per file
        foreach (var r in results)
            Assert.Equal(Sha(r.SourcePath), Sha(env.Paths.OriginalFile(r.Item!.Id, r.Item.OriginalName)));
    }

    [Fact]
    public async Task Duplicate_file_names_become_separate_items_and_keep_their_names()
    {
        using var env = new TestEnv();
        var a = env.CreateSource(@"a\report.pdf", 1000, 1);
        var b = env.CreateSource(@"b\report.pdf", 2000, 2);

        var first = await env.Vault.Import.ImportAsync([a], ImportMode.Copy);
        var second = await env.Vault.Import.ImportAsync([b, a], ImportMode.Copy);

        var items = env.Vault.Items.GetAll();
        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal("report.pdf", i.OriginalName));
        Assert.Equal(3, items.Select(i => i.Id).Distinct().Count());
        Assert.Equal(Sha(b), Sha(env.Paths.OriginalFile(second[0].Item!.Id, "report.pdf")));
        Assert.Equal(Sha(a), Sha(env.Paths.OriginalFile(first[0].Item!.Id, "report.pdf")));
    }

    [Fact]
    public async Task Same_file_listed_twice_in_one_batch_is_imported_once()
    {
        using var env = new TestEnv();
        var a = env.CreateSource("twice.txt");

        var results = await env.Vault.Import.ImportAsync([a, a.ToUpperInvariant()], ImportMode.Copy);

        Assert.Equal(ImportStatus.Imported, results[0].Status);
        Assert.Equal(ImportStatus.Skipped, results[1].Status);
        Assert.Single(env.Vault.Items.GetAll());
    }

    [Theory]
    [InlineData("Ünïcödé — ✨ test [1] (copy) #&%@!.png")]
    [InlineData("日本語のファイル.txt")]
    [InlineData("name with  double  spaces.tar.gz")]
    [InlineData("no_extension")]
    [InlineData(".hiddenrc")]
    [InlineData("emoji 🎨🔥 render.blend")]
    public async Task Special_character_names_are_preserved(string name)
    {
        using var env = new TestEnv();
        var source = env.CreateSource(name);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Copy));

        Assert.Equal(ImportStatus.Imported, result.Status);
        Assert.Equal(name, result.Item!.OriginalName);
        Assert.True(File.Exists(env.Paths.OriginalFile(result.Item.Id, name)));
        Assert.Equal(name, env.Reopen().Items.Get(result.Item.Id)!.OriginalName);
    }

    [Fact]
    public async Task Very_long_file_name_is_imported()
    {
        using var env = new TestEnv();
        var name = new string('x', 200) + ".png";
        var source = env.CreateSource(name);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Copy));

        Assert.Equal(ImportStatus.Imported, result.Status);
        Assert.True(File.Exists(env.Paths.OriginalFile(result.Item!.Id, name)));
    }

    [Fact]
    public async Task Move_removes_original_only_after_verified_copy()
    {
        var removed = new List<string>();
        TestEnv? envRef = null;
        using var env = envRef = new TestEnv(new VaultOptions
        {
            RemoveSource = path =>
            {
                // By the time the original is removed, LIMBOFILES's copy must already be recorded as Ready.
                var item = envRef!.Vault.Items.GetAll().Single();
                Assert.Equal(ItemState.Ready, item.State);
                Assert.True(File.Exists(envRef.Paths.OriginalFile(item.Id, item.OriginalName)));
                removed.Add(path);
                File.Delete(path);
            },
        });
        var source = env.CreateSource("download.zip", 10_000);
        var hash = Sha(source);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Move));

        Assert.Equal(ImportStatus.Imported, result.Status);
        Assert.False(File.Exists(source));
        Assert.Equal([Path.GetFullPath(source)], removed);
        Assert.Equal(hash, Sha(env.Paths.OriginalFile(result.Item!.Id, "download.zip")));
    }

    [Fact]
    public async Task Move_keeps_item_when_original_cannot_be_removed()
    {
        using var env = new TestEnv(new VaultOptions { RemoveSource = _ => throw new IOException("locked") });
        var source = env.CreateSource("stubborn.png");

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Move));

        Assert.Equal(ImportStatus.ImportedSourceKept, result.Status);
        Assert.Equal(ItemState.Ready, env.Vault.Items.Get(result.Item!.Id)!.State);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task Insufficient_disk_space_fails_cleanly_and_leaves_nothing_behind()
    {
        using var env = new TestEnv(new VaultOptions { FreeSpaceProvider = _ => 10_000 });
        var source = env.CreateSource("big.mp4", 50_000);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Move));

        Assert.Equal(ImportStatus.Failed, result.Status);
        Assert.Contains("disk space", result.Message);
        Assert.Empty(env.Vault.Items.GetAll());
        Assert.Empty(Directory.GetDirectories(env.Paths.VaultDir));
        Assert.Empty(Directory.GetFiles(env.Paths.StagingDir));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task File_still_being_written_is_refused_and_nothing_is_stored()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("downloading.mp4");
        await using var writer = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.Read);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Copy));

        Assert.Equal(ImportStatus.Failed, result.Status);
        Assert.Contains("in use", result.Message);
        Assert.Empty(env.Vault.Items.GetAll());
        Assert.Empty(Directory.GetDirectories(env.Paths.VaultDir));
        Assert.Empty(Directory.GetFiles(env.Paths.StagingDir));
    }

    [Fact]
    public async Task Missing_files_and_vault_files_are_skipped_but_folders_are_imported()
    {
        using var env = new TestEnv();
        var first = await env.Vault.Import.ImportAsync([env.CreateSource("a.txt")], ImportMode.Copy);
        var insideVault = env.Paths.OriginalFile(first[0].Item!.Id, "a.txt");

        var results = await env.Vault.Import.ImportAsync(
            [env.SourceDir, Path.Combine(env.SourceDir, "missing.txt"), insideVault], ImportMode.Copy);

        // Step A changed this: folders are now imported as one item (was: skipped).
        Assert.Equal(ImportStatus.Imported, results[0].Status);
        Assert.Equal(ItemKind.Folder, results[0].Item!.Kind);
        Assert.Equal(ImportStatus.Failed, results[1].Status);
        Assert.Equal(ImportStatus.Skipped, results[2].Status);
        Assert.Equal(2, env.Vault.Items.GetAll().Count);
    }

    [Fact]
    public async Task Cancelled_import_stores_nothing()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("x.png");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Move, null, cts.Token));

        Assert.Equal(ImportStatus.Skipped, result.Status);
        Assert.Empty(env.Vault.Items.GetAll());
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task Download_mark_of_the_web_is_preserved()
    {
        using var env = new TestEnv();
        var source = env.CreateSource("from-internet.pdf");
        const string mark = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/file.pdf\r\n";
        File.WriteAllText(source + ":Zone.Identifier", mark);

        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Copy));

        var stored = env.Paths.OriginalFile(result.Item!.Id, "from-internet.pdf");
        Assert.Equal(mark, File.ReadAllText(stored + ":Zone.Identifier"));
    }

    [Fact]
    public async Task Items_survive_closing_and_reopening_LIMBOFILES()
    {
        using var env = new TestEnv();
        var results = await env.Vault.Import.ImportAsync(
            [env.CreateSource("one.png", seed: 1), env.CreateSource("two.zip", seed: 2)], ImportMode.Copy);

        var reopened = env.Reopen();
        var report = reopened.Recovery.Run();

        Assert.False(report.HasMessages);
        var items = reopened.Items.GetAll();
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal(ItemState.Ready, i.State));
        Assert.Contains(items, i => i.OriginalName == "two.zip" && i.IsArchive && i.Category == FileCategory.Archive);
        Assert.Equal(results.Select(r => r.Item!.Id).Order(), items.Select(i => i.Id).Order());
    }

    [Fact]
    [Trait("Category", "Large")]
    public async Task Large_file_is_streamed_without_loading_it_into_memory()
    {
        using var env = new TestEnv();
        var source = Path.Combine(env.SourceDir, "large.bin");
        const long size = 512L * 1024 * 1024; // 512 MB
        await using (var fs = new FileStream(source, FileMode.CreateNew))
        {
            fs.SetLength(size);
            fs.Position = size - 4;
            fs.Write([1, 2, 3, 4]);
        }

        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var result = Assert.Single(await env.Vault.Import.ImportAsync([source], ImportMode.Copy));
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

        Assert.Equal(ImportStatus.Imported, result.Status);
        Assert.Equal(size, new FileInfo(env.Paths.OriginalFile(result.Item!.Id, "large.bin")).Length);
        Assert.True(allocated < 32L * 1024 * 1024, $"Import allocated {allocated / 1024 / 1024} MB for a 512 MB file.");
    }

    /// <summary>Progress&lt;T&gt; posts to a sync context; this reports immediately for assertions.</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
