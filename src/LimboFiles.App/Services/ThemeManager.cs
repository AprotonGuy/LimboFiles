using System.IO;
using System.Windows;
using System.Windows.Media;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Vault;
using Microsoft.Win32;

namespace LimboFiles.App.Services;

/// <summary>
/// Picks the dark or light colour tokens once, at start-up. Every screen uses StaticResource for speed, so a
/// theme change takes effect after a restart (Settings offers "Restart now").
/// </summary>
public static class ThemeManager
{
    /// <summary>The theme in use this session.</summary>
    public static bool IsLight { get; private set; }

    /// <summary>Background that transparent images are flattened onto for thumbnails (matches Limbo.TileArt).</summary>
    public static Color TileBackground { get; private set; } = Color.FromRgb(0x2C, 0x2C, 0x2F);

    /// <summary>True when Windows is set to light mode for apps (used by "Match Windows").</summary>
    public static bool WindowsUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    public static bool ResolvesToLight(AppTheme theme) =>
        theme == AppTheme.Light || theme == AppTheme.System && WindowsUsesLightTheme();

    /// <summary>Call before the first window is created.</summary>
    public static void Apply(Application app, AppTheme theme)
    {
        IsLight = ResolvesToLight(theme);
        if (!IsLight) return;

        var merged = app.Resources.MergedDictionaries;
        var index = merged.ToList().FindIndex(d => d.Source?.OriginalString.EndsWith("Tokens.Dark.xaml", StringComparison.OrdinalIgnoreCase) == true);
        var light = new ResourceDictionary { Source = new Uri("pack://application:,,,/LIMBOFILES;component/Themes/Tokens.Light.xaml", UriKind.Absolute) };
        if (index >= 0) merged[index] = light;
        else merged.Insert(0, light);

#pragma warning disable WPF0001
        app.ThemeMode = ThemeMode.Light;
#pragma warning restore WPF0001

        // Accent text/fills tuned for light surfaces (the dark values in App.xaml are too pale here).
        SetBrush(app, "AccentFillColorDefaultBrush", "#2F6FDB");
        SetBrush(app, "AccentFillColorSecondaryBrush", "#E62F6FDB");
        SetBrush(app, "AccentFillColorTertiaryBrush", "#CC2F6FDB");
        SetBrush(app, "AccentFillColorDisabledBrush", "#5CB4B4BA");
        SetBrush(app, "AccentTextFillColorPrimaryBrush", "#1F5BBF");
        SetBrush(app, "AccentTextFillColorSecondaryBrush", "#1F5BBF");
        SetBrush(app, "AccentTextFillColorTertiaryBrush", "#2F6FDB");
        SetBrush(app, "TextOnAccentFillColorPrimaryBrush", "#FFFFFF");
        SetBrush(app, "TextOnAccentFillColorSecondaryBrush", "#FFFFFF");
        SetBrush(app, "SystemFillColorAttentionBrush", "#2F6FDB");
        TileBackground = Color.FromRgb(0xE4, 0xE4, 0xE7);
    }

    private static void SetBrush(Application app, string key, string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        app.Resources[key] = brush;
    }

    /// <summary>
    /// Thumbnails are flattened onto the tile colour. When the theme changed since they were made, the cache
    /// (always regenerable from the stored originals) is cleared so tiles don't show dark boxes on a light theme.
    /// </summary>
    public static void PrepareThumbnailCache(VaultPaths paths, ILimboLog log)
    {
        var marker = Path.Combine(paths.ThumbsDir, "theme.txt");
        var wanted = IsLight ? "light-v3" : "dark-v3"; // v3 = grey/blue redesign: tiles changed colour
        try
        {
            var current = File.Exists(marker) ? File.ReadAllText(marker).Trim() : "dark";
            if (current == wanted) return;
            foreach (var file in Directory.EnumerateFiles(paths.ThumbsDir, "*.jpg"))
                SafeDelete.DeleteFile(file, paths.ThumbsDir);
            File.WriteAllText(marker, wanted);
            log.Info($"Theme changed to {wanted}: thumbnail cache cleared (they are recreated when shown).");
        }
        catch (Exception ex)
        {
            log.Warn($"Could not refresh thumbnails for the {wanted} theme: {ex.Message}");
        }
    }
}
