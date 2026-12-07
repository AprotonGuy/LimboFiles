using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Models3D;
using LimboFiles.Core.Vault;

namespace LimboFiles.App.Services;

/// <summary>
/// One 3D file that may get a tile picture: a stored model (key = item id) or a model inside a zip/folder
/// (key = item id + hash). The functions give its file on disk, its bytes, or a source for the 3D viewer.
/// </summary>
public sealed record ModelThumbnailRequest(
    string Key,
    string Name,
    string Extension,
    long SizeBytes,
    Func<IModelFileSource> CreateSource,
    Func<string?> FilePath,
    Func<byte[]?> ReadBytes);

/// <summary>
/// Tile pictures of 3D files. In order of preference:
/// 1. a view the user picked in the 3D viewer ("Use this view as thumbnail") — Thumbnails\Views\{key}.png;
/// 2. a picture Blender made of a .blend file — Thumbnails\Views\{key}.blender.png;
/// 3. the preview Blender saved inside the .blend, or LIMBOFILES' own 3D render — Thumbnails\Models\{key}.png (cache).
/// Pictures are stored as transparent PNGs and laid onto the tile colour when shown, so they survive theme changes.
/// When a .blend has no real preview (none, or only a screenshot of the Blender window), Blender can render one in
/// the background: invisibly, one file at a time, at low priority, never saving or changing the .blend.
/// </summary>
public sealed class ModelThumbnails(VaultPaths paths, ILimboLog log, Func<bool> blenderAllowed, string webViewDataFolder)
{
    public const int PictureWidth = 480;
    public const int PictureHeight = 360;

    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> _inFlight = new();
    private readonly ConcurrentDictionary<string, byte> _blenderQueued = new();
    private readonly SemaphoreSlim _blendGate = new(2, 2);
    private readonly SemaphoreSlim _blenderGate = new(1, 1);
    private ModelThumbnailRenderer? _renderer;

    /// <summary>
    /// Raise when the automatic pictures should be made again (viewer lighting or formats changed). Only the cache
    /// in Thumbnails\Models is cleared; views the user picked and Blender renders (Thumbnails\Views) are kept.
    /// 2 = v0.3.7 lighting (colours no longer washed out), lamps in model files ignored, DAE and PLY added.
    /// </summary>
    public const int RenderVersion = 2;

    private readonly bool _cacheChecked = ClearOutdatedCache(paths, log);

    private static bool ClearOutdatedCache(VaultPaths paths, ILimboLog log)
    {
        try
        {
            var directory = paths.ModelThumbsDir;
            if (!Directory.Exists(directory)) return true;
            var marker = Path.Combine(directory, "render-version.txt");
            if (File.Exists(marker) && File.ReadAllText(marker).Trim() == RenderVersion.ToString()) return true;
            var removed = 0;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(file, marker, StringComparison.OrdinalIgnoreCase)) continue;
                SafeDelete.DeleteFile(file, directory);
                removed++;
            }
            File.WriteAllText(marker, RenderVersion.ToString());
            if (removed > 0) log.Info($"3D tile pictures will be made again with the new look ({removed} cached files removed).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnsafePathException)
        {
            log.Warn($"Could not refresh the 3D picture cache: {ex.Message}");
        }
        return true;
    }

    /// <summary>A picture changed (user view, Blender preview…): tiles showing <c>key</c> should reload it.</summary>
    public event Action<string>? Changed;

    /// <summary>Keys Blender is working on right now (the details panel shows "Blender is making a preview…").</summary>
    public bool IsMaking(string key) => _blenderQueued.ContainsKey(key);

    public static bool IsCandidate(string extension, long sizeBytes) => ModelThumbnailPolicy.IsCandidate(extension, sizeBytes);

    public bool HasView(string key) => File.Exists(paths.ThumbViewFile(key));

    /// <summary>Where the tile picture comes from, for the details panel; null when there is none yet.</summary>
    public string? Describe(string key, string extension)
    {
        try
        {
            if (File.Exists(paths.ThumbViewFile(key))) return "Your view (3D viewer)";
            if (File.Exists(paths.ThumbViewFile(key, madeByBlender: true))) return "Made with Blender";
            if (File.Exists(paths.ModelThumbFile(key)))
                return ModelThumbnailPolicy.IsBlend(extension) ? "Saved in the file by Blender" : "Made automatically";
        }
        catch (UnsafePathException)
        {
        }
        return null;
    }

