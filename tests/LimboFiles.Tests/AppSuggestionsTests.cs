using System.Diagnostics;
using System.Runtime.ExceptionServices;
using LimboFiles.App.Services;

namespace LimboFiles.Tests;

/// <summary>"Suggested for .ext" and the Blender import hand-off.</summary>
public class AppSuggestionsTests
{
    [Fact]
    public void Blender_gets_the_import_script_only_for_formats_it_imports()
    {
        const string blender = @"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe";
        Assert.True(BlenderImport.Applies(blender, @"C:\x\Ship.FBX"));
        Assert.True(BlenderImport.Applies(blender, @"C:\x\tree.glb"));
        Assert.False(BlenderImport.Applies(blender, @"C:\x\scene.blend"));          // .blend opens normally
        Assert.False(BlenderImport.Applies(@"C:\Apps\Photoshop.exe", @"C:\x\Ship.fbx"));

        var args = BlenderImport.Arguments(@"C:\x\my ship (2).fbx");
        Assert.Equal("--python-expr", args[0]);
        Assert.Equal("--", args[2]);
        Assert.Equal(@"C:\x\my ship (2).fbx", args[3]);                          // the path is an argument, never part of the script
        Assert.DoesNotContain("my ship", args[1]);
    }

    [Fact]
    public void Suggestions_are_windows_recommended_apps_not_the_generic_list()
    {
        RunSta(() =>
        {
            var all = AppAssociations.ForExtension("txt");
            var suggested = AppSuggestions.Compute("txt");
            Assert.All(suggested, s => Assert.Contains(all, a => (a.IsDefault || a.IsRecommended) && a.ExePath == s.ExePath));
            Assert.Equal(suggested.Count, suggested.Select(s => s.ExePath.ToLowerInvariant()).Distinct().Count());
            Assert.True(suggested.Count <= 8);
        });
    }

    [Fact]
    public void Blender_is_suggested_first_for_3d_files_when_installed()
    {
        RunSta(() =>
        {
            if (BlenderImport.FindNewest() is not { } blender) return; // no Blender on this PC: nothing to suggest
            var fbx = AppSuggestions.Compute("fbx");
            Assert.Equal(blender.ExePath, fbx[0].ExePath);
            Assert.Contains("imports", fbx[0].Reason);
        });
    }

    /// <summary>Runs the exact script LIMBOFILES sends, in Blender without a window (-b). Skipped when Blender isn't installed.</summary>
    [Fact]
    public void Embedded_import_script_really_imports_in_the_newest_blender()
    {
        var blender = default(InstalledApp);
        RunSta(() => blender = BlenderImport.FindNewest());
        if (blender is null) return;

        var dir = Path.Combine(Path.GetTempPath(), "LimboFilesTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var obj = Path.Combine(dir, "tri angle.obj");
        File.WriteAllText(obj, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        try
        {
            var info = new ProcessStartInfo(blender.ExePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            info.ArgumentList.Add("-b");
            info.ArgumentList.Add("--factory-startup");
            foreach (var a in BlenderImport.Arguments(obj)) info.ArgumentList.Add(a);
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(120_000), "Blender didn't finish in time");
            Assert.Contains("LIMBOFILES imported .obj objects: 1", output.Result + errors.Result);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
