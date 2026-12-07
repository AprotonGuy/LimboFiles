using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.App.Services;
using LimboFiles.Core.Code;
using LimboFiles.Core.Util;

namespace LimboFiles.App;

/// <summary>
/// One side of a comparison: a file on disk (vault originals are never modified). <paramref name="TempFolder"/>:
/// a throw-away copy made for this comparison (e.g. a file inside a ZIP), removed when the window closes.
/// </summary>
public sealed record CompareSource(string Name, string Path, long SizeBytes, string? TempFolder = null);

/// <summary>One row of the text comparison, with the changed part of a changed line split out for highlighting.</summary>
public sealed class DiffRowView
{
    public DiffRowView(DiffRow row)
    {
        Kind = row.Kind;
        LeftNumber = row.LeftNumber?.ToString() ?? "";
        RightNumber = row.RightNumber?.ToString() ?? "";
        var left = Visible(row.LeftText);
        var right = Visible(row.RightText);
        if (row.Kind == DiffKind.Changed)
        {
            var (start, leftLength, rightLength) = TextDiff.ChangedSpan(left, right);
            (LeftPre, LeftMid, LeftPost) = (left[..start], left.Substring(start, leftLength), left[(start + leftLength)..]);
            (RightPre, RightMid, RightPost) = (right[..start], right.Substring(start, rightLength), right[(start + rightLength)..]);
        }
        else
        {
            LeftPre = left;
            RightPre = right;
        }
    }

    public DiffKind Kind { get; }
    public string LeftNumber { get; }
    public string RightNumber { get; }
    public string LeftPre { get; } = "";
    public string LeftMid { get; } = "";
    public string LeftPost { get; } = "";
    public string RightPre { get; } = "";
    public string RightMid { get; } = "";
    public string RightPost { get; } = "";

    /// <summary>Tabs as 4 spaces, so indentation looks the same on both sides.</summary>
    private static string Visible(string? text) => text?.Replace("\t", "    ") ?? "";
}

/// <summary>
/// Side-by-side comparison of two files of the same family:
/// <list type="bullet">
/// <item>pictures — photos/images, SVGs and PDF/AI pages, also mixed (e.g. a PNG against a PDF page). Both sides share
/// one zoom level and one pan offset; PDFs turn their pages together (page 3 left = page 3 right);</item>
/// <item>text and code — line by line, removed/changed lines red on the left, new/changed lines green on the right,
/// the changed words in a stronger shade. One list of rows, so both sides always scroll together.</item>
/// </list>
/// </summary>
public partial class CompareWindow : Window
{
    /// <summary>Longest side decoded for comparing (keeps memory sane for huge images; 1:1 stays sharp up to this size).</summary>
    private const int MaxDecodeSide = 8192;

    /// <summary>PDF pages are drawn at this many pixels per page unit, so zooming in up to 200% stays sharp.</summary>
    private const double PdfRenderScale = 2;

    /// <summary>Text files: how much is compared at most (the start of bigger files).</summary>
    private const long MaxTextBytes = 4 * 1024 * 1024;
    private const int MaxTextLines = 100_000;

    private static readonly string[] BackgroundNames = ["checkerboard", "dark", "light"];

    /// <summary>Everything about one side; swapping just swaps the two.</summary>
    private sealed class Side(CompareSource source)
    {
        public CompareSource Source { get; } = source;
        public ViewerKind Kind { get; } = ViewerFormats.KindOf(System.IO.Path.GetExtension(source.Path).TrimStart('.'));
        public VectorService.PdfHandle? Pdf { get; set; }
        public int PageCount { get; set; } = 1;
        public ImageSource? Image { get; set; }
        /// <summary>Displayed size at 100% (image pixels, or a PDF page's size in WPF units).</summary>
        public (double W, double H) Size { get; set; }
        public string Info { get; set; } = "";
        public string? Problem { get; set; }
        public CodeText? Text { get; set; }
    }

    private enum Family { Picture, Text }

    private static Family? FamilyOf(string extension) => ViewerFormats.KindOf(extension) switch
    {
        ViewerKind.Raster or ViewerKind.AnimatedGif or ViewerKind.Svg or ViewerKind.Pdf => Family.Picture,
        ViewerKind.Code => Family.Text,
        _ => null,
    };

    /// <summary>Two pictures (images, SVG, PDF — also mixed) or two text/code files can be put side by side.</summary>
    public static bool CanCompare(string leftExtension, string rightExtension) =>
        FamilyOf(leftExtension) is { } family && FamilyOf(rightExtension) == family;

