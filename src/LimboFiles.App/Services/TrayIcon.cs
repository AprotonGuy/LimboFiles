using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace LimboFiles.App.Services;

/// <summary>Notification-area icon: open LIMBOFILES, open the quick menu, or exit.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _image;

    public TrayIcon(Action open, Action quickMenu, Action exit)
    {
        _image = CreateIcon();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open LIMBOFILES", null, (_, _) => open());
        menu.Items.Add("Quick menu", null, (_, _) => quickMenu());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit LIMBOFILES", null, (_, _) => exit());
        _icon = new Forms.NotifyIcon
        {
            Icon = _image,
            Text = "LIMBOFILES — temporary file vault",
            ContextMenuStrip = menu,
            Visible = false,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) open();
        };
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    public void ShowTip(string title, string text) => _icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.Info);

    /// <summary>A small "L" in the brand colours (Mint on Dark Plum), drawn at runtime.</summary>
    private static Drawing.Icon CreateIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var background = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x14, 0x08, 0x1A));
            using var border = new Drawing.Pen(Drawing.Color.FromArgb(0x72, 0x9A, 0xA1), 2);
            g.FillEllipse(background, 1, 1, 30, 30);
            g.DrawEllipse(border, 1, 1, 29, 29);
            using var mint = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xCA, 0xEB, 0xE0));
            g.FillRectangle(mint, 11, 8, 4, 16);
            g.FillRectangle(mint, 11, 20, 11, 4);
        }
        var handle = bitmap.GetHicon();
        return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}

/// <summary>"Start LIMBOFILES when Windows starts" — a per-user Run entry, only written when the user switches it on.</summary>
public static class StartWithWindows
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LIMBOFILES";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string value && value.Contains(Environment.ProcessPath ?? "LIMBOFILES.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --tray");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
