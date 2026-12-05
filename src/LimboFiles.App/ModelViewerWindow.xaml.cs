using System.IO;
using System.Text.Json;
using System.Windows;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Models3D;
using LimboFiles.Core.Util;
using Microsoft.Web.WebView2.Core;

namespace LimboFiles.App;

/// <summary>One 3D model the viewer can show. <see cref="Create"/> builds the file source when it is displayed.</summary>
public sealed record ModelItem(string Name, string Extension, long SizeBytes, Func<IModelFileSource> Create, Action OpenExternally);

public sealed record ModelViewerOptions(
    string Background,
    string Light,
    Action<string?, string?> SaveLook,
    Action<string, string> OpenExternally,
    string WebViewDataFolder,
    ILimboLog Log);

/// <summary>
/// Hosts the local three.js viewer (Viewer3D\index.html) in WebView2. The page and its libraries are served
/// from the app folder; model files only through <see cref="IModelFileSource"/>. Every other request —
/// internet, other local files, downloads, pop-ups, permission prompts — is refused.
/// </summary>
public partial class ModelViewerWindow : Window
{
    private readonly IReadOnlyList<ModelItem> _models;
    private readonly ModelViewerOptions _options;
    private int _index;
    private IModelFileSource? _current;
    private CoreWebView2Environment? _environment;
    private WindowState _restoreState;
    private WindowStyle _restoreStyle;

    public ModelViewerWindow(IReadOnlyList<ModelItem> models, int index, ModelViewerOptions options)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _models = models;
        _index = Math.Clamp(index, 0, Math.Max(0, models.Count - 1));
        _options = options;
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => Web.Dispose();
    }

    private static string ViewerFolder => Path.Combine(AppContext.BaseDirectory, "Viewer3D");

    private async Task InitializeAsync()
    {
        try
        {
            if (!File.Exists(Path.Combine(ViewerFolder, "index.html")))
                throw new FileNotFoundException("The 3D viewer files are missing from the LIMBOFILES folder.");

            Directory.CreateDirectory(_options.WebViewDataFolder);
            _environment = await CoreWebView2Environment.CreateAsync(null, _options.WebViewDataFolder);
            await Web.EnsureCoreWebView2Async(_environment);
            var core = Web.CoreWebView2;

            var settings = core.Settings;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.AreBrowserAcceleratorKeysEnabled = false; // no Ctrl+P / F5 / Ctrl+F browser behaviour
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsWebMessageEnabled = true;

            core.SetVirtualHostNameToFolderMapping(ViewerRequestPolicy.AppHost, ViewerFolder, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.NavigationStarting += (_, e) =>
            {
                if (ViewerRequestPolicy.Classify(e.Uri).Decision != ViewerRequestPolicy.Decision.AllowViewerApp) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnWebMessage;

            Show(_index);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The 3D viewer needs the Microsoft Edge WebView2 Runtime, which is part of Windows 11 and most Windows 10 PCs. " +
                        "Install it from Microsoft, or use Open to view the model in another app.");
        }
        catch (Exception ex)
        {
            _options.Log.Error("3D viewer could not start", ex);
            ShowMessage($"The 3D viewer couldn't start: {ex.Message}");
        }
    }

    private void Show(int index)
    {
        if (_models.Count == 0 || Web.CoreWebView2 is null) return;
        _index = (index % _models.Count + _models.Count) % _models.Count;
        var model = _models[_index];
        Title = model.Name;
        MessagePanel.Visibility = Visibility.Collapsed;

        try
        {
            _current = model.Create();
        }
        catch (Exception ex)
        {
            _current = null;
            ShowMessage($"\"{model.Name}\" can't be opened: {ex.Message}");
            return;
        }

        var query = string.Join("&",
            $"model={Uri.EscapeDataString(_current.MainPath)}",
            $"format={Uri.EscapeDataString(model.Extension)}",
            $"name={Uri.EscapeDataString(model.Name)}",
            $"size={Uri.EscapeDataString(SizeFormatter.Format(model.SizeBytes))}",
            $"index={_index + 1}",
            $"count={_models.Count}",
            $"bg={Uri.EscapeDataString(_options.Background)}",
            $"light={Uri.EscapeDataString(_options.Light)}");
        Web.CoreWebView2.Navigate($"https://{ViewerRequestPolicy.AppHost}/index.html?{query}");
    }

    /// <summary>Serves model files from the current source; blocks everything that isn't LIMBOFILES' own.</summary>
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var (decision, path) = ViewerRequestPolicy.Classify(e.Request.Uri);
        if (decision == ViewerRequestPolicy.Decision.AllowViewerApp) return; // page, scripts, styles from the app folder

        if (decision == ViewerRequestPolicy.Decision.Block || path is null || _current is null)
        {
            if (decision == ViewerRequestPolicy.Decision.Block)
                _options.Log.Warn($"3D viewer blocked a request to {SafeHost(e.Request.Uri)} (only LIMBOFILES' own files are allowed).");
            e.Response = _environment!.CreateWebResourceResponse(null, 403, "Blocked by LIMBOFILES", "");
            return;
        }

        // Reading from an archive can take a moment: do it off the UI thread.
        var deferral = e.GetDeferral();
        var source = _current;
        _ = Task.Run(() =>
        {
            try
            {
                return source.Open(path);
            }
            catch (Exception ex)
            {
                _options.Log.Warn($"3D viewer could not read '{path}': {ex.Message}");
                return null;
            }
        }).ContinueWith(task =>
        {
            var stream = task.Result;
            e.Response = stream is null
                ? _environment!.CreateWebResourceResponse(null, 404, "Not found", "")
                : _environment!.CreateWebResourceResponse(stream, 200, "OK",
                    $"Content-Type: {ViewerRequestPolicy.ContentType(path)}\r\nAccess-Control-Allow-Origin: https://{ViewerRequestPolicy.AppHost}\r\nCache-Control: no-store");
            deferral.Complete();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var root = json.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "previous": Show(_index - 1); break;
                case "next": Show(_index + 1); break;
                case "close": Close(); break;
                case "fullscreen": ToggleFullscreen(); break;
                case "open":
                    _models[_index].OpenExternally(); // a working copy, also for models inside archives
                    break;
                case "setting":
                    _options.SaveLook(
                        root.TryGetProperty("background", out var bg) ? bg.GetString() : null,
                        root.TryGetProperty("light", out var light) ? light.GetString() : null);
                    break;
                case "error":
                    _options.Log.Warn($"3D viewer: '{_models[_index].Name}' failed: {root.GetProperty("message").GetString()}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _options.Log.Warn($"3D viewer message ignored: {ex.Message}");
        }
    }

    private void ToggleFullscreen()
    {
        if (WindowStyle == WindowStyle.None)
        {
            WindowStyle = _restoreStyle;
            WindowState = _restoreState;
        }
        else
        {
            _restoreStyle = WindowStyle;
            _restoreState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
    }

    private static string SafeHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Host}" : "an invalid address";

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessagePanel.Visibility = Visibility.Visible;
    }
}
