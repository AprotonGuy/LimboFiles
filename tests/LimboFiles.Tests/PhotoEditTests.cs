using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.App.Services;
using LimboFiles.Core.Images;
using LimboFiles.Core.Model;

namespace LimboFiles.Tests;

public class PhotoEditTests
{
    private static void Near(NormRect expected, NormRect actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
        Assert.Equal(expected.Width, actual.Width, 6);
        Assert.Equal(expected.Height, actual.Height, 6);
    }

    [Fact]
    public void Turning_four_times_or_flipping_twice_gives_the_original_back_and_the_crop_follows()
    {
        var crop = new NormRect(0.1, 0.2, 0.3, 0.4);
        var edit = PhotoEdit.None with { Crop = crop };

        var right = edit.RotateRight();
        Assert.Equal(90, right.Rotation);
        Near(new NormRect(0.4, 0.1, 0.4, 0.3), right.Crop); // the top-left part of the photo is now at the top right
        Assert.Equal(edit, right.RotateRight().RotateRight().RotateRight() with { Crop = edit.Crop });
        Near(crop, right.RotateRight().RotateRight().RotateRight().Crop);
        Near(crop, right.RotateLeft().Crop);

        Near(new NormRect(0.6, 0.2, 0.3, 0.4), edit.FlipHorizontal().Crop);
        Near(new NormRect(0.1, 0.4, 0.3, 0.4), edit.FlipVertical().Crop);
        Assert.True(PhotoEdit.None.FlipHorizontal().FlipHorizontal().IsEmpty);
        Assert.True(PhotoEdit.None.FlipVertical().FlipVertical().IsEmpty);
        Assert.True(PhotoEdit.None.RotateLeft().RotateRight().IsEmpty);
    }

    [Fact]
    public void Flips_act_on_the_picture_as_shown_even_after_turning()
    {
        // Pixel colours in a 2x1 picture: left red, right blue. Turned right → red on top. Flip vertical (as shown) → blue on top.
        var source = TwoPixels(Colors.Red, Colors.Blue);
        var edited = PhotoEditor.Render(source, PhotoEdit.None.RotateRight().FlipVertical());
        Assert.Equal((1, 2), (edited.PixelWidth, edited.PixelHeight));
        Assert.Equal(Colors.Blue, PixelAt(edited, 0, 0));
        Assert.Equal(Colors.Red, PixelAt(edited, 0, 1));

        var mirrored = PhotoEditor.Render(source, PhotoEdit.None.FlipHorizontal());
        Assert.Equal(Colors.Blue, PixelAt(mirrored, 0, 0));
    }

    [Fact]
    public void Cropping_cuts_the_right_part_at_full_size()
    {
        var source = Gradient(200, 100);
        var edit = PhotoEdit.None with { Crop = new NormRect(0.5, 0, 0.5, 0.5) };
        var cropped = PhotoEditor.Render(source, edit);
        Assert.Equal((100, 50), (cropped.PixelWidth, cropped.PixelHeight));
        Assert.Equal((100, 50), edit.OutputSize(200, 100));
        Assert.Equal(PixelAt(source, 100, 0), PixelAt(cropped, 0, 0));
        Assert.Equal((50, 100), edit.RotateRight().OutputSize(200, 100));
    }

    [Fact]
    public void Ratios_follow_the_photo_and_stay_inside_it()
    {
        Assert.Equal(16.0 / 9, CropMath.PixelAspect(CropRatio.SixteenNine, 4000, 3000)!.Value, 6);
        Assert.Equal(9.0 / 16, CropMath.PixelAspect(CropRatio.SixteenNine, 3000, 4000)!.Value, 6); // upright photo
        Assert.Null(CropMath.PixelAspect(CropRatio.Free, 10, 10));

        var square = CropMath.NormAspect(1, 4000, 2000); // a square in a 2:1 photo is half as wide as tall in 0…1 units
        Assert.Equal(0.5, square, 6);
        var fitted = CropMath.FitRatio(NormRect.Full, square);
        Near(new NormRect(0.25, 0, 0.5, 1), fitted);

        // Dragging the bottom-right corner keeps the square and never leaves the picture.
        var dragged = CropMath.Drag(fitted, CropHandle.Right | CropHandle.Bottom, 0.5, 0.5, square);
        Assert.True(dragged.Right <= 1 + 1e-9 && dragged.Bottom <= 1 + 1e-9);
        Assert.Equal(square, dragged.Width / dragged.Height, 6);
        Assert.Equal(0.25, dragged.X, 6); // the opposite corner stays put
    }

