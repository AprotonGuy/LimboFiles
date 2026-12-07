using LimboFiles.Core.Archives;
using LimboFiles.Core.Model;

namespace LimboFiles.Tests;

public class ContentsPeekTests
{
    private static ItemEntry File(string path, long size = 10) => new(path, false, size, null, null);
    private static ItemEntry Dir(string path) => new(path, true, 0, null, null);

    private static readonly ItemEntry[] Zip =
    [
        File("readme.txt", 5),
        File("offertes/offerte-v2.pdf", 20),
        File("code/Greeter-v1.cs", 30),
        File("offertes/offerte-v1.pdf", 40),
        File("code/sub/deep.cs", 50),
        Dir("empty/"),
        File("cube.glb", 60),
    ];

    [Fact]
    public void Folders_come_first_with_their_files_indented_under_them()
    {
        var list = ContentsPeek.Build(Zip);

        Assert.Equal(
            ["code", "sub", "deep.cs", "Greeter-v1.cs", "empty", "offertes", "offerte-v1.pdf", "offerte-v2.pdf", "cube.glb", "readme.txt"],
            list.Lines.Select(l => l.Name));
        Assert.Equal([0, 1, 2, 1, 0, 0, 1, 1, 0, 0], list.Lines.Select(l => l.Depth));
        var code = list.Lines[0];
        Assert.True(code.IsFolder);
        Assert.Equal(2, code.FileCount);
        Assert.Equal(80, code.SizeBytes);
        Assert.Equal(6, list.FileCount);
        Assert.Equal(4, list.FolderCount); // code, code/sub, empty, offertes
        Assert.Equal(205, list.TotalBytes);
        Assert.Equal(0, list.Hidden);
    }

    [Fact]
    public void Searching_lists_matching_files_flat_with_their_folder()
    {
        var list = ContentsPeek.Build(Zip, "OFFERTE");

        Assert.Equal(["offerte-v1.pdf", "offerte-v2.pdf"], list.Lines.Select(l => l.Name));
        Assert.All(list.Lines, l => Assert.Equal("offertes/", l.Prefix));
        Assert.All(list.Lines, l => Assert.False(l.IsFolder));
    }

    [Fact]
    public void Long_lists_are_cut_and_say_how_many_are_left()
    {
        var many = Enumerable.Range(0, 50).Select(i => File($"f{i:00}.txt")).ToList();

        var list = ContentsPeek.Build(many, max: 20);

        Assert.Equal(20, list.Lines.Count);
        Assert.Equal(30, list.Hidden);
        Assert.Equal(50, list.FileCount);
    }
}
