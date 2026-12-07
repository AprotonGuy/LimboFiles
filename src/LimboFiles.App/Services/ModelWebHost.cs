using System.IO;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Models3D;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LimboFiles.App.Services;

/// <summary>
/// The locked-down WebView2 setup shared by the 3D viewer window and the hidden thumbnail renderer: the page and its
/// libraries come from the app's Viewer3D folder, model files only from the current <see cref="IModelFileSource"/>.
/// Every other request — internet, other local files, downloads, pop-ups, permission prompts — is refused.
/// </summary>
public static class ModelWebHost
{
    public static string ViewerFolder => Path.Combine(AppContext.BaseDirectory, "Viewer3D");

    public static string PageUrl(string query) => $"https://{ViewerRequestPolicy.AppHost}/index.html?{query}";

    /// <summary>The side-by-side 3D compare page (two models, one shared camera).</summary>
    public static string ComparePageUrl(string query) => $"https://{ViewerRequestPolicy.AppHost}/compare.html?{query}";

    public static async Task<CoreWebView2Environment> InitializeAsync(WebView2 web, string dataFolder, Func<IModelFileSource?> currentSource, ILimboLog log)
    {
        if (!File.Exists(Path.Combine(ViewerFolder, "index.html")))
            throw new FileNotFoundException("The 3D viewer files are missing from the LIMBOFILES folder.");

        Directory.CreateDirectory(dataFolder);
        var environment = await CoreWebView2Environment.CreateAsync(null, dataFolder);
        await web.EnsureCoreWebView2Async(environment);
        var core = web.CoreWebView2;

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
        core.WebResourceRequested += (_, e) => Serve(e, environment, currentSource(), log);
        core.NavigationStarting += (_, e) =>
        {
            if (ViewerRequestPolicy.Classify(e.Uri).Decision != ViewerRequestPolicy.Decision.AllowViewerApp) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        return environment;
    }

    /// <summary>Serves model files from the current source; blocks everything that isn't LIMBOFILES' own.</summary>
    private static void Serve(CoreWebView2WebResourceRequestedEventArgs e, CoreWebView2Environment environment, IModelFileSource? source, ILimboLog log)
    {
        var (decision, path) = ViewerRequestPolicy.Classify(e.Request.Uri);
        if (decision == ViewerRequestPolicy.Decision.AllowViewerApp) return; // page, scripts, styles from the app folder

        if (decision == ViewerRequestPolicy.Decision.Block || path is null || source is null)
        {
            if (decision == ViewerRequestPolicy.Decision.Block)
                log.Warn($"3D viewer blocked a request to {SafeHost(e.Request.Uri)} (only LIMBOFILES' own files are allowed).");
            e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked by LIMBOFILES", "");
            return;
        }

        // Reading from an archive can take a moment: do it off the UI thread.
        var deferral = e.GetDeferral();
        _ = Task.Run(() =>
        {
            try
            {
                return source.Open(path);
            }
            catch (Exception ex)
            {
                log.Warn($"3D viewer could not read '{path}': {ex.Message}");
                return null;
            }
        }).ContinueWith(task =>
        {
            var stream = task.Result;
            e.Response = stream is null
                ? environment.CreateWebResourceResponse(null, 404, "Not found", "")
                : environment.CreateWebResourceResponse(stream, 200, "OK",
                    $"Content-Type: {ViewerRequestPolicy.ContentType(path)}\r\nAccess-Control-Allow-Origin: https://{ViewerRequestPolicy.AppHost}\r\nCache-Control: no-store");
            deferral.Complete();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static string SafeHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Host}" : "an invalid address";

    /// <summary>"data:image/png;base64,…" from the page → PNG bytes; null for anything else.</summary>
    public static byte[]? DecodePngDataUrl(string? data)
    {
        const string prefix = "data:image/png;base64,";
        if (data is null || !data.StartsWith(prefix, StringComparison.Ordinal) || data.Length > 40_000_000) return null;
        try
        {
            var bytes = Convert.FromBase64String(data[prefix.Length..]);
            return bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G' ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
