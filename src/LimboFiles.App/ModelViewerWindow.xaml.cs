using System.IO;
using System.Text.Json;
using System.Windows;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Models3D;
using LimboFiles.Core.Util;
using Microsoft.Web.WebView2.Core;

namespace LimboFiles.App;

/// <summary>
/// One 3D model the viewer can show. <see cref="Create"/> builds the file source when it is displayed.
/// <see cref="ThumbnailKey"/> names its library tile picture ("Use this view as thumbnail"); null: no tile to set.
/// </summary>
public sealed record ModelItem(string Name, string Extension, long SizeBytes, Func<IModelFileSource> Create, Action OpenExternally,
    string? ThumbnailKey = null);

public sealed record ModelViewerOptions(
    string Background,
    string Light,
    Action<string?, string?> SaveLook,
    Action<string, string> OpenExternally,
    string WebViewDataFolder,
    ILimboLog Log,
    Services.ModelThumbnails? Thumbnails = null);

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

    private async Task InitializeAsync()
    {
        try
        {
            _environment = await Services.ModelWebHost.InitializeAsync(Web, _options.WebViewDataFolder, () => _current, _options.Log);
            Web.CoreWebView2.WebMessageReceived += OnWebMessage;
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
        if (model.ThumbnailKey is { } key && _options.Thumbnails is { } thumbnails)
            query += $"&thumbnail={(thumbnails.HasView(key) ? "view" : "auto")}";
        Web.CoreWebView2.Navigate(Services.ModelWebHost.PageUrl(query));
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
                case "thumbnail":
                    // "Use this view as thumbnail": a transparent PNG of the current camera view.
                    if (_models[_index].ThumbnailKey is { } key && _options.Thumbnails is { } thumbnails
                        && Services.ModelWebHost.DecodePngDataUrl(root.GetProperty("data").GetString()) is { } png)
                        thumbnails.SaveView(key, png);
                    break;
                case "thumbnailReset":
                    if (_models[_index].ThumbnailKey is { } resetKey) _options.Thumbnails?.ResetView(resetKey);
                    break;
                case "compare":
                    ShowCompareMenu(new Rect(Number(root, "x"), Number(root, "y"), Number(root, "width"), Number(root, "height")));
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

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessagePanel.Visibility = Visibility.Visible;
    }

    private static double Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : 0;

    /// <summary>"Compare with…": another model from this list or a model file on the PC, next to the current one.</summary>
    private void ShowCompareMenu(Rect button)
    {
        if (_models.Count == 0) return;
        var current = _models[_index];
        if (!ModelCompareWindow.CanCompare(current.Extension)) return;
        var others = _models.Where((m, i) => i != _index && ModelCompareWindow.CanCompare(m.Extension))
            .Select(m => new CompareMenu.Choice(m.Name, () => OpenCompare(current, m))).ToList();
        CompareMenu.Show(Web, button, current.Name, others, ModelCompareWindow.CanCompare, path =>
        {
            var name = Path.GetFileName(path);
            OpenCompare(current, new ModelItem(name, LimboFiles.Core.Model.FileCategorizer.NormalizeExtension(path), new FileInfo(path).Length,
                () => new SingleFileModelSource(path), () => _options.OpenExternally(name, path)));
        });
    }

    private void OpenCompare(ModelItem left, ModelItem right)
    {
        var window = new ModelCompareWindow(left, right, _options) { Owner = Owner };
        window.Show();
        window.Activate();
    }
}