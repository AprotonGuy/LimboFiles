using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace LimboFiles.App.Controls;

/// <summary>
/// LIMBOFILES' own title bar: the logo at 24 px plus the window title (Windows' own caption icon is fixed at 16 px).
/// Minimise / maximise / close stay Windows' own buttons (snap layouts keep working) — they are drawn in a
/// glass strip behind the bar. Call <see cref="Apply"/> once after InitializeComponent; the window's Background
/// moves to its content. In fullscreen (WindowStyle None) the bar hides itself.
/// </summary>
public static class LogoTitleBar
{
    /// <summary>Height of the bar in device-independent pixels.</summary>
    public const double BarHeight = 38;

    /// <summary>The logo picture used inside the app (title bars, empty states, quick menu, Settings).</summary>
    public static readonly Uri LogoUri = new($"pack://application:,,,/{typeof(LogoTitleBar).Assembly.GetName().Name};component/Assets/LIMBOFILES-logo.png");

    public static void Apply(Window window, string? fixedTitle = null)
    {
        if (window.Content is not UIElement original) return;

        var logo = new Image
        {
            Source = new BitmapImage(LogoUri),
            Width = 24,
            Height = 24,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(logo, "LIMBOFILES logo");

        var title = new TextBlock
        {
            Margin = new Thickness(9, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Limbo.Text");
        if (fixedTitle is not null) title.Text = fixedTitle;
        else title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Window.Title)) { Source = window });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 150, 0) };
        row.Children.Add(logo);
        row.Children.Add(title);

        var bar = new Grid { Height = BarHeight, Background = Brushes.Transparent };
        bar.Children.Add(row);
        DockPanel.SetDock(bar, Dock.Top);

        // Move the window's content (and background) under the bar; the window itself becomes see-through so the
        // glass strip with the caption buttons shows above the content.
        window.Content = null;
        var body = new Border { Background = window.Background, Child = original };
        window.Background = Brushes.Transparent;

        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(body);
        window.Content = root;

        void Update()
        {
            if (window.WindowStyle == WindowStyle.None)
            {
                // Fullscreen (viewer, 3D): no bar, no chrome.
                bar.Visibility = Visibility.Collapsed;
                root.Margin = new Thickness(0);
                WindowChrome.SetWindowChrome(window, null);
                return;
            }
            bar.Visibility = Visibility.Visible;
            // A maximised window reaches past the screen edges by the resize border: pad the content by that much,
            // and grow the glass strip / drag area by the same amount so they line up with the bar.
            var inset = window.WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            root.Margin = inset;
            var height = BarHeight + inset.Top;
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = height,
                GlassFrameThickness = new Thickness(0, height, 0, 0),
                ResizeBorderThickness = window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ? new Thickness(0) : new Thickness(6),
                UseAeroCaptionButtons = true,
                CornerRadius = new CornerRadius(0),
            });
        }

        Update();
        window.StateChanged += (_, _) => Update();
        var styleWatcher = DependencyPropertyDescriptor.FromProperty(Window.WindowStyleProperty, typeof(Window));
        EventHandler onStyle = (_, _) => Update();
        styleWatcher.AddValueChanged(window, onStyle);
        window.Closed += (_, _) => styleWatcher.RemoveValueChanged(window, onStyle);
    }
}
