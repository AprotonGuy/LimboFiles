using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LimboFiles.App.Services;
using LimboFiles.Core;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Util;

namespace LimboFiles.App.ViewModels;

/// <summary>The Settings page. Every change is saved immediately (no "Apply" button needed).</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly LimboVault _vault;
    private bool _loading = true;

    internal SettingsViewModel(MainViewModel main, LimboVault vault)
    {
        Main = main;
        _vault = vault;
        var s = main.Settings;
        _quickMenuKeyText = s.QuickMenuKey;
        _globalHotkeyEnabled = s.GlobalHotkey is not null;
        _globalHotkeyText = s.GlobalHotkey ?? LimboFiles.Core.Settings.LimboSettings.DefaultGlobalHotkey;
        _autoCleanupEnabled = s.AutoCleanupEnabled;
        _autoCleanupDays = s.AutoCleanupDays;
        _autoCleanupAsk = s.AutoCleanupAsk;
        _dropMoves = s.DefaultDropMode == ImportMode.Move;
        _keepRunningInTray = s.KeepRunningInTray;
        _blendPreviewsWithBlender = s.BlendPreviewsWithBlender;
        try
        {
            _startWithWindows = LimboFiles.App.Services.StartWithWindows.IsEnabled();
        }
        catch
        {
            _startWithWindows = false;
        }
        _theme = s.Theme;
        if (!DayOptions.Contains(_autoCleanupDays)) DayOptions = [.. DayOptions.Append(_autoCleanupDays).Order()];
        _loading = false;
        _ = RefreshStorageAsync();
        RefreshCleanupPreview();
    }

    public MainViewModel Main { get; }

    public string Version => $"LIMBOFILES {typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3)}";

    // ===================== Storage location =====================

    public string StorageRoot => _vault.Paths.Root;

    [ObservableProperty] private IReadOnlyList<InfoRow> _storageRows = [new("Measuring", "…")];

    internal async Task RefreshStorageAsync()
    {
        var report = await Task.Run(() => StorageStats.Measure(_vault.Paths, _vault.Items, _vault.GetFreeSpace()));
        var workspace = await Task.Run(() => _vault.Workspace.WorkspaceBytes());
        var sessions = _vault.Sessions.GetAll().Count;
        StorageRows =
        [
            new("Items", $"{report.ItemCount:N0} stored · {SizeFormatter.Format(report.OriginalBytes)}"),
            new("Extracted", SizeFormatter.Format(report.ExtractedBytes) + " (files unpacked from archives)"),
            new("Thumbnails", SizeFormatter.Format(report.ThumbnailBytes) + " (cache — rebuilt when needed)"),
            new("Working copies", $"{sessions:N0} · {SizeFormatter.Format(workspace)} (see Sessions)"),
            new("Database", SizeFormatter.Format(report.DatabaseBytes)),
            new("Logs", SizeFormatter.Format(report.LogBytes) + " (kept 14 days)"),
            new("Total", SizeFormatter.Format(report.TotalBytes + workspace)),
            new("Free", report.FreeBytes is { } free ? $"{SizeFormatter.Format(free)} on this drive" : "unknown"),
        ];
    }

    [RelayCommand]
    private void ShowInExplorer()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_vault.Paths.Root}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Main.StatusMessage = $"Couldn't open Explorer: {ex.Message}";
        }
    }

    // ===================== Appearance & saving =====================

    private AppTheme _theme;

    public bool ThemeDark { get => _theme == AppTheme.Dark; set { if (value) SetTheme(AppTheme.Dark); } }
    public bool ThemeLight { get => _theme == AppTheme.Light; set { if (value) SetTheme(AppTheme.Light); } }
    public bool ThemeSystem { get => _theme == AppTheme.System; set { if (value) SetTheme(AppTheme.System); } }

    /// <summary>True when the chosen theme differs from the one this session started with.</summary>
    public bool ThemeNeedsRestart => ThemeManager.ResolvesToLight(_theme) != ThemeManager.IsLight;

    private void SetTheme(AppTheme theme)
    {
        if (_theme == theme) return;
        _theme = theme;
        Main.UpdateSettings(s => s with { Theme = theme });
        OnPropertyChanged(nameof(ThemeDark));
        OnPropertyChanged(nameof(ThemeLight));
        OnPropertyChanged(nameof(ThemeSystem));
        OnPropertyChanged(nameof(ThemeNeedsRestart));
    }

    [RelayCommand]
    private void Restart()
    {
        if (Main.IsBusy)
        {
            Main.StatusMessage = "Wait until the current task has finished, then restart.";
            return;
        }
        (System.Windows.Application.Current as App)?.Restart();
    }

    public string SaveFolderText => Main.Settings.LastSaveFolder ?? "Not chosen yet — Windows' default (usually Documents)";

    [RelayCommand]
    private void ChooseSaveFolder()
    {
        if (Main.PickDefaultSaveFolder()) OnPropertyChanged(nameof(SaveFolderText));
    }

    // ===================== Shortcuts =====================

    [ObservableProperty] private string _quickMenuKeyText;
    [ObservableProperty] private string? _quickMenuKeyError;
    [ObservableProperty] private bool _globalHotkeyEnabled;
    [ObservableProperty] private string _globalHotkeyText;
    [ObservableProperty] private string? _globalHotkeyError;

    /// <summary>Called by the key-capture box.</summary>
    internal void SetQuickMenuKey(HotkeySpec spec)
    {
        if (spec.InAppProblem() is { } problem)
        {
            QuickMenuKeyError = problem;
            return;
        }
        QuickMenuKeyError = null;
        QuickMenuKeyText = spec.ToString();
        Main.UpdateSettings(s => s with { QuickMenuKey = spec.ToString() });
    }

    [RelayCommand]
    private void ResetQuickMenuKey() => SetQuickMenuKey(new HotkeySpec(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.Q));

    internal void SetGlobalHotkey(HotkeySpec spec)
    {
        if (spec.GlobalProblem() is { } problem)
        {
            GlobalHotkeyError = problem;
            return;
        }
        GlobalHotkeyError = null;
        GlobalHotkeyText = spec.ToString();
        if (GlobalHotkeyEnabled) Main.UpdateSettings(s => s with { GlobalHotkey = spec.ToString() });
        else GlobalHotkeyEnabled = true;
    }

    partial void OnGlobalHotkeyEnabledChanged(bool value)
    {
        if (_loading) return;
        GlobalHotkeyError = null;
        Main.UpdateSettings(s => s with { GlobalHotkey = value ? GlobalHotkeyText : null });
    }

    // ===================== Automatic cleanup =====================

    public IReadOnlyList<int> DayOptions { get; } = [1, 3, 7, 14, 30, 60, 90, 180, 365];

    [ObservableProperty] private bool _autoCleanupEnabled;
    [ObservableProperty] private int _autoCleanupDays;
    [ObservableProperty] private bool _autoCleanupAsk;
    [ObservableProperty] private string _cleanupPreview = "";

    partial void OnAutoCleanupEnabledChanged(bool value) => SaveCleanup();
    partial void OnAutoCleanupDaysChanged(int value) => SaveCleanup();
    partial void OnAutoCleanupAskChanged(bool value) => SaveCleanup();

    private void SaveCleanup()
    {
        if (_loading) return;
        Main.UpdateSettings(s => s with
        {
            AutoCleanupEnabled = AutoCleanupEnabled,
            AutoCleanupDays = AutoCleanupDays,
            AutoCleanupAsk = AutoCleanupAsk,
        });
        RefreshCleanupPreview();
    }

    internal void RefreshCleanupPreview()
    {
        var expired = _vault.Cleanup.FindExpired(Main.Settings with { AutoCleanupEnabled = true }, DateTime.UtcNow);
        var size = SizeFormatter.Format(expired.Sum(i => i.TotalStoredBytes));
        CleanupPreview = expired.Count == 0
            ? $"Right now nothing is older than {AutoCleanupDays} days."
            : $"Right now {expired.Count:N0} item{(expired.Count == 1 ? "" : "s")} ({size}) {(expired.Count == 1 ? "is" : "are")} older than {AutoCleanupDays} days and not pinned.";
    }

    [RelayCommand]
    private async Task RunCleanupNow()
    {
        await Main.RunCleanupAsync(manual: true);
        RefreshCleanupPreview();
        await RefreshStorageAsync();
    }

    // ===================== Import =====================

    [ObservableProperty] private bool _dropMoves;

    partial void OnDropMovesChanged(bool value)
    {
        if (_loading) return;
        Main.UpdateSettings(s => s with { DefaultDropMode = value ? ImportMode.Move : ImportMode.Copy });
    }

    // ===================== Background =====================

    [ObservableProperty] private bool _blendPreviewsWithBlender;

    partial void OnBlendPreviewsWithBlenderChanged(bool value) => Main.UpdateSettings(s => s with { BlendPreviewsWithBlender = value });

    /// <summary>"Blender 5.2 was found" / "Blender isn't installed", under the switch.</summary>
    public string BlenderStatus => LimboFiles.App.Services.BlenderImport.FindNewest() is { } blender
        ? $"{blender.Name} was found on this PC."
        : "Blender isn't installed on this PC — .blend files show the preview saved in them, if there is one.";

    [ObservableProperty] private bool _keepRunningInTray;
    [ObservableProperty] private bool _startWithWindows;

    partial void OnKeepRunningInTrayChanged(bool value)
    {
        if (_loading) return;
        Main.UpdateSettings(s => s with { KeepRunningInTray = value });
    }

    /// <summary>Writes (or removes) the per-user "Run" entry right away — only when the user ticks the box.</summary>
    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_loading) return;
        try
        {
            LimboFiles.App.Services.StartWithWindows.Set(value);
            if (value && !KeepRunningInTray) KeepRunningInTray = true; // starting hidden only makes sense with the tray
        }
        catch (Exception ex)
        {
            Main.StatusMessage = $"Couldn't change the Windows start-up setting: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Close() => Main.CloseSettings();
}