    /// <summary>True for a .blend whose tile has no proper picture yet (none, a window screenshot, or an old viewport shot).</summary>
    public bool NeedsBlenderPreview(string key, string extension)
    {
        if (!ModelThumbnailPolicy.IsBlend(extension)) return false;
        try
        {
            if (File.Exists(paths.ThumbViewFile(key)) || File.Exists(paths.ThumbViewFile(key, madeByBlender: true))) return false;
            var saved = paths.ModelThumbFile(key);
            return !File.Exists(saved) || File.Exists(NotProperMarker(key));
        }
        catch (UnsafePathException)
        {
            return false;
        }
    }

    public Task<BitmapSource?> GetAsync(ModelThumbnailRequest request) =>
        _inFlight.GetOrAdd(request.Key, key => LoadOrCreateAsync(request).ContinueWith(t =>
        {
            _inFlight.TryRemove(request.Key, out _);
            return t.IsCompletedSuccessfully ? t.Result : null;
        }, TaskScheduler.Default));

    private async Task<BitmapSource?> LoadOrCreateAsync(ModelThumbnailRequest request)
    {
        if (!VaultPaths.IsValidThumbKey(request.Key) || !IsCandidate(request.Extension, request.SizeBytes)) return null;
        var isBlend = ModelThumbnailPolicy.IsBlend(request.Extension);

        var existing = await Task.Run(() => LoadStored(request.Key));
        if (existing is not null)
        {
            if (isBlend && NeedsBlenderPreview(request.Key, request.Extension)) _ = QueueBlender(request, automatic: true);
            return existing;
        }
        if (File.Exists(FailedMarker(request.Key)))
        {
            if (isBlend) _ = QueueBlender(request, automatic: true);
            return null;
        }

        byte[]? png;
        if (isBlend)
        {
            await _blendGate.WaitAsync();
            try
            {
                png = await Task.Run(() => ReadBlendPreview(request));
            }
            finally
            {
                _blendGate.Release();
            }
        }
        else
        {
            png = await RenderAsync(request);
        }

        if (png is null)
        {
            TryWrite(FailedMarker(request.Key), []);
            if (isBlend) _ = QueueBlender(request, automatic: true);
            return null;
        }
        TryWrite(paths.ModelThumbFile(request.Key), png);
        if (isBlend && NeedsBlenderPreview(request.Key, request.Extension)) _ = QueueBlender(request, automatic: true);
        return await Task.Run(() => LoadStored(request.Key));
    }

    /// <summary>The best stored picture, laid onto the tile colour; null when there is none.</summary>
    private BitmapSource? LoadStored(string key)
    {
        foreach (var file in new[] { paths.ThumbViewFile(key), paths.ThumbViewFile(key, madeByBlender: true), paths.ModelThumbFile(key) })
        {
            if (!File.Exists(file)) continue;
            var image = ImageService.Load(file, ThumbnailCache.ThumbnailSide);
            if (image is not null) return ImageService.Flatten(image, ThumbnailCache.TileBackground);
        }
        return null;
    }

    private byte[]? ReadBlendPreview(ModelThumbnailRequest request)
    {
        try
        {
            var path = request.FilePath();
            var preview = path is not null ? BlendPreview.Read(path) : request.ReadBytes() is { } bytes ? BlendPreview.Read(bytes) : null;
            if (preview is null) return null;
            if (!preview.IsProperPreview) TryWrite(NotProperMarker(request.Key), []); // shown until Blender made a better one
            return EncodePng(preview);
        }
        catch (Exception ex)
        {
            log.Warn($"Could not read the preview inside '{request.Name}': {ex.Message}");
            return null;
        }
    }

    private async Task<byte[]?> RenderAsync(ModelThumbnailRequest request)
    {
        if (Application.Current?.Dispatcher is not { } dispatcher) return null;
        try
        {
            var source = await Task.Run(request.CreateSource);
            return await dispatcher.InvokeAsync(() =>
            {
                _renderer ??= new ModelThumbnailRenderer(webViewDataFolder, log);
                return _renderer.RenderAsync(source, request.Extension);
            }).Task.Unwrap();
        }
        catch (Exception ex)
        {
            log.Warn($"Could not make a 3D thumbnail of '{request.Name}': {ex.Message}");
            return null;
        }
    }

    // ===================== Views chosen in the 3D viewer =====================

    public void SaveView(string key, byte[] png)
    {
        if (!VaultPaths.IsValidThumbKey(key)) return;
        if (TryWrite(paths.ThumbViewFile(key), png)) Changed?.Invoke(key);
    }

