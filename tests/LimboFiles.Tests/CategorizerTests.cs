using LimboFiles.Core.Model;
using LimboFiles.Core.Util;

namespace LimboFiles.Tests;

public class CategorizerTests
{
    [Theory]
    [InlineData("a.PNG", FileCategory.Image)]
    [InlineData("a.webp", FileCategory.Image)]
    [InlineData("a.psd", FileCategory.Image)]
    [InlineData("a.zip", FileCategory.Archive)]
    [InlineData("a.7z", FileCategory.Archive)]
    [InlineData("a.RAR", FileCategory.Archive)]
    [InlineData("a.docx", FileCategory.Document)]
    [InlineData("a.pdf", FileCategory.Document)]
    [InlineData("a.mov", FileCategory.Video)]
    [InlineData("a.fbx", FileCategory.Model3D)]
    [InlineData("a.blend", FileCategory.Model3D)]
    [InlineData("a.glb", FileCategory.Model3D)]
    [InlineData("a.weirdformat", FileCategory.Other)]
    [InlineData("noextension", FileCategory.Other)]
    public void Files_are_sorted_into_sidebar_categories(string name, FileCategory expected) =>
        Assert.Equal(expected, FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(name)));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB")]
    public void Sizes_are_formatted_like_Windows(long bytes, string expected) =>
        Assert.Equal(expected, SizeFormatter.Format(bytes).Replace(',', '.'));
}
