using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.App.Services;
using LimboFiles.Core.Util;

namespace LimboFiles.App;

/// <summary>One side of a comparison: the stored file on disk (vault originals are never modified).</summary>
public sealed record CompareSource(string Name, string Path, long SizeBytes);

/// <summary>
/// Side-by-side image comparison. Both images share one zoom level and one pan offset, measured in original
/// pixels, so the same detail stays lined up on both sides even when the files have different resolutions.
/// </summary>
public partial class CompareWindow : Window
{
    /// <summary>Longest side decoded for comparing (keeps memory sane for huge images; 1:1 stays sharp up to this size).</summary>
    private const int MaxDecodeSide = 8192;

    private CompareSource _left;
    private CompareSource _right;
    private (double W, double H) _leftSize;
    private (double W, double H) _rightSize;
    private double _scale = 1;
    private Vector _offset;
    private Point? _panFrom;
    private bool _fitPending = true;
    private int _background;

    private static readonly string[] BackgroundNames = ["checkerboard", "dark", "light"];

    public CompareWindow(CompareSource left, CompareSource right)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _left = left;
        _right = right;
        ApplyBackground();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        LeftName.Text = _left.Name;
        RightName.Text = _right.Name;
        var (leftImage, leftInfo) = await Task.Run(() => Decode(_left.Path));
        var (rightImage, rightInfo) = await Task.Run(() => Decode(_right.Path));
        LeftImage.Source = leftImage;
        RightImage.Source = rightImage;
        _leftSize = SizeOf(leftImage, leftInfo);
        _rightSize = SizeOf(rightImage, rightInfo);
        LeftInfo.Text = Describe(_left, leftImage, leftInfo);
        RightInfo.Text = Describe(_right, rightImage, rightInfo);
        _fitPending = true;
        Fit();
    }

    private static (BitmapSource? Image, ImageService.ImageInfo? Info) Decode(string path)
    {
        var info = ImageService.ReadInfo(path);
        var image = ImageService.Load(path, MaxDecodeSide);
        return (image, info);
    }

    /// <summary>Displayed size in original pixels (so 1:1 really means one image pixel per screen pixel).</summary>
    private static (double, double) SizeOf(BitmapSource? image, ImageService.ImageInfo? info) =>
        info is { Width: > 0, Height: > 0 } known ? (known.Width, known.Height)
        : image is not null ? (image.PixelWidth, image.PixelHeight) : (0, 0);

    private static string Describe(CompareSource source, BitmapSource? image, ImageService.ImageInfo? info)
    {
        if (image is null) return $"Can't be shown · {SizeFormatter.Format(source.SizeBytes)}";
        var (w, h) = SizeOf(image, info);
        return $"{w:N0} × {h:N0} px · {SizeFormatter.Format(source.SizeBytes)}";
    }

    // ===================== Layout =====================

    private void Layout()
    {
        Place(LeftImage, LeftPane, _leftSize);
        Place(RightImage, RightPane, _rightSize);
        ZoomText.Text = $"{_scale * 100:0}%";
    }

    /// <summary>Centres the image in its pane, then applies the shared zoom and pan.</summary>
    private void Place(Image image, FrameworkElement pane, (double W, double H) size)
    {
        if (size.W <= 0) return;
        var scale = _scale * MatchFactor(size);
        image.Width = size.W * scale;
        image.Height = size.H * scale;
        Canvas.SetLeft(image, (pane.ActualWidth - image.Width) / 2 + _offset.X);
        Canvas.SetTop(image, (pane.ActualHeight - image.Height) / 2 + _offset.Y);
    }

    private bool MatchSizes => MatchToggle.IsChecked == true;

    /// <summary>With "Match size" the smaller image is enlarged to the width of the larger one.</summary>
    private double MatchFactor((double W, double H) size)
    {
        if (!MatchSizes || size.W <= 0) return 1;
        var widest = Math.Max(_leftSize.W, _rightSize.W);
        return widest / size.W;
    }

    private void OnMatchSize(object sender, RoutedEventArgs e) => Fit();

    private void Fit()
    {
        if (LeftPane.ActualWidth <= 0) return;
        var scales = new List<double>();
        if (_leftSize.W > 0) scales.Add(Math.Min(LeftPane.ActualWidth / _leftSize.W, LeftPane.ActualHeight / _leftSize.H) / MatchFactor(_leftSize));
        if (_rightSize.W > 0) scales.Add(Math.Min(RightPane.ActualWidth / _rightSize.W, RightPane.ActualHeight / _rightSize.H) / MatchFactor(_rightSize));
        _scale = scales.Count == 0 ? 1 : Math.Min(1, scales.Min()) * 0.96;
        _offset = default;
        _fitPending = false;
        Layout();
    }

    private void OnPaneSize(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending) Fit();
        else Layout();
    }

    // ===================== Zoom & pan (shared) =====================

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var pane = (FrameworkElement)sender;
        var factor = e.Delta > 0 ? 1.2 : 1 / 1.2;
        ZoomAround(pane, e.GetPosition(pane), factor);
        e.Handled = true;
    }

    /// <summary>Keeps the point under the mouse in place while zooming.</summary>
    private void ZoomAround(FrameworkElement pane, Point mouse, double factor)
    {
        var newScale = Math.Clamp(_scale * factor, 0.02, 32);
        factor = newScale / _scale;
        var centre = new Point(pane.ActualWidth / 2 + _offset.X, pane.ActualHeight / 2 + _offset.Y);
        _offset += (centre - mouse) * (factor - 1);
        _scale = newScale;
        Layout();
    }

    private void OnPanStart(object sender, MouseButtonEventArgs e)
    {
        _panFrom = e.GetPosition(this);
        ((UIElement)sender).CaptureMouse();
    }

    private void OnPanMove(object sender, MouseEventArgs e)
    {
        if (_panFrom is not { } from) return;
        var now = e.GetPosition(this);
        _offset += now - from;
        _panFrom = now;
        Layout();
    }

    private void OnPanEnd(object sender, MouseButtonEventArgs e)
    {
        _panFrom = null;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    // ===================== Buttons & keys =====================

    private void OnFit(object sender, RoutedEventArgs e) => Fit();

    private void OnActual(object sender, RoutedEventArgs e)
    {
        _scale = 1;
        _offset = default;
        Layout();
    }

    private void OnSwap(object sender, RoutedEventArgs e)
    {
        (_left, _right) = (_right, _left);
        (_leftSize, _rightSize) = (_rightSize, _leftSize);
        (LeftImage.Source, RightImage.Source) = (RightImage.Source, LeftImage.Source);
        (LeftName.Text, RightName.Text) = (RightName.Text, LeftName.Text);
        (LeftInfo.Text, RightInfo.Text) = (RightInfo.Text, LeftInfo.Text);
        Layout();
    }

    private void OnBackground(object sender, RoutedEventArgs e)
    {
        _background = (_background + 1) % BackgroundNames.Length;
        ApplyBackground();
    }

    private void ApplyBackground()
    {
        Brush brush = _background switch
        {
            1 => new SolidColorBrush(Color.FromRgb(0x07, 0x01, 0x09)),
            2 => new SolidColorBrush(Color.FromRgb(0xF3, 0xF8, 0xF6)),
            _ => Checkerboard(),
        };
        LeftPane.Background = brush;
        RightPane.Background = brush;
    }

    private static Brush Checkerboard()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x2E, 0x38, 0x50)), null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2E)), null,
            new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 8, 8)), new RectangleGeometry(new Rect(8, 8, 8, 8)) } }));
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.D0 or Key.NumPad0: Fit(); break;
            case Key.D1 or Key.NumPad1: OnActual(this, e); break;
            case Key.S: OnSwap(this, e); break;
            case Key.B: OnBackground(this, e); break;
            case Key.M: MatchToggle.IsChecked = !MatchSizes; Fit(); break;
            case Key.OemPlus or Key.Add: ZoomAround(LeftPane, new Point(LeftPane.ActualWidth / 2, LeftPane.ActualHeight / 2), 1.2); break;
            case Key.OemMinus or Key.Subtract: ZoomAround(LeftPane, new Point(LeftPane.ActualWidth / 2, LeftPane.ActualHeight / 2), 1 / 1.2); break;
            default: return;
        }
        e.Handled = true;
    }
}
