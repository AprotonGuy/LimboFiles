using System.Runtime.ExceptionServices;
using System.Windows;

namespace LimboFiles.Tests;

/// <summary>
/// Loads the real application resources and builds every window (without showing them).
/// Catches XAML mistakes that would otherwise only crash the app at startup.
/// </summary>
public class UiSmokeTests
{
    [Fact]
    public void App_resources_and_windows_load()
    {
        RunSta(() =>
        {
            var app = Application.Current as LimboFiles.App.App ?? new LimboFiles.App.App();
            app.InitializeComponent();
            Assert.NotNull(app.TryFindResource("Limbo.Primary"));

            var main = new LimboFiles.App.MainWindow();
            Assert.NotNull(main.FindName("QuickSearchBox"));
            Assert.NotNull(main.FindName("EntryList"));
            var viewer = new LimboFiles.App.ViewerWindow(
                [new LimboFiles.App.ViewerSource("x.png", "caption", "png", () => null, () => null)], 0,
                new LimboFiles.App.ViewerOptions(LimboFiles.Core.Settings.ViewerBackground.Checkerboard, _ => { }, (_, _) => { }));
            Assert.NotNull(viewer.FindName("ContentImage"));
            var model = new LimboFiles.App.ModelViewerWindow([], 0, new LimboFiles.App.ModelViewerOptions("Dark", "Studio", (_, _) => { }, (_, _) => { },
                Path.GetTempPath(), LimboFiles.Core.Logging.NullLog.Instance));
            Assert.NotNull(model.FindName("Web"));
            model.Close();
            var emptyPlan = new LimboFiles.Core.Services.RemovalPlan([], [], []);
            var empty = new LimboFiles.App.EmptyWindow(new LimboFiles.App.EmptyRequest(emptyPlan, emptyPlan));
            Assert.NotNull(empty.FindName("EmptyButton"));
            empty.Close();
            var compare = new LimboFiles.App.CompareWindow(new LimboFiles.App.CompareSource("a.png", "a.png", 1), new LimboFiles.App.CompareSource("b.png", "b.png", 1));
            Assert.NotNull(compare.FindName("MatchToggle"));
            compare.Close();
            var choice = new LimboFiles.App.ChoiceWindow("Title", "Message", [new LimboFiles.App.Choice("A", "first"), new LimboFiles.App.Choice("B", "second")]);
            Assert.NotNull(choice.FindName("Choices"));
            choice.Close();
            var input = new LimboFiles.App.InputWindow("New group", "Message", "", n => string.IsNullOrWhiteSpace(n) ? "empty" : null);
            Assert.NotNull(input.FindName("ValueBox"));
            input.Close();

            // The light theme must define exactly the same colour keys as the dark one, or a screen would crash on start.
            static HashSet<string> Keys(string name) =>
                new ResourceDictionary { Source = new Uri($"pack://application:,,,/LIMBOFILES;component/Themes/{name}", UriKind.Absolute) }
                    .Keys.Cast<object>().Select(k => k.ToString()!).ToHashSet();
            var dark = Keys("Tokens.Dark.xaml");
            Assert.Equal(dark.OrderBy(k => k), Keys("Tokens.Light.xaml").OrderBy(k => k));
            Assert.Contains("Limbo.Bg", dark);
            main.Close();
            viewer.Close();
        });
    }

    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
