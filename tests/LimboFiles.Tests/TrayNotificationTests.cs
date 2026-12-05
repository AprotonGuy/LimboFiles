using System.Reflection;
using Forms = System.Windows.Forms;

namespace LimboFiles.Tests;

/// <summary>
/// v0.3.3: tray notifications show the LIMBOFILES logo. WinForms can't set a notification picture, so TrayIcon reads
/// NotifyIcon's private window and id. If a .NET update renames them this test fails (the app then falls back to a
/// plain notification without a picture, it never crashes).
/// </summary>
public class TrayNotificationTests
{
    [Fact]
    public void NotifyIcon_still_has_the_window_and_id_the_logo_notification_needs()
    {
        using var icon = new Forms.NotifyIcon();
        var fields = typeof(Forms.NotifyIcon).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);

        var window = fields.Select(f => f.GetValue(icon)).OfType<Forms.NativeWindow>().FirstOrDefault();
        Assert.NotNull(window); // its handle only exists once the icon is visible in the tray (not done in tests)

        var id = fields.FirstOrDefault(f => f.Name is "_id" or "id" && (f.FieldType == typeof(int) || f.FieldType == typeof(uint)));
        Assert.NotNull(id);
        Assert.True(Convert.ToUInt32(id.GetValue(icon)) > 0);
    }

    [Fact]
    public void Stale_notification_header_png_is_redrawn_as_the_logo_once()
    {
        // v0.3.6: Windows caches the notification-header picture as a PNG in %TEMP% and never refreshes it.
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack; // registers pack:// outside a running app
        var dir = Path.Combine(Path.GetTempPath(), "limbo-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "header.png");
            using (var old = new System.Drawing.Bitmap(38, 38))
            {
                using (var g = System.Drawing.Graphics.FromImage(old)) g.Clear(System.Drawing.Color.Red);
                old.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }

            Assert.True(LimboFiles.App.Services.TrayIcon.RedrawLogoPng(file));
            Assert.False(LimboFiles.App.Services.TrayIcon.RedrawLogoPng(file)); // already the logo: no rewrite

            using var redrawn = new System.Drawing.Bitmap(file);
            Assert.Equal(38, redrawn.Width);
            Assert.Equal(38, redrawn.Height);
            Assert.NotEqual(System.Drawing.Color.Red.ToArgb(), redrawn.GetPixel(19, 19).ToArgb());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Notification_data_has_the_size_Windows_expects()
    {
        // NOTIFYICONDATAW (Vista+) is 976 bytes on 64-bit Windows.
        Assert.Equal(976, System.Runtime.InteropServices.Marshal.SizeOf<LimboFiles.App.Services.NativeTray.NotifyIconData>());
    }
}
