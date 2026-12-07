using System.IO.Compression;
using System.Text;
using LimboFiles.Core.Model;
using LimboFiles.Core.Models3D;

namespace LimboFiles.Tests;

public class ModelSourceTests
{
    private static string Read(Stream? stream)
    {
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Single_vault_file_serves_only_itself()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "cube.obj");
        File.WriteAllText(path, "v 0 0 0");
        File.WriteAllText(Path.Combine(env.SourceDir, "secret.txt"), "nope");
        var source = new SingleFileModelSource(path);

        Assert.Equal("cube.obj", source.MainPath);
        Assert.Equal("v 0 0 0", Read(source.Open("cube.obj")));
        Assert.Null(source.Open("secret.txt"));
        Assert.Null(source.Open("../secret.txt"));
    }

    [Fact]
    public void Pair_source_keeps_each_side_to_its_own_files()
    {
        using var env = new TestEnv();
        var left = Path.Combine(env.SourceDir, "left");
        var right = Path.Combine(env.SourceDir, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        File.WriteAllText(Path.Combine(left, "robot.obj"), "v 1 1 1");
        File.WriteAllText(Path.Combine(right, "robot.obj"), "v 2 2 2");
        File.WriteAllText(Path.Combine(right, "secret.txt"), "nope");
        var pair = new PairModelSource(new SingleFileModelSource(Path.Combine(left, "robot.obj")),
            new SingleFileModelSource(Path.Combine(right, "robot.obj")));

        Assert.Equal("a/robot.obj", pair.LeftPath);
        Assert.Equal("b/robot.obj", pair.RightPath);
        Assert.Equal("v 1 1 1", Read(pair.Open("a/robot.obj")));
        Assert.Equal("v 2 2 2", Read(pair.Open("b/robot.obj")));
        Assert.Null(pair.Open("robot.obj"));
        Assert.Null(pair.Open("b/secret.txt"));
        Assert.Null(pair.Open("a/../b/robot.obj"));
        Assert.Null(pair.Open("c/robot.obj"));
    }

    [Fact]
    public void Folder_source_resolves_relative_and_by_name_but_never_escapes()
    {
        using var env = new TestEnv();
        var root = Path.Combine(env.SourceDir, "Kit");
        Directory.CreateDirectory(Path.Combine(root, "models"));
        Directory.CreateDirectory(Path.Combine(root, "textures"));
        File.WriteAllText(Path.Combine(root, "models", "ship.obj"), "mtllib ship.mtl");
        File.WriteAllText(Path.Combine(root, "models", "ship.mtl"), "newmtl hull");
        File.WriteAllText(Path.Combine(root, "textures", "hull.png"), "PNG");
        File.WriteAllText(Path.Combine(env.OutsideDir, "secret.txt"), "outside");

        var source = new FolderModelSource(root, "models/ship.obj");

        Assert.Equal("models/ship.obj", source.MainPath);
        Assert.Equal("newmtl hull", Read(source.Open("models/ship.mtl")));
        Assert.Equal("PNG", Read(source.Open("textures/hull.png")));                // browser-normalised ../textures/hull.png
        Assert.Equal("PNG", Read(source.Open("C%3A/Users/artist/Work/hull.png")));    // absolute path from the artist's PC → by name
        Assert.Equal("PNG", Read(source.Open("HULL.PNG")));                           // case-insensitive by name
        Assert.Null(source.Open("../Outside/secret.txt"));
        Assert.Null(source.Open("..%2F..%2FOutside%2Fsecret.txt"));
        Assert.Null(source.Open("secret.txt"));                                        // not inside the folder
        Assert.Null(source.Open("C:/Windows/win.ini"));
    }

    [Fact]
    public async Task Archive_source_serves_model_and_textures_without_extracting()
    {
        using var env = new TestEnv();
        var zip = Path.Combine(env.SourceDir, "kit.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
            Add("Kit/models/ship.obj", "mtllib ship.mtl");
            Add("Kit/models/ship.mtl", "map_Kd ../textures/hull.png");
            Add("Kit/textures/hull.png", "PNG");
            Add("../evil.png", "never");
        }
        var item = (await env.Vault.Import.ImportAsync([zip], ImportMode.Copy))[0].Item!;
        var entries = env.Vault.Archives.GetEntries(item);
        var main = entries.Single(e => e.Path == "Kit/models/ship.obj");

        var source = new ArchiveModelSource(env.Vault.Items.Get(item.Id)!, entries, main, env.Vault.Archives);

        Assert.Equal("Kit/models/ship.obj", source.MainPath);
        Assert.Equal("mtllib ship.mtl", Read(source.Open("Kit/models/ship.obj")));
        Assert.Equal("PNG", Read(source.Open("Kit/textures/hull.png")));
        Assert.Equal("PNG", Read(source.Open("somewhere/else/hull.png")));
        Assert.Null(source.Open("../evil.png"));
        Assert.Null(source.Open("evil.png"));        // blocked entry is never served
        Assert.False(Directory.Exists(env.Paths.ExtractedDir(item.Id)));
    }

    [Theory]
    [InlineData("https://app.limbofiles/index.html", ViewerRequestPolicy.Decision.AllowViewerApp, null)]
    [InlineData("https://model.limbofiles/Kit/models/ship.obj", ViewerRequestPolicy.Decision.ServeModelFile, "Kit/models/ship.obj")]
    [InlineData("blob:https://app.limbofiles/1234", ViewerRequestPolicy.Decision.AllowViewerApp, null)]
    [InlineData("https://tracker.example/pixel.png", ViewerRequestPolicy.Decision.Block, null)]
    [InlineData("http://model.limbofiles/x.obj", ViewerRequestPolicy.Decision.Block, null)]
    [InlineData("file:///C:/Windows/win.ini", ViewerRequestPolicy.Decision.Block, null)]
    [InlineData("https://model.limbofiles.evil.com/x", ViewerRequestPolicy.Decision.Block, null)]
    public void Viewer_may_only_reach_its_own_files(string url, ViewerRequestPolicy.Decision decision, string? path)
    {
        var result = ViewerRequestPolicy.Classify(url);
        Assert.Equal(decision, result.Decision);
        Assert.Equal(path, result.ModelPath);
    }

    [Theory]
    [InlineData("glb", true)]
    [InlineData("GLTF", true)]
    [InlineData("obj", true)]
    [InlineData("stl", true)]
    [InlineData("fbx", true)]
    [InlineData("dae", true)]
    [InlineData("PLY", true)]
    [InlineData("3ds", false)]
    [InlineData("blend", false)]
    [InlineData("png", false)]
    public void Viewable_3d_formats(string extension, bool viewable) =>
        Assert.Equal(viewable, ModelFormats.IsViewable(extension));
}
