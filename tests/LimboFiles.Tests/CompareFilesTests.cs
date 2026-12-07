using LimboFiles.App.Services;

namespace LimboFiles.Tests;

public class CompareFilesTests
{
    [Fact]
    public async Task A_file_on_disk_is_compared_in_place()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "a.txt");
        File.WriteAllText(path, "hello");

        var source = await CompareFiles.CreateAsync("a.txt", () => path, () => throw new InvalidOperationException("not needed"));

        Assert.NotNull(source);
        Assert.Equal(path, source!.Path);
        Assert.Equal(5, source.SizeBytes);
        Assert.Null(source.TempFolder);
    }

    [Fact]
    public async Task A_file_inside_an_archive_gets_a_throw_away_copy_with_its_own_name()
    {
        var source = await CompareFiles.CreateAsync("docs/v1:draft.txt", () => null, () => "abc"u8.ToArray());

        Assert.NotNull(source);
        Assert.NotNull(source!.TempFolder);
        Assert.Equal("v1_draft.txt", Path.GetFileName(source.Path));
        Assert.Equal("abc", File.ReadAllText(source.Path));

        CompareFiles.Remove(source.TempFolder);
        Assert.False(Directory.Exists(source.TempFolder));
    }

    [Fact]
    public async Task Unreadable_files_give_nothing_and_remove_never_leaves_the_compare_folder()
    {
        Assert.Null(await CompareFiles.CreateAsync("x.png", () => null, () => null));

        using var env = new TestEnv();
        var outside = Path.Combine(env.SourceDir, "keep");
        Directory.CreateDirectory(outside);
        CompareFiles.Remove(outside);
        Assert.True(Directory.Exists(outside));
    }
}
