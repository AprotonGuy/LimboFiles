using System.IO;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace LimboFiles.App.Services;

/// <summary>What the tray icon and its right-click menu can do.</summary>
public sealed record TrayActions(
    Action Open,
    Action QuickMenu,
    Action Exit,
    Func<string?> QuickMenuShortcut,
    Func<bool> IsStartWithWindows,
    Action<bool> SetStartWithWindows);

/// <summary>
/// Notification-area icon. Left-click opens the floating quick menu, double-click the main window; right-click shows
/// Quick menu · Open LIMBOFILES · Start with Windows · Exit.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _image;
    private readonly Drawing.Icon _largeImage;

    public TrayIcon(TrayActions actions)
    {
        _image = CreateIcon(Forms.SystemInformation.SmallIconSize);
        _largeImage = CreateIcon(Forms.SystemInformation.IconSize);
        var menu = new Forms.ContextMenuStrip();
        var quick = new Forms.ToolStripMenuItem("Quick menu", null, (_, _) => actions.QuickMenu());
        quick.Font = new Drawing.Font(quick.Font, Drawing.FontStyle.Bold); // what a left-click does
        menu.Items.Add(quick);
        menu.Items.Add("Open LIMBOFILES", null, (_, _) => actions.Open());
        menu.Items.Add(new Forms.ToolStripSeparator());
        var startWithWindows = new Forms.ToolStripMenuItem("Start with Windows") { CheckOnClick = false };
        startWithWindows.Click += (_, _) => actions.SetStartWithWindows(!startWithWindows.Checked);
        menu.Items.Add(startWithWindows);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit LIMBOFILES", null, (_, _) => actions.Exit());
        // Read the current state each time the menu opens (Settings or the uninstaller may have changed it).
        menu.Opening += (_, _) =>
        {
            startWithWindows.Checked = actions.IsStartWithWindows();
            quick.ShortcutKeyDisplayString = actions.QuickMenuShortcut() ?? "";
        };
        _icon = new Forms.NotifyIcon
        {
            Icon = _image,
            Text = "LIMBOFILES — temporary file vault",
            ContextMenuStrip = menu,
            Visible = false,
        };
        // One click: the quick menu — but only after the double-click time has passed without a second click.
        // Double-click: the main window (your request, v0.3.9).
        _clickTimer = new Forms.Timer { Interval = Math.Max(150, Forms.SystemInformation.DoubleClickTime) };
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            actions.QuickMenu();
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            if (Environment.TickCount64 - _lastDoubleClick < _clickTimer.Interval) return; // the second half of a double-click
            _clickTimer.Stop();
            _clickTimer.Start();
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Left) return;
            _clickTimer.Stop();
            _lastDoubleClick = Environment.TickCount64;
            actions.Open();
        };
    }

    private readonly Forms.Timer _clickTimer;
    private long _lastDoubleClick = long.MinValue / 2;

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    /// <summary>
    /// A Windows notification with the LIMBOFILES logo as its picture (instead of Windows' blue "i").
    /// WinForms can't pass a custom picture, so this talks to the tray directly; if that ever fails the plain tip is shown.
    /// </summary>
    public void ShowTip(string title, string text)
    {
        RefreshNotificationHeaderLogo();
        if (!TryShowLogoTip(title, text))
            _icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.None);
    }

    /// <summary>
    /// The small picture next to "LIMBOFILES" at the top of its notifications. Windows makes it once, the first time a tray
    /// app shows a notification: it registers HKCU\Software\Classes\AppUserModelId\NotifyIconGeneratedAumid_… with
    /// DisplayName "LIMBOFILES" and an IconUri PNG in %TEMP% — and never updates that PNG. After the logo change it still
    /// showed the old "L", so LIMBOFILES redraws those PNGs (only its own, only in %TEMP%) when they differ from the logo.
    /// </summary>
    internal static void RefreshNotificationHeaderLogo()
    {
        try
        {
            using var ids = Registry.CurrentUser.OpenSubKey(@"Software\Classes\AppUserModelId");
            if (ids is null) return;
            var temp = Path.GetFullPath(Path.GetTempPath());
            foreach (var name in ids.GetSubKeyNames())
            {
                if (!name.StartsWith("NotifyIconGeneratedAumid_", StringComparison.Ordinal)) continue;
                using var key = ids.OpenSubKey(name);
                if (key?.GetValue("DisplayName") as string != "LIMBOFILES") continue;
                if (key.GetValue("IconUri") is not string file || string.IsNullOrWhiteSpace(file)) continue;
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith("NotifyIconGeneratedAumid_", StringComparison.Ordinal)
                    || !full.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(full)) continue;
                RedrawLogoPng(full);
            }
        }
        catch (Exception)
        {
            // Cosmetic only — never let it stop a notification.
        }
    }

    /// <summary>Redraws <paramref name="file"/> as the logo at the PNG's current pixel size; writes only when it differs.</summary>
    public static bool RedrawLogoPng(string file)
    {
        var existing = File.ReadAllBytes(file);
        int width, height;
        using (var stream = new MemoryStream(existing))
        using (var old = Drawing.Image.FromStream(stream))
        {
            width = old.Width;
            height = old.Height;
        }
        var fresh = RenderLogoPng(width, height);
        if (fresh is null || existing.AsSpan().SequenceEqual(fresh)) return false;
        File.WriteAllBytes(file, fresh);
        return true;
    }

    public static byte[]? RenderLogoPng(int width, int height)
    {
        var resource = System.Windows.Application.GetResourceStream(
            new Uri($"pack://application:,,,/{typeof(TrayIcon).Assembly.GetName().Name};component/Assets/LIMBOFILES-logo.png"));
        if (resource is null || width <= 0 || height <= 0) return null;
        using var logoStream = resource.Stream;
        using var logo = Drawing.Image.FromStream(logoStream);
        using var bitmap = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.HighQuality;
            g.Clear(Drawing.Color.Transparent);
            g.DrawImage(logo, 0, 0, width, height);
        }
        using var output = new MemoryStream();
        bitmap.Save(output, Drawing.Imaging.ImageFormat.Png);
        return output.ToArray();
    }

    private bool TryShowLogoTip(string title, string text)
    {
        try
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var fields = typeof(Forms.NotifyIcon).GetFields(flags);
            var window = fields.Select(f => f.GetValue(_icon)).OfType<Forms.NativeWindow>().FirstOrDefault();
            var idField = fields.FirstOrDefault(f => f.Name is "_id" or "id" && (f.FieldType == typeof(int) || f.FieldType == typeof(uint)));
            if (window is null || window.Handle == IntPtr.Zero || idField is null) return false;

            var data = new NativeTray.NotifyIconData
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeTray.NotifyIconData>(),
                hWnd = window.Handle,
                uID = Convert.ToUInt32(idField.GetValue(_icon)),
                uFlags = NativeTray.NIF_INFO,
                szInfo = text.Length > 255 ? text[..255] : text,
                szInfoTitle = title.Length > 63 ? title[..63] : title,
                uTimeoutOrVersion = 4000,
                dwInfoFlags = NativeTray.NIIF_USER | NativeTray.NIIF_LARGE_ICON,
                hBalloonIcon = _largeImage.Handle,
            };
            return NativeTray.Shell_NotifyIcon(NativeTray.NIM_MODIFY, ref data);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The app logo (Assets\LIMBOFILES.ico) at the given size (tray: small icon size, notifications: large).</summary>
    private static Drawing.Icon CreateIcon(Drawing.Size size)
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/{typeof(TrayIcon).Assembly.GetName().Name};component/Assets/LIMBOFILES.ico"));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new Drawing.Icon(stream, size);
            }
        }
        catch (Exception)
        {
            // Fall through to the Windows default — a missing tray picture must never stop LIMBOFILES starting.
        }
        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        _clickTimer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
        _largeImage.Dispose();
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

/// <summary>Shell_NotifyIcon, only for a notification picture WinForms can't set (NIIF_USER + large icon).</summary>
public static class NativeTray
{
    public const uint NIM_MODIFY = 0x1;
    public const uint NIF_INFO = 0x10;
    public const uint NIIF_USER = 0x4;
    public const uint NIIF_LARGE_ICON = 0x20;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    public struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
}