    private bool IsText => _left.Kind == ViewerKind.Code && _right.Kind == ViewerKind.Code;

    private IReadOnlyList<int> _diffStarts = [];
    private int _diffIndex = -1;

    private Side _left;
    private Side _right;
    private int _page; // shared page index for PDFs
    private int _renderVersion;
    private double _scale = 1;
    private Vector _offset;
    private Point? _panFrom;
    private bool _fitPending = true;
    private int _background;

    public CompareWindow(CompareSource left, CompareSource right)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _left = new Side(left);
        _right = new Side(right);
        ApplyBackground();
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) =>
        {
            _left.Pdf?.Dispose();
            _right.Pdf?.Dispose();
            Services.CompareFiles.Remove(left.TempFolder);
            Services.CompareFiles.Remove(right.TempFolder);
        };
    }

    /// <summary>File types this window can put side by side (with another file of the same family).</summary>
    public static bool CanCompare(string extension) => FamilyOf(extension) is not null;

    private async Task LoadAsync()
    {
        ShowNames();
        if (IsText) ShowTextMode();
        await Task.WhenAll(OpenAsync(_left), OpenAsync(_right));
        if (IsText) await ShowDiffAsync();
        else await RenderPageAsync(fit: true);
    }

    /// <summary>Opens the file (PDFs stay open to turn pages); pictures are decoded right away.</summary>
    private static async Task OpenAsync(Side side)
    {
        try
        {
            switch (side.Kind)
            {
                case ViewerKind.Pdf:
                    side.Pdf = await VectorService.OpenPdfAsync(side.Source.Path, null);
                    side.PageCount = Math.Max(1, side.Pdf.PageCount);
                    break;
                case ViewerKind.Code:
                    var text = await Task.Run(() => CodeText.ReadFile(side.Source.Path, MaxTextBytes, MaxTextLines));
                    if (text.IsBinary)
                    {
                        side.Problem = $"“{side.Source.Name}” isn't a text file.";
                        side.Info = $"Not text · {SizeFormatter.Format(side.Source.SizeBytes)}";
                        break;
                    }
                    side.Text = text;
                    side.Info = $"{text.LineCount:N0} line{(text.LineCount == 1 ? "" : "s")} · {text.EncodingName} · {SizeFormatter.Format(side.Source.SizeBytes)}"
                                + (text.Truncated ? " · only the start is compared" : "");
                    break;
                case ViewerKind.Svg:
                    var svg = await Task.Run(() => VectorService.LoadSvg(() => File.OpenRead(side.Source.Path)));
                    side.Image = svg.Image;
                    side.Size = (svg.Size.Width, svg.Size.Height);
                    side.Info = $"SVG · {svg.Size.Width:N0} × {svg.Size.Height:N0} · {SizeFormatter.Format(side.Source.SizeBytes)}";
                    break;
                default:
                    var (image, info) = await Task.Run(() => (ImageService.Load(side.Source.Path, MaxDecodeSide), ImageService.ReadInfo(side.Source.Path)));
                    side.Image = image;
                    side.Size = info is { Width: > 0, Height: > 0 } known ? (known.Width, known.Height)
                        : image is not null ? (image.PixelWidth, image.PixelHeight) : (0, 0);
                    side.Info = image is null
                        ? $"Can't be shown · {SizeFormatter.Format(side.Source.SizeBytes)}"
                        : $"{side.Size.W:N0} × {side.Size.H:N0} px · {SizeFormatter.Format(side.Source.SizeBytes)}";
                    break;
            }
        }
        catch (Exception ex)
        {
            side.Problem = ex is InvalidDataException ? ex.Message : "This file can't be shown.";
            side.Info = $"Can't be shown · {SizeFormatter.Format(side.Source.SizeBytes)}";
        }
    }

    /// <summary>Draws the current page of each PDF side (pictures don't change), then updates the screen.</summary>
    private async Task RenderPageAsync(bool fit)
    {
        var version = ++_renderVersion;
        var pages = PageCount;
        _page = Math.Clamp(_page, 0, pages - 1);
        foreach (var side in new[] { _left, _right })
        {
            if (side.Pdf is not { } pdf) continue;
            if (_page >= side.PageCount)
            {
                side.Image = null;
                side.Size = (0, 0);
                side.Info = $"Has only {side.PageCount} page{(side.PageCount == 1 ? "" : "s")} · {SizeFormatter.Format(side.Source.SizeBytes)}";
                continue;
            }
            try
            {
                var size = pdf.PageSize(_page);
                var image = await pdf.RenderPageAsync(_page, (int)Math.Round(size.Width * PdfRenderScale));
                if (version != _renderVersion) return; // a newer page was asked for meanwhile
                side.Image = image;
                side.Size = (size.Width, size.Height);
                side.Info = $"PDF · page {_page + 1} of {side.PageCount} · {SizeFormatter.Format(side.Source.SizeBytes)}";
            }
            catch (Exception)
            {
                side.Image = null;
                side.Size = (0, 0);
                side.Info = $"Page {_page + 1} can't be shown";
            }
        }
        if (version != _renderVersion) return;
        ShowSides();
        if (fit) _fitPending = true;
        if (_fitPending) Fit();
        else Layout();
    }

    private int PageCount => Math.Max(_left.Pdf is null ? 1 : _left.PageCount, _right.Pdf is null ? 1 : _right.PageCount);

    private void ShowNames()
    {
        LeftName.Text = _left.Source.Name;
        RightName.Text = _right.Source.Name;
        Title = $"Compare — {_left.Source.Name} and {_right.Source.Name}";
    }

    private void ShowSides()
    {
        ShowNames();
        LeftImage.Source = _left.Image;
        RightImage.Source = _right.Image;
        LeftInfo.Text = _left.Info;
        RightInfo.Text = _right.Info;
        LeftProblem.Text = NoteFor(_left);
        RightProblem.Text = NoteFor(_right);
        var pages = PageCount;
        PageBar.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageText.Text = $"Page {_page + 1} of {pages}";
        PrevPageButton.IsEnabled = _page > 0;
        NextPageButton.IsEnabled = _page < pages - 1;
    }

    /// <summary>Text shown in an empty pane: why the file can't be shown, or that a shorter PDF has no such page.</summary>
    private string NoteFor(Side side) =>
        side.Problem ?? (side.Pdf is not null && _page >= side.PageCount
            ? $"No page {_page + 1} here — this PDF has {side.PageCount} page{(side.PageCount == 1 ? "" : "s")}"
            : "");

    // ===================== Text and code =====================

    /// <summary>Text mode: the zoom/size/background tools make no sense, the difference bar and line wrapping do.</summary>
    private void ShowTextMode()
    {
        PicturePanes.Visibility = Visibility.Collapsed;
        TextPanes.Visibility = Visibility.Visible;
        PictureTools.Visibility = BackgroundButton.Visibility = ZoomText.Visibility = PictureHint.Visibility = Visibility.Collapsed;
        WrapToggle.Visibility = DiffBar.Visibility = Visibility.Visible;
        DiffText.Text = "Comparing…";
    }

    private async Task ShowDiffAsync()
    {
        ShowNames();
        LeftInfo.Text = _left.Info;
        RightInfo.Text = _right.Info;
        if (_left.Problem is not null || _right.Problem is not null)
        {
            DiffList.ItemsSource = null;
            TextProblem.Text = string.Join("\n", new[] { _left.Problem, _right.Problem }.Where(p => p is not null));
            _diffStarts = [];
            UpdateDiffText();
            return;
        }
        var (left, right) = (_left.Text!.Text, _right.Text!.Text);
        var rows = await Task.Run(() => TextDiff.Compare(left, right).Select(r => new DiffRowView(r)).ToList());
        TextProblem.Text = rows.Count == 0 ? "Both files are empty." : "";
        DiffList.ItemsSource = rows;
        var starts = new List<int>();
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Kind != DiffKind.Same && (i == 0 || rows[i - 1].Kind == DiffKind.Same)) starts.Add(i);
        _diffStarts = starts;
        _diffIndex = -1;
        UpdateDiffText();
        DiffList.Focus();
        if (starts.Count > 0 && starts[0] > 3) GoToDiff(0); // straight to the first difference
    }

    private void UpdateDiffText()
    {
        var count = _diffStarts.Count;
        DiffText.Text = count == 0 ? "No differences"
            : _diffIndex < 0 ? $"{count} difference{(count == 1 ? "" : "s")}"
            : $"Difference {_diffIndex + 1} of {count}";
        PrevDiffButton.IsEnabled = count > 0 && _diffIndex > 0;
        NextDiffButton.IsEnabled = count > 0 && _diffIndex < count - 1;
    }

    /// <summary>Scrolls so the difference is near the top, with a few unchanged lines above it for context.</summary>
    private void GoToDiff(int index)
    {
        if (index < 0 || index >= _diffStarts.Count) return;
        _diffIndex = index;
        if (FindScrollViewer(DiffList) is { } scroller) scroller.ScrollToVerticalOffset(Math.Max(0, _diffStarts[index] - 3)); // rows, not pixels
        UpdateDiffText();
    }

    private void OnPrevDiff(object sender, RoutedEventArgs e) => GoToDiff(_diffIndex - 1);

    private void OnNextDiff(object sender, RoutedEventArgs e) => GoToDiff(_diffIndex + 1);

    private void OnWrap(object sender, RoutedEventArgs e) =>
        DiffList.Tag = WrapToggle.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    // ===================== Pages (both PDFs together) =====================

    private async Task GoToPageAsync(int page)
    {
        if (page < 0 || page >= PageCount || page == _page) return;
        _page = page;
        await RenderPageAsync(fit: false);
    }

    private async void OnPrevPage(object sender, RoutedEventArgs e) => await GoToPageAsync(_page - 1);

    private async void OnNextPage(object sender, RoutedEventArgs e) => await GoToPageAsync(_page + 1);

    // ===================== Layout =====================

    private void Layout()
    {
        Place(LeftImage, LeftPane, _left.Size);
        Place(RightImage, RightPane, _right.Size);
        ZoomText.Text = $"{_scale * 100:0}%";
    }

    /// <summary>Centres the image in its pane, then applies the shared zoom and pan.</summary>
    private void Place(Image image, FrameworkElement pane, (double W, double H) size)
    {
        if (size.W <= 0)
        {
            image.Width = image.Height = 0;
            return;
        }
        var scale = _scale * MatchFactor(size);
        image.Width = size.W * scale;
        image.Height = size.H * scale;
        Canvas.SetLeft(image, (pane.ActualWidth - image.Width) / 2 + _offset.X);
        Canvas.SetTop(image, (pane.ActualHeight - image.Height) / 2 + _offset.Y);
    }

    private bool MatchSizes => MatchToggle.IsChecked == true;

    /// <summary>With "Match size" the smaller picture is enlarged to the width of the larger one.</summary>
    private double MatchFactor((double W, double H) size)
    {
        if (!MatchSizes || size.W <= 0) return 1;
        var widest = Math.Max(_left.Size.W, _right.Size.W);
        return widest / size.W;
    }

    private void OnMatchSize(object sender, RoutedEventArgs e) => Fit();

    private void Fit()
    {
        if (LeftPane.ActualWidth <= 0) return;
        var scales = new List<double>();
        if (_left.Size.W > 0) scales.Add(Math.Min(LeftPane.ActualWidth / _left.Size.W, LeftPane.ActualHeight / _left.Size.H) / MatchFactor(_left.Size));
        if (_right.Size.W > 0) scales.Add(Math.Min(RightPane.ActualWidth / _right.Size.W, RightPane.ActualHeight / _right.Size.H) / MatchFactor(_right.Size));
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

    private async void OnSwap(object sender, RoutedEventArgs e)
    {
        (_left, _right) = (_right, _left);
        if (IsText)
        {
            await ShowDiffAsync();
            return;
        }
        ShowSides();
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

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (IsText)
        {
            // Arrows and Page Up/Down scroll the text as usual.
            switch (e.Key)
            {
                case Key.Escape: Close(); break;
                case Key.F8 when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): GoToDiff(_diffIndex - 1); break;
                case Key.F8 or Key.N: GoToDiff(_diffIndex + 1); break;
                case Key.P: GoToDiff(_diffIndex - 1); break;
                case Key.W: WrapToggle.IsChecked = WrapToggle.IsChecked != true; OnWrap(this, e); break;
                case Key.S: OnSwap(this, e); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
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
            case Key.PageDown or Key.Right or Key.Down: e.Handled = true; await GoToPageAsync(_page + 1); return;
            case Key.PageUp or Key.Left or Key.Up: e.Handled = true; await GoToPageAsync(_page - 1); return;
            case Key.Home: e.Handled = true; await GoToPageAsync(0); return;
            case Key.End: e.Handled = true; await GoToPageAsync(PageCount - 1); return;
            default: return;
        }
        e.Handled = true;
    }
}
