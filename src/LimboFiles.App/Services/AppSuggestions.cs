using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;

namespace LimboFiles.App.Services;

/// <summary>An app LIMBOFILES suggests for a file type, with the reason shown in its tooltip.</summary>
public sealed record SuggestedApp(string Name, string ExePath, ImageSource? Icon, string Reason);

/// <summary>
/// "Suggested for .ext": the apps Windows itself recommends for a file type (the top of Windows' own "Open with"
/// list, without the generic programs Windows offers for every file), plus creative apps LIMBOFILES knows how to
/// hand a file to even though they don't register for it — currently Blender for 3D formats it can import.
/// Results are cached per file type for the session.
/// </summary>
public static class AppSuggestions
{
    private const int MaxSuggestions = 6; // two rows in the details panel; the arrow menu's "Other app…" has the full list
    private static readonly ConcurrentDictionary<string, IReadOnlyList<SuggestedApp>> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Computed on an STA thread (the shell's association objects expect one); icons come back frozen.</summary>
    public static Task<IReadOnlyList<SuggestedApp>> ForExtensionAsync(string extension)
    {
        if (string.IsNullOrEmpty(extension)) return Task.FromResult<IReadOnlyList<SuggestedApp>>([]);
        if (Cache.TryGetValue(extension, out var cached)) return Task.FromResult(cached);
        return StaWorker.Shared.RunAsync(() =>
        {
            var list = Compute(extension);
            Cache[extension] = list;
            return list;
        });
    }

    /// <summary>Uncached lookup; call on an STA thread.</summary>
    public static IReadOnlyList<SuggestedApp> Compute(string extension)
    {
        var list = new List<SuggestedApp>();
        IReadOnlyList<InstalledApp> registered;
        try
        {
            registered = AppAssociations.ForExtension(extension);
        }
        catch
        {
            registered = [];
        }

        var own = Environment.ProcessPath;
        foreach (var app in registered.Where(a => a.IsDefault || a.IsRecommended))
        {
            if (own is not null && string.Equals(app.ExePath, own, StringComparison.OrdinalIgnoreCase)) continue;
            if (list.Any(s => string.Equals(s.ExePath, app.ExePath, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new SuggestedApp(app.Name, app.ExePath, app.Icon,
                app.IsDefault ? $"Windows' default app for .{extension}" : $"Windows recommends it for .{extension}"));
        }

        if (BlenderImport.Extensions.Contains(extension) && BlenderImport.FindNewest() is { } blender
            && !list.Any(s => string.Equals(s.ExePath, blender.ExePath, StringComparison.OrdinalIgnoreCase)))
        {
            list.Insert(0, new SuggestedApp(blender.Name, blender.ExePath, blender.Icon,
                $"Blender imports the .{extension} file into a new, empty scene"));
        }

        return list.Take(MaxSuggestions).ToList();
    }
}

/// <summary>
/// Blender can't open .fbx/.obj/.glb/… as a document — it imports them. When a file of such a type is sent to
/// blender.exe, LIMBOFILES starts Blender with a short import script (the file path is passed as an argument, never
/// pasted into the script). Tested with Blender 3.6, 4.5 and 5.2; 5.x uses its new built-in FBX importer.
/// </summary>
public static class BlenderImport
{
    public static readonly IReadOnlySet<string> Extensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "fbx", "obj", "glb", "gltf", "stl", "ply" };

    /// <summary>Runs inside Blender. Starts from an empty scene, imports, frames the result.</summary>
    internal const string Script = """
        import bpy, sys, os
        p = sys.argv[sys.argv.index('--') + 1]
        ext = os.path.splitext(p)[1].lower()
        bpy.ops.wm.read_homefile(use_empty=True)
        def run(*names):
            for name in names:
                mod, op = name.split('.')
                fn = getattr(getattr(bpy.ops, mod), op)
                try:
                    fn.get_rna_type()
                except Exception:
                    continue
                return fn(filepath=p)
            raise RuntimeError('This Blender version has no importer for ' + ext)
        if ext == '.fbx': run('wm.fbx_import', 'import_scene.fbx')
        elif ext == '.obj': run('wm.obj_import', 'import_scene.obj')
        elif ext in ('.glb', '.gltf'): run('import_scene.gltf')
        elif ext == '.stl': run('wm.stl_import', 'import_mesh.stl')
        elif ext == '.ply': run('wm.ply_import', 'import_mesh.ply')
        try:
            for a in bpy.context.screen.areas:
                if a.type == 'VIEW_3D':
                    with bpy.context.temp_override(area=a, region=[r for r in a.regions if r.type == 'WINDOW'][0]):
                        bpy.ops.view3d.view_all()
        except Exception:
            pass
        print('LIMBOFILES imported', ext, 'objects:', len(bpy.data.objects))
        """;

    public static bool IsBlender(string exePath) =>
        string.Equals(Path.GetFileName(exePath), "blender.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when this app/file pair needs the import script instead of a plain "open this file".</summary>
    public static bool Applies(string exePath, string filePath) =>
        IsBlender(exePath) && Extensions.Contains(Path.GetExtension(filePath).TrimStart('.'));

    /// <summary>Arguments for blender.exe: run the script, then pass the file after "--" (read by the script, not by Blender).</summary>
    public static IReadOnlyList<string> Arguments(string filePath) => ["--python-expr", Script, "--", filePath];

    /// <summary>The newest Blender on this PC: installs registered for .blend, plus the standard Blender Foundation folder.</summary>
    public static InstalledApp? FindNewest()
    {
        var candidates = new List<string>();
        try
        {
            candidates.AddRange(AppAssociations.ForExtension("blend").Select(a => a.ExePath).Where(IsBlender));
        }
        catch
        {
            // the folder scan below still works
        }
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var foundation = Path.Combine(root, "Blender Foundation");
            if (!Directory.Exists(foundation)) continue;
            try
            {
                candidates.AddRange(Directory.EnumerateDirectories(foundation).Select(d => Path.Combine(d, "blender.exe")).Where(File.Exists));
            }
            catch
            {
                // unreadable folder: skip
            }
        }

        var newest = candidates.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (Path: path, Version: VersionOf(path)))
            .OrderByDescending(c => c.Version)
            .FirstOrDefault();
        if (newest.Path is null) return null;
        var app = AppAssociations.FromExe(newest.Path);
        return app with { Name = newest.Version > new Version(0, 0) ? $"Blender {newest.Version.Major}.{newest.Version.Minor}" : "Blender" };
    }

    private static Version VersionOf(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return Version.TryParse(info.ProductVersion?.Split(' ')[0], out var v) ? v : new Version(info.FileMajorPart, info.FileMinorPart);
        }
        catch
        {
            return new Version(0, 0);
        }
    }
}
