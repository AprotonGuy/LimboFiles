using System.Security.Cryptography;
using LimboFiles.Core;
using LimboFiles.Core.Data;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;
using Microsoft.Data.Sqlite;

namespace LimboFiles.Tests;

/// <summary>Step A: rename/storage layout, read-only originals, folder import, Vectors, pins, schema v2.</summary>
public class StepATests
{
    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public void Storage_uses_the_LIMBOFILES_layout()
    {
        using var env = new TestEnv();
        Assert.Equal(Path.Combine(env.Root, "Database", "limbofiles.db"), env.Paths.DatabasePath);
        Assert.True(File.Exists(env.Paths.DatabasePath));
        Assert.True(Directory.Exists(Path.Combine(env.Root, "Thumbnails")));
        Assert.True(Directory.Exists(Path.Combine(env.Root, "Settings")));
    }

    [Fact]
    public async Task Stored_originals_are_read_only_and_still_deletable()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("art.png")], ImportMode.Copy))[0].Item!;
        var stored = env.Paths.OriginalFile(item.Id, "art.png");

        Assert.True(File.GetAttributes(stored).HasFlag(FileAttributes.ReadOnly));
        Assert.ThrowsAny<UnauthorizedAccessException>(() => File.WriteAllText(stored, "overwrite"));

        Assert.True((await env.Vault.Delete.DeleteAsync(item.Id)).Deleted);
        Assert.False(File.Exists(stored));
    }

    [Fact]
    public async Task Folder_is_imported_as_one_item_with_structure_hashes_and_read_only_files()
    {
        using var env = new TestEnv();
        var a = env.CreateSource(@"Pack\textures\albedo.png", 3000, 1);
        var b = env.CreateSource(@"Pack\textures\normal.png", 4000, 2);
        var c = env.CreateSource(@"Pack\readme.txt", 500, 3);
        Directory.CreateDirectory(Path.Combine(env.SourceDir, "Pack", "empty"));
        var folder = Path.Combine(env.SourceDir, "Pack");

        var result = Assert.Single(await env.Vault.Import.ImportAsync([folder], ImportMode.Copy));

        Assert.Equal(ImportStatus.Imported, result.Status);
        var item = result.Item!;
        Assert.Equal(ItemKind.Folder, item.Kind);
        Assert.Equal("Pack", item.OriginalName);
        Assert.Equal(7500, item.SizeBytes);
        Assert.Equal(FileCategory.Other, item.Category); // mixed content

        var root = env.Paths.OriginalFile(item.Id, "Pack");
        Assert.Equal(Sha(a), Sha(Path.Combine(root, "textures", "albedo.png")));
        Assert.Equal(Sha(b), Sha(Path.Combine(root, "textures", "normal.png")));
        Assert.Equal(Sha(c), Sha(Path.Combine(root, "readme.txt")));
        Assert.True(Directory.Exists(Path.Combine(root, "empty")));
        Assert.True(File.GetAttributes(Path.Combine(root, "readme.txt")).HasFlag(FileAttributes.ReadOnly));
        Assert.True(Directory.Exists(folder), "Copy mode keeps the original folder.");

        var entries = env.Vault.Items.GetEntries(item.Id);
        Assert.Contains(entries, e => e.Path == "textures/albedo.png" && e.Sha256 == Sha(a) && e.SizeBytes == 3000);
        Assert.Contains(entries, e => e.Path == "empty" && e.IsDirectory);
        Assert.Equal(new EntryStats(3, 2), env.Vault.Items.GetEntryStats(item.Id));

        Assert.False(env.Reopen().Recovery.Run().HasMessages);
        Assert.True((await env.Vault.Delete.DeleteAsync(item.Id)).Deleted);
        Assert.False(Directory.Exists(env.Paths.ItemDir(item.Id)));
        Assert.True(File.Exists(a), "Deleting the vault copy never touches the source.");
    }

    [Fact]
    public async Task Folder_of_one_file_type_gets_that_category()
    {
        using var env = new TestEnv();
        env.CreateSource(@"Shots\1.png", seed: 1);
        env.CreateSource(@"Shots\2.jpg", seed: 2);

        var item = (await env.Vault.Import.ImportAsync([Path.Combine(env.SourceDir, "Shots")], ImportMode.Copy))[0].Item!;

        Assert.Equal(FileCategory.Image, item.Category);
    }

    [Fact]
    public async Task Moving_a_folder_removes_the_original_only_after_verification()
    {
        using var env = new TestEnv();
        env.CreateSource(@"MoveMe\x.bin", 2000);
        var folder = Path.Combine(env.SourceDir, "MoveMe");

        var result = Assert.Single(await env.Vault.Import.ImportAsync([folder], ImportMode.Move));

        Assert.Equal(ImportStatus.Imported, result.Status);
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(env.Paths.OriginalFile(result.Item!.Id, "MoveMe"), "x.bin")));
    }

    [Fact]
    public async Task Links_inside_a_folder_are_skipped_and_reported_never_followed()
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.OutsideDir, "secret.txt"), "outside");
        env.CreateSource(@"WithLink\real.txt");
        var link = Path.Combine(env.SourceDir, "WithLink", "link");
        TestEnv.CreateJunction(link, env.OutsideDir);
        try
        {
            var result = Assert.Single(await env.Vault.Import.ImportAsync([Path.Combine(env.SourceDir, "WithLink")], ImportMode.Copy));

            Assert.Equal(ImportStatus.ImportedWithNotes, result.Status);
            Assert.Contains("link", result.Message);
            var root = env.Paths.OriginalFile(result.Item!.Id, "WithLink");
            Assert.True(File.Exists(Path.Combine(root, "real.txt")));
            Assert.False(Directory.Exists(Path.Combine(root, "link")));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task Drive_roots_and_folders_containing_the_vault_are_refused()
    {
        using var env = new TestEnv();
        var results = await env.Vault.Import.ImportAsync(
            [Path.GetPathRoot(env.Root)!, Path.GetDirectoryName(env.Root)!], ImportMode.Copy);

        Assert.All(results, r => Assert.Equal(ImportStatus.Skipped, r.Status));
        Assert.Contains("drive", results[0].Message);
        Assert.Contains("own storage", results[1].Message);
        Assert.Empty(env.Vault.Items.GetAll());
    }

    [Fact]
    public void Interrupted_folder_import_leaves_no_staging_folder_behind()
    {
        using var env = new TestEnv();
        var id = Guid.NewGuid().ToString("N");
        env.Vault.Items.Insert(new VaultItem(id, "Half", "", FileCategory.Other, 0, null, DateTime.UtcNow,
            ItemState.Importing, false, ExtractState.None, 0, ThumbState.None, null, null, ItemKind.Folder));
        var staging = env.Paths.StagingFile(id);
        Directory.CreateDirectory(Path.Combine(staging, "sub"));
        File.WriteAllText(Path.Combine(staging, "sub", "part.bin"), "x");

        var report = env.Reopen().Recovery.Run();

        Assert.Equal(1, report.DiscardedImports);
        Assert.False(Directory.Exists(staging));
        Assert.Empty(Directory.GetFileSystemEntries(env.Paths.StagingDir));
    }

    [Fact]
    public async Task Pins_survive_a_restart()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("fav.blend")], ImportMode.Copy))[0].Item!;

        env.Vault.Items.SetPinned(item.Id, true);

        Assert.True(env.Reopen().Items.Get(item.Id)!.IsPinned);
    }

    [Theory]
    [InlineData("logo.svg")]
    [InlineData("print.eps")]
    [InlineData("poster.ai")]
    public void Vector_files_have_their_own_category(string name) =>
        Assert.Equal(FileCategory.Vector, FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(name)));

    [Fact]
    public void Version_1_database_is_upgraded_in_place()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "old.db");
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = LimboDatabase.Schema.V1 + """
                PRAGMA user_version = 1;
                INSERT INTO items (id, original_name, extension, category, size_bytes, imported_at_utc, state)
                VALUES ('0123456789abcdef0123456789abcdef', 'logo.svg', 'svg', 1, 10, '2026-01-01T00:00:00.0000000Z', 1);
                """;
            command.ExecuteNonQuery();
        }

        var db = new LimboDatabase(path);
        db.Migrate();

        var item = new ItemRepository(db).Get("0123456789abcdef0123456789abcdef")!;
        Assert.Equal(FileCategory.Vector, item.Category);
        Assert.Equal(ItemKind.File, item.Kind);
        Assert.False(item.IsPinned);
        using var check = db.Open();
        using var version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version;";
        Assert.Equal((long)LimboDatabase.CurrentSchemaVersion, version.ExecuteScalar());
    }
}