    [Fact]
    public void Free_dragging_moves_edges_and_keeps_a_minimum_size()
    {
        var shrunk = CropMath.Drag(NormRect.Full, CropHandle.Left, 0.3, 0, null);
        Near(new NormRect(0.3, 0, 0.7, 1), shrunk);
        var tiny = CropMath.Drag(shrunk, CropHandle.Right, -5, 0, null);
        Assert.Equal(CropMath.MinSize, tiny.Width, 6);
        var moved = CropMath.Drag(new NormRect(0.2, 0.2, 0.5, 0.5), CropHandle.Move, 0.9, -0.9, null);
        Near(new NormRect(0.5, 0, 0.5, 0.5), moved);
    }

    [Fact]
    public void Copy_names_count_up_and_formats_fall_back_to_png()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "photo (edited).jpg" };
        Assert.Equal("photo (edited 2).jpg", PhotoSaveRules.CopyName("photo.jpg", "jpg", taken.Contains));
        Assert.Equal("photo (edited).jpg", PhotoSaveRules.CopyName("photo (edited 2).jpg", "jpg", _ => false));
        Assert.Equal("scan (edited).png", PhotoSaveRules.CopyName("scan.webp", "png", _ => false));
        Assert.Equal("png", PhotoSaveRules.SaveExtension("webp"));
        Assert.Equal("jpeg", PhotoSaveRules.SaveExtension("JPEG"));
        Assert.False(PhotoSaveRules.CanReplace("heic"));
        Assert.True(PhotoSaveRules.CanReplace("tif"));
    }

    [Fact]
    public async Task Replacing_a_stored_photo_swaps_its_copy_and_updates_size_and_picture()
    {
        using var env = new TestEnv();
        var source = Path.Combine(env.SourceDir, "holiday.png");
        Save(Gradient(64, 32), source, "png");
        var item = (await env.Vault.Import.ImportAsync([source], ImportMode.Copy))[0].Item!;
        File.WriteAllText(env.Paths.ThumbFile(item.Id), "old thumbnail");

        var edited = Path.Combine(env.OutsideDir, "edited.png");
        Save(PhotoEditor.Render(Gradient(64, 32), PhotoEdit.None.RotateRight()), edited, "png");
        var outcome = await env.Vault.Replace.ReplaceStoredFileAsync(item.Id, edited);

        Assert.True(outcome.Replaced, outcome.Message);
        var stored = env.Paths.OriginalFile(item.Id, "holiday.png");
        Assert.Equal(File.ReadAllBytes(edited), File.ReadAllBytes(stored));
        Assert.True(File.GetAttributes(stored).HasFlag(FileAttributes.ReadOnly)); // still protected
        Assert.Equal(new FileInfo(edited).Length, outcome.Item!.SizeBytes);
        Assert.NotEqual(item.Sha256, outcome.Item.Sha256);
        Assert.Equal("holiday.png", outcome.Item.OriginalName);
        Assert.False(File.Exists(env.Paths.ThumbFile(item.Id)));
        Assert.True(File.Exists(source)); // the user's own file is never touched
        Assert.Empty(Directory.GetFiles(env.Paths.StagingDir));

        Assert.False((await env.Vault.Replace.ReplaceStoredFileAsync(item.Id, Path.Combine(env.OutsideDir, "missing.png"))).Replaced);
    }

    private static BitmapSource TwoPixels(Color left, Color right)
    {
        byte[] pixels = [left.B, left.G, left.R, 255, right.B, right.G, right.R, 255];
        return BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
    }

    private static BitmapSource Gradient(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            pixels[i] = (byte)(x * 255 / width);
            pixels[i + 1] = (byte)(y * 255 / height);
            pixels[i + 2] = 128;
            pixels[i + 3] = 255;
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static Color PixelAt(BitmapSource image, int x, int y)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        converted.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    private static void Save(BitmapSource image, string path, string extension) => PhotoEditor.Save(image, extension, path);
}
