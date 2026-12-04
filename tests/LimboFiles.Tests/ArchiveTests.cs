using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LimboFiles.Core;
using LimboFiles.Core.Archives;
using LimboFiles.Core.Model;
using SharpCompress.Common;
using SharpCompress.Writers;
using ArchiveException = LimboFiles.Core.Archives.ArchiveException;

namespace LimboFiles.Tests;

public class ArchiveTests
{
    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static byte[] Bytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>Builds a zip with arbitrary (also malicious) entry names.</summary>
    private static string MakeZip(TestEnv env, string name, params (string Name, byte[] Data)[] entries)
    {
        var path = Path.Combine(env.SourceDir, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, data) in entries)
        {
            using var stream = archive.CreateEntry(entryName).Open();
            stream.Write(data);
        }
        return path;
    }

    private static async Task<VaultItem> ImportAsync(TestEnv env, string path)
    {
        var result = (await env.Vault.Import.ImportAsync([path], ImportMode.Copy))[0];
        Assert.NotNull(result.Item);
        return result.Item!;
    }

    private static VaultItem Fresh(TestEnv env, VaultItem item) => env.Vault.Items.Get(item.Id)!;

    // ---------- Sanitizer ----------

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("..\\..\\Windows\\evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("C:/Windows/evil.exe")]
    [InlineData("C:evil.exe")]
    [InlineData("file.txt:hidden")]
    [InlineData("CON")]
    [InlineData("folder/nul.txt")]
    [InlineData("com1.png")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("bad|name.txt")]
    [InlineData("")]
    [InlineData("./")]
    public void Unsafe_entry_names_are_rejected(string key) =>
        Assert.False(ArchiveEntrySanitizer.Sanitize(key).IsSafe);

    [Theory]
    [InlineData("textures/albedo.png", "textures/albedo.png")]
    [InlineData("textures\\normal.png", "textures/normal.png")]
    [InlineData("./a/./b.txt", "a/b.txt")]
    [InlineData("folder/", "folder")]
    [InlineData("Ünïcödé ✨/日本.txt", "Ünïcödé ✨/日本.txt")]
    [InlineData("console.log", "console.log")]
    public void Safe_entry_names_are_normalised(string key, string expected) =>
        Assert.Equal(expected, ArchiveEntrySanitizer.Sanitize(key).Path);

    // ---------- ZIP ----------

    [Fact]
    public async Task Zip_is_listed_without_extracting_anything()
    {
        using var env = new TestEnv();
        var zip = MakeZip(env, "pack.zip", ("textures/albedo.png", Bytes(2000, 1)), ("textures/normal.png", Bytes(3000, 2)), ("readme.txt", Bytes(10, 3)));
        var item = await ImportAsync(env, zip);

        var entries = env.Vault.Archives.GetEntries(item);

        Assert.Contains(entries, e => e.Path == "textures/albedo.png" && e.SizeBytes == 2000 && !e.IsBlocked);
        Assert.Contains(entries, e => e.Path == "textures" && e.IsDirectory); // implied folder
        Assert.Equal(IndexState.Indexed, Fresh(env, item).IndexState);
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)));
    }

    [Fact]
    public async Task Selected_files_and_folders_extract_inside_the_item_folder_read_only()
    {
        using var env = new TestEnv();
        var albedo = Bytes(5000, 1);
        var zip = MakeZip(env, "pack.zip", ("textures/albedo.png", albedo), ("textures/sub/n.png", Bytes(100, 2)), ("other.txt", Bytes(50, 3)));
        var item = await ImportAsync(env, zip);

        var result = await env.Vault.Archives.ExtractAsync(item, ["textures"]);

        Assert.Equal(2, result.Extracted);
        Assert.Empty(result.Problems);
        var target = Path.Combine(env.Paths.ExtractedDir(item.Id), "textures", "albedo.png");
        Assert.Equal(Sha(albedo), Sha(File.ReadAllBytes(target)));
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly));
        Assert.False(File.Exists(Path.Combine(env.Paths.ExtractedDir(item.Id), "other.txt")));

        var updated = Fresh(env, item);
        Assert.Equal(ExtractState.Extracted, updated.ExtractState);
        Assert.Equal(5100, updated.ExtractedBytes);
        Assert.Contains(env.Vault.Items.GetEntries(item.Id), e => e.Path == "textures/albedo.png" && e.IsExtracted);

        // Extracting everything afterwards only adds what's missing.
        var all = await env.Vault.Archives.ExtractAsync(updated, null);
        Assert.Equal(1, all.Extracted);
    }

    [Fact]
    public async Task Zip_slip_and_malicious_names_are_blocked_and_never_written()
    {
        using var env = new TestEnv();
        var zip = MakeZip(env, "evil.zip",
            ("../../escape.txt", Encoding.UTF8.GetBytes("escape")),
            ("C:/Windows/evil.txt", Encoding.UTF8.GetBytes("drive")),
            ("ok/fine.txt", Encoding.UTF8.GetBytes("fine")),
            ("data.txt:stream", Encoding.UTF8.GetBytes("ads")),
            ("NUL.txt", Encoding.UTF8.GetBytes("device")));
        var item = await ImportAsync(env, zip);

        var entries = env.Vault.Archives.GetEntries(item);
        Assert.Equal(4, entries.Count(e => e.IsBlocked));
        Assert.Contains(entries, e => e.IsBlocked && e.RejectedReason!.Contains("traversal"));

        var result = await env.Vault.Archives.ExtractAsync(Fresh(env, item), null);

        Assert.Equal(1, result.Extracted);
        Assert.Equal(4, result.Blocked);
        Assert.False(File.Exists(Path.Combine(env.Root, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(env.Paths.VaultDir, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(env.Paths.ItemDir(item.Id), "escape.txt")));
        var written = Directory.GetFiles(env.Paths.ItemDir(item.Id), "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(env.Paths.ItemDir(item.Id), p)).Order().ToList();
        Assert.Equal([Path.Combine("extracted", "ok", "fine.txt"), Path.Combine("original", "evil.zip")], written);
    }

    [Fact]
    public async Task Duplicate_and_case_colliding_names_get_suffixes()
    {
        using var env = new TestEnv();
        var zip = MakeZip(env, "dupes.zip", ("img.png", Bytes(10, 1)), ("IMG.png", Bytes(20, 2)), ("img.png", Bytes(30, 3)), ("a", Bytes(5, 4)), ("a/b.txt", Bytes(6, 5)));
        var item = await ImportAsync(env, zip);

        var files = env.Vault.Archives.GetEntries(item).Where(e => !e.IsDirectory).Select(e => e.Path).ToList();
        Assert.Contains("img.png", files);
        Assert.Contains("IMG (2).png", files);
        Assert.Contains("img (3).png", files);
        Assert.Contains("a (2)", files); // a file can't share a name with a folder
        Assert.Contains("a/b.txt", files);

        var result = await env.Vault.Archives.ExtractAsync(Fresh(env, item), null);
        Assert.True(result.Extracted == 5, $"Extracted {result.Extracted}: {string.Join(" | ", result.Problems)}");
        Assert.Equal(30, new FileInfo(Path.Combine(env.Paths.ExtractedDir(item.Id), "img (3).png")).Length);
    }

    [Fact]
    public async Task Archive_bomb_entries_are_blocked_by_compression_ratio()
    {
        using var env = new TestEnv(new VaultOptions { ArchiveLimits = new ArchiveLimits { SuspiciousSizeBytes = 1024 * 1024, MaxCompressionRatio = 100 } });
        var zip = MakeZip(env, "bomb.zip", ("zeros.bin", new byte[20 * 1024 * 1024]), ("normal.txt", Bytes(1000, 1)));
        var item = await ImportAsync(env, zip);

        var entries = env.Vault.Archives.GetEntries(item);

        Assert.Contains(entries, e => e.IsBlocked && e.RejectedReason!.Contains("bomb"));
        var result = await env.Vault.Archives.ExtractAsync(Fresh(env, item), null);
        Assert.Equal(1, result.Extracted);
        Assert.Equal(1000, Fresh(env, item).ExtractedBytes);
    }

    [Fact]
    public async Task Extraction_total_limit_stops_runaway_archives()
    {
        using var env = new TestEnv(new VaultOptions { ArchiveLimits = new ArchiveLimits { MaxTotalBytes = 5000 } });
        var zip = MakeZip(env, "big.zip", ("a.bin", Bytes(4000, 1)), ("b.bin", Bytes(4000, 2)));
        var item = await ImportAsync(env, zip);

        await Assert.ThrowsAsync<ArchiveException>(() => env.Vault.Archives.ExtractAsync(Fresh(env, item), null));
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)));
    }

    [Fact]
    public async Task Corrupt_and_truncated_archives_are_reported_not_crashing()
    {
        using var env = new TestEnv();
        var junk = env.CreateSource("not-really.zip", 4000);
        var zeros = Path.Combine(env.SourceDir, "zeros.zip");
        File.WriteAllBytes(zeros, new byte[5000]); // all-zero download: SharpCompress reads it as an empty TAR
        var tarNamedZip = Path.Combine(env.SourceDir, "disguised.zip");
        await using (var tarFile = File.Create(tarNamedZip))
        await using (var tarWriter = new TarWriter(tarFile))
            await tarWriter.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "x.txt") { DataStream = new MemoryStream([1]) });
        var good = MakeZip(env, "full.zip", ("a.bin", Bytes(200_000, 1)), ("b.bin", Bytes(200_000, 2)));
        var truncatedPath = Path.Combine(env.SourceDir, "truncated.zip");
        var bytes = File.ReadAllBytes(good);
        File.WriteAllBytes(truncatedPath, bytes[..(bytes.Length / 2)]);

        foreach (var path in new[] { junk, truncatedPath, zeros, tarNamedZip })
        {
            var item = await ImportAsync(env, path);
            Assert.Throws<ArchiveException>(() => env.Vault.Archives.GetEntries(item));
            var failed = Fresh(env, item);
            Assert.Equal(IndexState.Failed, failed.IndexState);
            Assert.False(string.IsNullOrWhiteSpace(failed.IndexError));
            Assert.Throws<ArchiveException>(() => env.Vault.Archives.GetEntries(failed)); // cached, no re-read
        }
    }

    [Fact]
    public async Task Image_inside_archive_is_read_for_preview_without_extracting()
    {
        using var env = new TestEnv();
        var image = Bytes(3000, 9);
        var item = await ImportAsync(env, MakeZip(env, "imgs.zip", ("shots/a.png", image), ("shots/b.png", Bytes(10, 1))));
        var entry = env.Vault.Archives.GetEntries(item).Single(e => e.Path == "shots/a.png");

        var data = env.Vault.Archives.ReadEntryBytes(Fresh(env, item), entry);

        Assert.Equal(Sha(image), Sha(data!));
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)));
    }

    [Fact]
    public async Task Clearing_extracted_files_keeps_the_archive_and_delete_removes_everything()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, MakeZip(env, "p.zip", ("a.txt", Bytes(100, 1)), ("b/c.txt", Bytes(100, 2))));
        await env.Vault.Archives.ExtractAsync(item, null);

        var freed = env.Vault.Archives.ClearExtracted(Fresh(env, item));

        Assert.Equal(200, freed);
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)));
        Assert.True(File.Exists(env.Paths.OriginalFile(item.Id, "p.zip")));
        Assert.All(env.Vault.Items.GetEntries(item.Id), e => Assert.False(e.IsExtracted));
        Assert.Equal(0, Fresh(env, item).ExtractedBytes);

        await env.Vault.Archives.ExtractAsync(Fresh(env, item), null);
        Assert.True((await env.Vault.Delete.DeleteAsync(item.Id)).Deleted);
        Assert.False(Directory.Exists(env.Paths.ItemDir(item.Id)));
        Assert.Empty(env.Vault.Items.GetEntries(item.Id));
    }

    [Fact]
    public async Task Interrupted_extraction_is_cleaned_up_at_startup()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, MakeZip(env, "p.zip", ("a.txt", Bytes(100, 1)), ("b.txt", Bytes(100, 2))));
        await env.Vault.Archives.ExtractAsync(item, ["a.txt"]);
        // Simulate a crash mid-way through extracting b.txt.
        env.Vault.Items.SetExtractState(item.Id, ExtractState.Extracting, 0);
        var partial = Path.Combine(env.Paths.ExtractedDir(item.Id), "b.txt.limbopart");
        File.WriteAllBytes(partial, new byte[40]);

        env.Reopen().Recovery.Run();

        Assert.False(File.Exists(partial));
        var recovered = Fresh(env, item);
        Assert.Equal(ExtractState.Extracted, recovered.ExtractState);
        Assert.Equal(100, recovered.ExtractedBytes);
    }

    [Fact]
    public async Task Search_finds_items_by_files_inside_them()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, MakeZip(env, "kit.zip", ("Character/Textures/Hero_Albedo.png", Bytes(10, 1))));
        env.Vault.Archives.GetEntries(item);
        env.CreateSource(@"Folder\maps\rock_normal.png");
        var folder = await ImportAsync(env, Path.Combine(env.SourceDir, "Folder"));

        Assert.Contains(item.Id, env.Vault.Items.FindItemIdsByEntry("albedo"));
        Assert.Contains(item.Id, env.Vault.Items.FindItemIdsByEntry("textures hero"));
        Assert.Contains(folder.Id, env.Vault.Items.FindItemIdsByEntry("rock_normal"));
        Assert.Empty(env.Vault.Items.FindItemIdsByEntry("albedo rock"));
        Assert.Empty(env.Vault.Items.FindItemIdsByEntry("100%_"));
    }

    // ---------- Other formats ----------

    [Fact]
    public async Task Tar_gz_is_listed_and_extracted_and_links_are_blocked()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "assets.tar.gz");
        var model = Bytes(4000, 7);
        await using (var file = File.Create(path))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        await using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "models/ship.obj") { DataStream = new MemoryStream(model) });
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "models/link") { LinkName = "/etc/passwd" });
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "../../outside.txt") { DataStream = new MemoryStream([1, 2, 3]) });
        }
        var item = await ImportAsync(env, path);

        var entries = env.Vault.Archives.GetEntries(item);
        Assert.Contains(entries, e => e.Path == "models/ship.obj" && !e.IsBlocked);
        Assert.Contains(entries, e => e.IsBlocked && e.RejectedReason!.Contains("Link"));
        Assert.Contains(entries, e => e.IsBlocked && e.RejectedReason!.Contains("traversal"));

        var result = await env.Vault.Archives.ExtractAsync(Fresh(env, item), null);

        Assert.Equal(1, result.Extracted);
        Assert.Equal(Sha(model), Sha(File.ReadAllBytes(Path.Combine(env.Paths.ExtractedDir(item.Id), "models", "ship.obj"))));
        Assert.False(File.Exists(Path.Combine(env.Paths.ExtractedDir(item.Id), "models", "link")));
    }

    [Fact]
    public async Task Single_gz_file_uses_the_archive_name()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "notes.txt.gz");
        var data = Encoding.UTF8.GetBytes(new string('x', 5000));
        await using (var file = File.Create(path))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            gzip.Write(data);
        var item = await ImportAsync(env, path);

        var entry = Assert.Single(env.Vault.Archives.GetEntries(item), e => !e.IsDirectory);
        Assert.False(entry.IsBlocked, entry.RejectedReason);
        var result = await env.Vault.Archives.ExtractAsync(Fresh(env, item), null);

        Assert.Equal(1, result.Extracted);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(env.Paths.ExtractedDir(item.Id), entry.Path)));
    }

    [Fact]
    public async Task SevenZip_archive_is_listed_previewed_and_extracted()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "kit.7z");
        var a = Bytes(30_000, 1);
        var b = Bytes(20_000, 2);
        await using (var file = File.Create(path))
        using (var writer = WriterFactory.OpenWriter(file, ArchiveType.SevenZip, new WriterOptions(CompressionType.LZMA)))
        {
            writer.Write("textures/a.png", new MemoryStream(a), DateTime.Now);
            writer.Write("b.bin", new MemoryStream(b), DateTime.Now);
        }
        var item = await ImportAsync(env, path);

        var entries = env.Vault.Archives.GetEntries(item);
        Assert.Contains(entries, e => e.Path == "textures/a.png" && e.SizeBytes == 30_000);
        Assert.Equal(Sha(a), Sha(env.Vault.Archives.ReadEntryBytes(Fresh(env, item), entries.Single(e => e.Path == "textures/a.png"))!));

        var result = await env.Vault.Archives.ExtractAsync(Fresh(env, item), ["b.bin"]);
        Assert.Equal(1, result.Extracted);
        Assert.Equal(Sha(b), Sha(File.ReadAllBytes(Path.Combine(env.Paths.ExtractedDir(item.Id), "b.bin"))));
    }

    [Fact]
    public async Task Large_zip_extracts_without_loading_it_into_memory()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "large.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var chunk = Bytes(1 << 20, 3);
            for (var i = 0; i < 3; i++)
            {
                using var stream = archive.CreateEntry($"part{i}.bin", CompressionLevel.NoCompression).Open();
                for (var j = 0; j < 100; j++) stream.Write(chunk); // 100 MB per entry
            }
        }
        var item = await ImportAsync(env, path);

        var before = GC.GetTotalAllocatedBytes(precise: true);
        var result = await env.Vault.Archives.ExtractAsync(item, null);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        Assert.Equal(3, result.Extracted);
        Assert.Equal(300L << 20, Fresh(env, item).ExtractedBytes);
        Assert.True(allocated < 64L << 20, $"Extraction allocated {allocated >> 20} MB for 300 MB of data.");
    }

    [Fact]
    public void Database_is_upgraded_to_the_current_schema()
    {
        using var env = new TestEnv();
        using var check = env.Vault.Database.Open();
        using var command = check.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal((long)LimboFiles.Core.Data.LimboDatabase.CurrentSchemaVersion, command.ExecuteScalar());
    }
}