    public void ResetView(string key)
    {
        if (!VaultPaths.IsValidThumbKey(key)) return;
        try
        {
            SafeDelete.DeleteFile(paths.ThumbViewFile(key), paths.ThumbViewsDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Could not remove the chosen thumbnail {key}: {ex.Message}");
        }
        Changed?.Invoke(key);
    }

    // ===================== Blender =====================

    /// <summary>"Make preview": Blender renders the .blend in the background, also when it failed before.</summary>
    public Task<bool> MakeBlenderPreviewAsync(ModelThumbnailRequest request)
    {
        TryDelete(BlenderFailedMarker(request.Key));
        return QueueBlender(request, automatic: false);
    }

    private Task<bool> QueueBlender(ModelThumbnailRequest request, bool automatic)
    {
        if (!VaultPaths.IsValidThumbKey(request.Key)) return Task.FromResult(false);
        if (automatic && (!blenderAllowed() || File.Exists(BlenderFailedMarker(request.Key)))) return Task.FromResult(false);
        if (!_blenderQueued.TryAdd(request.Key, 0)) return Task.FromResult(false);
        Changed?.Invoke(request.Key); // details panel: "Blender is making a preview…"
        return Task.Run(async () =>
        {
            await _blenderGate.WaitAsync();
            try
            {
                var png = await RunBlenderAsync(request);
                if (png is null)
                {
                    TryWrite(BlenderFailedMarker(request.Key), []);
                    return false;
                }
                TryWrite(paths.ThumbViewFile(request.Key, madeByBlender: true), png);
                return true;
            }
            finally
            {
                _blenderGate.Release();
                _blenderQueued.TryRemove(request.Key, out _);
                Changed?.Invoke(request.Key);
            }
        });
    }

    private async Task<byte[]?> RunBlenderAsync(ModelThumbnailRequest request)
    {
        if (BlenderImport.FindNewest() is not { } blender)
        {
            log.Info($"No Blender found to make a preview of '{request.Name}'.");
            return null;
        }

        var work = Path.Combine(paths.StagingDir, "blendpreview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var blend = request.FilePath();
            if (blend is null)
            {
                // Inside an archive: a temporary copy in LIMBOFILES' own Staging folder (removed afterwards).
                if (request.ReadBytes() is not { } bytes) return null;
                blend = Path.Combine(work, "model.blend");
                await File.WriteAllBytesAsync(blend, bytes);
            }
            var output = Path.Combine(work, "preview.png");
            var script = Path.Combine(work, "preview.py");
            await File.WriteAllTextAsync(script, BlenderPreviewScript);

            var start = new ProcessStartInfo(blender.ExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = work,
            };
            // Background mode, no user preferences or add-ons; the file is opened, never saved.
            foreach (var argument in new[] { "-b", "--factory-startup", "--disable-autoexec", blend, "--python", script, "--", output })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            if (process is null) return null;
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch
            {
                // not important
            }
            _ = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                log.Warn($"Blender took too long to make a preview of '{request.Name}'.");
                return null;
            }
            if (!File.Exists(output))
            {
                var detail = (await errors).Trim();
                log.Warn($"Blender made no preview of '{request.Name}' (exit {process.ExitCode}){(detail.Length > 0 ? ": " + detail[..Math.Min(300, detail.Length)] : "")}");
                return null;
            }
            var png = await File.ReadAllBytesAsync(output);
            log.Info($"Blender made a preview of '{request.Name}'.");
            return png;
        }
        catch (Exception ex)
        {
            log.Warn($"Blender could not make a preview of '{request.Name}': {ex.Message}");
            return null;
        }
        finally
        {
            try
            {
                SafeDelete.DeleteDirectoryTree(work, paths.StagingDir);
            }
            catch
            {
                // Staging is emptied at the next start
            }
        }
    }

