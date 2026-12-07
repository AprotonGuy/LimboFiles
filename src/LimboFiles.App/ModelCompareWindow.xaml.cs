using System.Text.Json;
using System.Windows;
using LimboFiles.Core.Models3D;
using LimboFiles.Core.Util;
using Microsoft.Web.WebView2.Core;

namespace LimboFiles.App;

/// <summary>
/// Two 3D models side by side with one shared camera (Viewer3D\compare.html). Uses the same locked-down
/// WebView2 setup as the 3D viewer: the left model's files are served under "a/", the right one's under "b/"
/// (<see cref="PairModelSource"/>); nothing else on the PC or the internet can be reached. Read-only.
/// </summary>
public partial class ModelCompareWindow : Window
{
    private readonly ModelItem _left;
    private readonly ModelItem _right;
    private readonly ModelViewerOptions _options;
    private PairModelSource? _source;

    public ModelCompareWindow(ModelItem left, ModelItem right, ModelViewerOptions options)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _left = left;
        _right = right;
        _options = options;
        Title = $"Compare · {left.Name} ↔ {right.Name}";
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => Web.Dispose();
    }

    /// <summary>File types this window can put side by side (any two models the 3D viewer can show).</summary>
    public static bool CanCompare(string extension) => ModelFormats.IsViewable(extension);

    private async Task InitializeAsync()
    {
        try
        {
            _source = new PairModelSource(_left.Create(), _right.Create());
        }
        catch (Exception ex)
        {
            ShowMessage($"These models can't be opened: {ex.Message}");
            return;
        }

        try
        {
            await Services.ModelWebHost.InitializeAsync(Web, _options.WebViewDataFolder, () => _source, _options.Log);
            Web.CoreWebView2.WebMessageReceived += OnWebMessage;
            var query = string.Join("&",
                $"a={Uri.EscapeDataString(_source.LeftPath)}",
                $"af={Uri.EscapeDataString(_left.Extension)}",
                $"an={Uri.EscapeDataString(_left.Name)}",
                $"as={Uri.EscapeDataString(SizeFormatter.Format(_left.SizeBytes))}",
                $"b={Uri.EscapeDataString(_source.RightPath)}",
                $"bf={Uri.EscapeDataString(_right.Extension)}",
                $"bn={Uri.EscapeDataString(_right.Name)}",
                $"bs={Uri.EscapeDataString(SizeFormatter.Format(_right.SizeBytes))}",
                $"bg={Uri.EscapeDataString(_options.Background)}",
                $"light={Uri.EscapeDataString(_options.Light)}");
            Web.CoreWebView2.Navigate(Services.ModelWebHost.ComparePageUrl(query));
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("Comparing 3D models needs the Microsoft Edge WebView2 Runtime, which is part of Windows 11 and most Windows 10 PCs.");
        }
        catch (Exception ex)
        {
            _options.Log.Error("3D compare could not start", ex);
            ShowMessage($"The 3D compare couldn't start: {ex.Message}");
        }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var root = json.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "close": Close(); break;
                case "setting":
                    _options.SaveLook(
                        root.TryGetProperty("background", out var bg) ? bg.GetString() : null,
                        root.TryGetProperty("light", out var light) ? light.GetString() : null);
                    break;
                case "error":
                    _options.Log.Warn($"3D compare: {root.GetProperty("message").GetString()}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _options.Log.Warn($"3D compare message ignored: {ex.Message}");
        }
    }

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessagePanel.Visibility = Visibility.Visible;
    }
}
