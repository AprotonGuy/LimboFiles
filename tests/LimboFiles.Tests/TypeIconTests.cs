using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using LimboFiles.App.ViewModels;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;

namespace LimboFiles.Tests;

public class TypeIconTests
{
    [Theory]
    [InlineData("report.pdf", "TypeIcon.Pdf")]
    [InlineData("budget.xlsx", "TypeIcon.Sheet")]
    [InlineData("data.csv", "TypeIcon.Sheet")]
    [InlineData("pitch.pptx", "TypeIcon.Slides")]
    [InlineData("letter.docx", "TypeIcon.Document")]
    [InlineData("notes.txt", "TypeIcon.Document")]
    [InlineData("backup.7z", "TypeIcon.Zip")]
    [InlineData("tool.py", "TypeIcon.Code")]
    [InlineData("texture.psd", "TypeIcon.Image")]
    [InlineData("logo.eps", "TypeIcon.Vector")]
    [InlineData("clip.mp4", "TypeIcon.Video")]
    [InlineData("robot.glb", "TypeIcon.Model")]
    [InlineData("song.mp3", "TypeIcon.Audio")]
    [InlineData("setup.exe", "TypeIcon.Other")]
    [InlineData("README", "TypeIcon.Other")]
    public void Files_get_the_icon_of_their_type(string name, string expected)
    {
        var ext = FileCategorizer.NormalizeExtension(name);
        Assert.Equal(expected, TypeIcons.KeyFor(false, FileCategorizer.Categorize(ext), ext));
    }

    [Fact]
    public void Folders_get_the_folder_icon()
    {
        Assert.Equal("TypeIcon.Folder", TypeIcons.KeyFor(true, FileCategory.Other, ""));
    }

    [Fact]
    public void Every_icon_the_code_can_ask_for_exists_in_the_theme()
    {
        var xaml = XDocument.Load(Path.Combine(SourceDir(), "..", "..", "src", "LimboFiles.App", "Themes", "TypeIcons.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var keys = xaml.Root!.Elements().Select(e => (string?)e.Attribute(x + "Key")).ToHashSet();
        foreach (var name in new[] { "Folder", "Zip", "Document", "Pdf", "Sheet", "Slides", "Code", "Image", "Vector", "Video", "Audio", "Model", "Other" })
            Assert.Contains("TypeIcon." + name, keys);
    }

    private static string SourceDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
