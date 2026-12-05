using System.IO;
using System.Windows;
using System.Windows.Threading;
using LimboFiles.App.Services;
using LimboFiles.App.ViewModels;
using LimboFiles.Core;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Vault;

namespace LimboFiles.App;

public partial class App : Application
{
    private const string MutexName = @"Local\LIMBOFILES.SingleInstance.v1";
    private const string ShowEventName = @"Local\LIMBOFILES.Show.v1";

    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showSignal;
    private ILimboLog _log = NullLog.Instance;
    private TrayIcon? _tray;
    private MainViewModel? _viewModel;

    /// <summary>True once the user really chose to exit (not just closed the window to the tray).</summary>
    public static bool IsExiting { get; private set; }

    public static new App Current => (App)Application.Current;

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);

    /// <summary>
    /// Tells Explorer that LIMBOFILES.exe may have a new icon. Explorer otherwise keeps showing the icon it cached for
    /// this path — after the logo change that was the old "L". Cheap; runs on each start.
    /// </summary>
    private static void RefreshShellIcon()
    {
        try
        {
            const int SHCNE_UPDATEITEM = 0x00002000;
            const uint SHCNF_PATHW = 0x0005, SHCNF_FLUSHNOWAIT = 0x3000;
            if (Environment.ProcessPath is { } exe) SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, exe, IntPtr.Zero);
        }
        catch (Exception)
        {
            // Cosmetic only.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // One LIMBOFILES at a time, so two processes never write the vault simultaneously.
        // A second launch just brings the running one to the front.
        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ShowEventName);
                signal.Set();
            }
            catch
            {
                MessageBox.Show("LIMBOFILES is already running.", "LIMBOFILES", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        RefreshShellIcon();
        base.OnStartup(e);

        // The storage location to open: the active one from the list (Settings → Storage locations).
        var locations = Core.Locations.LocationRegistry.Default();
        Core.Locations.StorageLocation location;
        string? locationNotice = null;
        try
        {
            (location, locationNotice) = locations.ResolveStartup();
        }
        catch
        {
            location = new Core.Locations.StorageLocation("main", "Main", locations.DefaultRoot);
        }
        var paths = new VaultPaths(location.Path);
        LimboVault vault;
        try
        {
            paths.EnsureCreated();
            _log = new FileLog(paths.LogsDir);
            _log.Info($"LIMBOFILES {typeof(App).Assembly.GetName().Version} starting. Location “{location.Name}”: {paths.Root}");
            vault = LimboVault.Open(paths, _log, new VaultOptions { RemoveSource = RecycleBin.Send });
        }
        catch (Exception ex)
        {
            _log.Error("Could not open the vault", ex);
            MessageBox.Show($"LIMBOFILES couldn't open its vault at:\n{paths.Root}\n\n{ex.Message}", "LIMBOFILES",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _log.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        ThemeManager.Apply(this, vault.Settings.Load().Theme);
        ThemeManager.PrepareThumbnailCache(paths, _log);

        ApplyFirstRunStartWithWindows();
        _viewModel = new MainViewModel(vault, new WpfDialogs(), _log);
        _viewModel.AttachLocations(locations, location.Id, locationNotice);
        var window = new MainWindow { DataContext = _viewModel };
        MainWindow = window;

        _tray = new TrayIcon(new TrayActions(
            Open: ShowMainWindow,
            QuickMenu: ShowQuickMenu,
            Exit: ExitApplication,
            QuickMenuShortcut: () => _viewModel?.Settings.GlobalHotkey,
            IsStartWithWindows: SafeIsStartWithWindows,
            SetStartWithWindows: SetStartWithWindows));
        var startInTray = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        UpdateTrayVisibility(startInTray);
        _viewModel.SettingsChanged += (_, _) => UpdateTrayVisibility(false);

        if (startInTray)
        {
            // Started with Windows: stay in the notification area; the window is created (for the shortcut) but hidden.
            new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        }
        else
        {
            window.Show();
        }

        StartShowSignalListener();

        var startupFiles = e.Args.Where(p => !p.StartsWith("--") && (File.Exists(p) || Directory.Exists(p))).ToArray();
        _ = _viewModel.InitializeAsync(startupFiles);
    }

    /// <summary>The tray icon shows when "keep running in the tray" is on, or when started with Windows.</summary>
    private void UpdateTrayVisibility(bool startedInTray)
    {
        if (_tray is null || _viewModel is null) return;
        _tray.Visible = startedInTray || _viewModel.Settings.KeepRunningInTray || _tray.Visible && !MainWindow.IsVisible;
    }

    internal void ShowTrayTip(string title, string text)
    {
        if (_tray is null) return;
        _tray.Visible = true;
        _tray.ShowTip(title, text);
    }

    public void ShowMainWindow()
    {
        if (MainWindow is not { } window) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
        UpdateTrayVisibility(false);
    }

    // ===================== Floating quick menu =====================

    private QuickMenuWindow? _quickMenu;

    private QuickMenuWindow? QuickMenu
    {
        get
        {
            if (_quickMenu is null && _viewModel is not null) _quickMenu = new QuickMenuWindow(_viewModel);
            return _quickMenu;
        }
    }

    /// <summary>Tray click: open the floating quick menu over whatever program is in front.</summary>
    public void ShowQuickMenu() => QuickMenu?.ShowMenu();

    /// <summary>System-wide shortcut: open the floating quick menu, or close it when it is already open.</summary>
    public void ToggleQuickMenu() => QuickMenu?.Toggle();

    // ===================== Start with Windows =====================

    private const string AppKey = @"Software\LIMBOFILES";
    private const string StartWithWindowsOfferedValue = "StartWithWindowsOffered";

    /// <summary>
    /// "Start with Windows" is on by default: the first time LIMBOFILES runs for this Windows user it adds itself
    /// (hidden, in the tray). Done once — if the user switches it off later, it stays off.
    /// Never in test mode (LIMBOFILES_VAULT_ROOT), so test runs don't touch the real start-up list.
    /// </summary>
    private void ApplyFirstRunStartWithWindows()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(VaultPaths.RootOverrideVariable))) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AppKey);
            if (key.GetValue(StartWithWindowsOfferedValue) is not null) return;
            StartWithWindows.Set(true);
            key.SetValue(StartWithWindowsOfferedValue, 1, Microsoft.Win32.RegistryValueKind.DWord);
            _log.Info("Start with Windows switched on (first run default).");
        }
        catch (Exception ex)
        {
            _log.Warn($"Couldn't switch on Start with Windows: {ex.Message}");
        }
    }

    private static bool SafeIsStartWithWindows()
    {
        try
        {
            return StartWithWindows.IsEnabled();
        }
        catch
        {
            return false;
        }
    }

    private void SetStartWithWindows(bool enabled)
    {
        if (_viewModel is null) return;
        try
        {
            StartWithWindows.Set(enabled);
            // Starting hidden only makes sense when closing the window keeps LIMBOFILES in the tray.
            if (enabled && !_viewModel.Settings.KeepRunningInTray) _viewModel.UpdateSettings(s => s with { KeepRunningInTray = true });
            _viewModel.StatusMessage = enabled ? "LIMBOFILES now starts with Windows (in the tray)." : "LIMBOFILES no longer starts with Windows.";
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Couldn't change the Windows start-up setting: {ex.Message}";
        }
    }

    public void ExitApplication()
    {
        IsExiting = true;
        MainWindow?.Close();
        Shutdown();
    }

    /// <summary>Starts a fresh LIMBOFILES (e.g. after a theme change) and closes this one.</summary>
    public void Restart()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        IsExiting = true;
        // Free the single-instance lock first, or the new process would just wake this one.
        if (_ownsMutex)
        {
            _instanceMutex?.ReleaseMutex();
            _ownsMutex = false;
        }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Error("Restart failed", ex);
        }
        MainWindow?.Close();
        Shutdown();
    }

    /// <summary>Waits (on a background thread) for a second launch asking this instance to come forward.</summary>
    private void StartShowSignalListener()
    {
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (_showSignal.WaitOne())
            {
                if (IsExiting) return;
                Dispatcher.BeginInvoke(ShowMainWindow);
            }
        })
        {
            IsBackground = true,
            Name = "LIMBOFILES show signal",
        };
        thread.Start();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log.Error("Unhandled UI exception", e.Exception);
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDetails were written to the LIMBOFILES log.",
            "LIMBOFILES", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        _log.Info("LIMBOFILES exiting.");
        _tray?.Dispose();
        _showSignal?.Set(); // lets the listener thread end
        if (_ownsMutex) _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