    /// <summary>
    /// Runs inside Blender. Frames every visible object with a new camera (front, three-quarter view, like the
    /// 3D viewer), renders with the fast Workbench engine on a transparent background and writes a PNG.
    /// The .blend itself is never saved. The output path comes after "--" (an argument, not part of the script).
    /// </summary>
    private const string BlenderPreviewScript = """
import bpy, sys, math
from mathutils import Vector

out = sys.argv[sys.argv.index('--') + 1]
scene = bpy.context.scene
layer = bpy.context.view_layer
kinds = {'MESH', 'CURVE', 'SURFACE', 'META', 'FONT', 'CURVES', 'POINTCLOUD', 'VOLUME', 'GPENCIL', 'GREASEPENCIL'}
objects = [o for o in scene.objects if o.type in kinds and not o.hide_render and o.visible_get(view_layer=layer)]
if not objects:
    objects = [o for o in scene.objects if o.type in kinds]
if not objects:
    sys.exit(3)

def box(objs):
    pts = [o.matrix_world @ Vector(c) for o in objs for c in o.bound_box]
    low = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    high = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return low, high, pts

# Leave out flat "ground planes" that dwarf the model on them, so the model itself fills the picture.
if len(objects) > 1:
    def is_ground(o):
        low, high, _ = box([o])
        size = sorted(high - low)
        if size[2] <= 0 or size[0] > size[2] * 0.02:
            return False
        rest = [x for x in objects if x is not o]
        r_low, r_high, _ = box(rest)
        return size[2] > max(r_high - r_low) * 4
    kept = [o for o in objects if not is_ground(o)]
    if kept:
        for o in objects:
            if o not in kept:
                o.hide_render = True
        objects = kept

scene.render.resolution_x = 480
scene.render.resolution_y = 360
scene.render.resolution_percentage = 100

low, high, points = box(objects)
center = (low + high) / 2
radius = max((p - center).length for p in points) or 1.0

camera_data = bpy.data.cameras.new('LIMBOFILES preview')
camera_data.sensor_fit = 'VERTICAL'
camera_data.angle = math.radians(40)
camera = bpy.data.objects.new('LIMBOFILES preview', camera_data)
scene.collection.objects.link(camera)
scene.camera = camera
direction = Vector((1.0, -1.0, 0.65)).normalized()
camera.location = center + direction * radius * 3
camera.rotation_euler = (center - camera.location).to_track_quat('-Z', 'Y').to_euler()
bpy.context.view_layer.update()
try:
    # Tight fit on the model's corners, then a slightly wider lens for a margin around it.
    flat = [value for p in points for value in p]
    location, _ = camera.camera_fit_coords(bpy.context.evaluated_depsgraph_get(), flat)
    camera.location = location
    camera_data.angle = math.radians(46)
except Exception:
    camera.location = center + direction * (radius / math.sin(math.radians(20)) * 1.05)
distance = (camera.location - center).length + radius
camera_data.clip_start = max(distance / 10000, 0.0001)
camera_data.clip_end = distance * 4
# Workbench = Blender's fast viewport look (its engine list only shows the current engine, so just try it).
try:
    scene.render.engine = 'BLENDER_WORKBENCH'
except Exception:
    pass
shading = scene.display.shading
shading.light = 'STUDIO'
shading.color_type = 'TEXTURE'  # image textures where the material has one, otherwise its colour
shading.show_shadows = False
shading.show_cavity = True
# Plain colours: the file's own colour management (Filmic, AgX, exposure) can make the picture very dark.
scene.view_settings.view_transform = 'Standard'
scene.view_settings.look = 'None'
scene.view_settings.exposure = 0
scene.view_settings.gamma = 1
scene.render.film_transparent = True
scene.render.image_settings.file_format = 'PNG'
scene.render.image_settings.color_mode = 'RGBA'
scene.render.use_compositing = False
scene.render.use_sequencer = False
scene.render.filepath = out
bpy.ops.render.render(write_still=True)
""";

    // ===================== Helpers =====================

    private string FailedMarker(string key) => Path.ChangeExtension(paths.ModelThumbFile(key), ".none");

    private string BlenderFailedMarker(string key) => Path.ChangeExtension(paths.ModelThumbFile(key), ".noblender");

    /// <summary>The picture saved in the .blend is a window screenshot or an old viewport shot (see BlendThumbnail.IsProperPreview).</summary>
    private string NotProperMarker(string key) => Path.ChangeExtension(paths.ModelThumbFile(key), ".screenshot");

    private static byte[] EncodePng(BlendThumbnail preview)
    {
        var bgra = (byte[])preview.Rgba.Clone();
        for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        var bitmap = BitmapSource.Create(preview.Width, preview.Height, 96, 96, PixelFormats.Bgra32, null, bgra, preview.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        return memory.ToArray();
    }

    private bool TryWrite(string path, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            log.Warn($"Could not save a 3D thumbnail: {ex.Message}");
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignored
        }
    }
}
