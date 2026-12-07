using System.Text.Json;
using System.Windows;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Models3D;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LimboFiles.App.Services;

/// <summary>
/// Makes tile pictures of 3D models with LIMBOFILES' own 3D viewer (Viewer3D\index.html?thumb=1), running in a small
/// window far off-screen that never shows in the taskbar or Alt+Tab. One model at a time; the page answers with a
/// transparent PNG. Same locked-down WebView2 setup as the viewer: only the model's own files can be read.
/// Must be used on the UI thread.
/// </summary>
public sealed class ModelThumbnailRenderer(string webViewDataFolder, ILimboLog log)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Window? _window;
    private WebView2? _web;
    private IModelFileSource? _current;
    private TaskCompletionSource<string?>? _answer;
    private bool _unavailable;

    public async Task<byte[]?> RenderAsync(IModelFileSource source, string extension, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_unavailable || !await EnsureStartedAsync()) return null;
            _current = source;
            var answer = _answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var query = string.Join("&",
                "thumb=1",
                $"model={Uri.EscapeDataString(source.MainPath)}",
                $"format={Uri.EscapeDataString(extension)}",
                "light=Studio",
                $"n={Environment.TickCount64}"); // a fresh page for every model
            _web!.CoreWebView2.Navigate(ModelWebHost.PageUrl(query));

            var finished = await Task.WhenAny(answer.Task, Task.Delay(Timeout, ct));
            if (finished != answer.Task)
            {
                ct.ThrowIfCancellationRequested();
                log.Warn($"3D thumbnail of '{source.MainPath}' took too long and was skipped.");
                return null;
            }
            return ModelWebHost.DecodePngDataUrl(await answer.Task);
        }
        finally
        {
            _current = null;
            _answer = null;
            _gate.Release();
        }
    }

    private async Task<bool> EnsureStartedAsync()
    {
        if (_web?.CoreWebView2 is not null) return true;
        try
        {
            _web = new WebView2();
            _window = new Window
            {
                Title = "LIMBOFILES thumbnails",
                Width = 480,
                Height = 360,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Focusable = false,
                IsHitTestVisible = false,
                Content = _web,
            };
            _window.Show();
            if (Application.Current is { } app) app.Exit += (_, _) => Close();

            await ModelWebHost.InitializeAsync(_web, webViewDataFolder, () => _current, log);
            _web.CoreWebView2.WebMessageReceived += OnMessage;
            return true;
        }
        catch (Exception ex)
        {
            // No WebView2 runtime or no 3D support: tiles keep their icons, nothing else is affected.
            _unavailable = true;
            log.Warn($"3D thumbnails are not available: {ex.Message}");
            Close();
            return false;
        }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var root = json.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "thumbnail":
                    _answer?.TrySetResult(root.GetProperty("data").GetString());
                    break;
                case "error":
                    log.Warn($"3D thumbnail of '{_current?.MainPath}' failed: {root.GetProperty("message").GetString()}");
                    _answer?.TrySetResult(null);
                    break;
            }
        }
        catch (Exception ex)
        {
            log.Warn($"3D thumbnail message ignored: {ex.Message}");
            _answer?.TrySetResult(null);
        }
    }

    private void Close()
    {
        try
        {
            _web?.Dispose();
            _window?.Close();
        }
        catch
        {
            // shutting down
        }
        _web = null;
        _window = null;
    }
}
