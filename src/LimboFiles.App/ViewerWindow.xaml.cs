using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LimboFiles.App.Services;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Util;
using WpfAnimatedGif;

namespace LimboFiles.App;

/// <summary>One file the viewer can show. A real file path is preferred; otherwise the bytes are read (e.g. from an archive).</summary>
/// <param name="OpenInApp">Opens a working copy in the default app (also for files inside archives); null = only real files can be opened.</param>
public sealed record ViewerSource(string Name, string Caption, string Extension, Func<string?> FilePath, Func<byte[]?> ReadBytes, Action? OpenInApp = null);

public sealed record ViewerOptions(ViewerBackground Background, Action<ViewerBackground> SaveBackground, Action<string, string> OpenExternally);

/// <summary>
/// Built-in viewer for images (incl. animated GIF), SVG, PDF/AI and code/text files. Read-only: nothing is ever written back.
/// Code: find (Ctrl+F, F3), wrap lines (W), copy all; ← → still step through the files.
/// Zoom: wheel / + / −, pan: drag, fit: 0, actual size: 1, previous/next: ← →, pages: PgUp/PgDn,
/// background: B, fullscreen: F11, close: Esc.
/// </summary>
public partial class ViewerWindow : Window
{
    private const double MinZoom = 0.02;
    private const double MaxZoom = 64;
    private const long MaxGifBytes = 64L * 1024 * 1024;
    private const long MaxFullDecodePixels = 64_000_000;

    private readonly IReadOnlyList<ViewerSource> _sources;
    private readonly ViewerOptions _options;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _translate = new();
    private readonly DispatcherTimer _pdfRender;

    private int _index;
    private int _version;
    private ViewerKind _kind;
    private Size _natural;
    private double _zoom = 1;
    private bool _fitMode = true;
    private ViewerBackground _background;

    // Raster: decoded at screen size first, sharper decode on zoom.
    private ImageService.ImageInfo? _rasterInfo;
    private int _decodedLongSide;
    private bool _upgrading;

    // PDF / AI
    private VectorService.PdfHandle? _pdf;
    private int _page;
    private int _renderedPdfWidth;

    // Panning
    private Point? _dragStart;
    private Point _dragOrigin;

    // Code view: remembered for this run of LIMBOFILES
    private static bool s_wrapLines;
    private bool _syncingList;
    private readonly DispatcherTimer _copiedReset;

    // Fullscreen
    private WindowState _restoreState;
    private WindowStyle _restoreStyle;

    public ViewerWindow(IReadOnlyList<ViewerSource> sources, int index, ViewerOptions options)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _sources = sources;
        _index = Math.Clamp(index, 0, Math.Max(0, sources.Count - 1));
        _options = options;
        _background = options.Background;
        ContentImage.RenderTransform = new TransformGroup { Children = { _scale, _translate } };
        _pdfRender = new DispatcherTimer(TimeSpan.FromMilliseconds(220), DispatcherPriority.Background, async (_, _) => await RerenderPdfAsync(), Dispatcher);
        _pdfRender.Stop();
        ApplyBackground();
        FileList.ItemsSource = sources.Select(s => s.Name).ToList();
        CodeBox.WordWrap = s_wrapLines;
        UpdateWrapButton();
        CodeBox.MatchesChanged += (_, _) => UpdateMatchText();
        _copiedReset = new DispatcherTimer(TimeSpan.FromSeconds(1.6), DispatcherPriority.Background, (_, _) =>
        {
            _copiedReset!.Stop();
            CopyAllButton.Content = "Copy all";
        }, Dispatcher);
        _copiedReset.Stop();
        Loaded += async (_, _) => await ShowAsync(_index);
        Closed += (_, _) => ResetContent();
    }

    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    // ===================== Loading =====================

    private async Task ShowAsync(int index)
    {
        if (_sources.Count == 0) return;
        _index = (index % _sources.Count + _sources.Count) % _sources.Count;
        var version = ++_version;
        var source = _sources[_index];

        ResetContent();
        Title = source.Name;
        NameText.Text = source.Name;
        CaptionText.Text = source.Caption;
        CounterText.Text = $"{_index + 1} / {_sources.Count}";
        StatusText.Text = "Loading…";
        StatusText.Visibility = Visibility.Visible;
        MessagePanel.Visibility = Visibility.Collapsed;
        PagePanel.Visibility = Visibility.Collapsed;
        _kind = ViewerFormats.KindOf(source.Extension);
        SetCodeMode(_kind == ViewerKind.Code);
        _syncingList = true;
        FileList.SelectedIndex = _index;
        FileList.ScrollIntoView(FileList.SelectedItem);
        _syncingList = false;

        try
        {
            switch (_kind)
            {
                case ViewerKind.Raster:
                    await LoadRasterAsync(source, version);
                    break;
                case ViewerKind.AnimatedGif:
                    await LoadGifAsync(source, version);
                    break;
                case ViewerKind.Svg:
                    await LoadSvgAsync(source, version);
                    break;
                case ViewerKind.Pdf:
                    await LoadPdfAsync(source, version);
                    break;
                case ViewerKind.Code:
                    await LoadCodeAsync(source, version);
                    if (version == _version) StatusText.Visibility = Visibility.Collapsed;
                    return;
                case ViewerKind.Eps:
                    ShowMessage("EPS files can't be previewed inside LIMBOFILES: rendering them reliably needs Ghostscript, " +
                                "whose licence doesn't fit this app. Open it in Illustrator, Inkscape or another vector editor.", source);
                    return;
                default:
                    ShowMessage("LIMBOFILES has no built-in viewer for this type of file.", source);
                    return;
            }
        }
        catch (Exception ex)
        {
            if (version == _version) ShowMessage(ex is InvalidDataException ? ex.Message : $"This file can't be previewed: {ex.Message}", source);
            return;
        }

        if (version != _version) return;
        StatusText.Visibility = Visibility.Collapsed;
        Fit();
    }

    private async Task LoadRasterAsync(ViewerSource source, int version)
    {
        var path = source.FilePath();
        var bytes = path is null ? await Task.Run(source.ReadBytes) : null;
        var info = await Task.Run(() => path is not null ? ImageService.ReadInfo(path) : bytes is not null ? ImageService.ReadInfo(bytes) : null)
                   ?? throw new InvalidDataException("This image can't be decoded.");
        var screen = (int)Math.Clamp(Math.Max(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight) * DpiScale, 1024, 3840);
        var image = await Task.Run(() => path is not null ? ImageService.Load(path, screen) : ImageService.Load(bytes!, screen))
                    ?? throw new InvalidDataException("This image can't be decoded.");
        if (version != _version) return;

        _rasterInfo = info;
        _decodedLongSide = Math.Max(image.PixelWidth, image.PixelHeight);
        _natural = new Size(info.Width / DpiScale, info.Height / DpiScale); // 100% = one image pixel per screen pixel
        ContentImage.Source = image;
        CaptionText.Text = $"{_sources[_index].Caption} · {info.Width:N0} × {info.Height:N0} px";
    }

    private async Task LoadCodeAsync(ViewerSource source, int version)
    {
        var path = source.FilePath();
        var code = await Task.Run(() => path is not null
            ? CodePreview.FromFile(path, source.Extension)
            : source.ReadBytes() is { } bytes ? CodePreview.FromBytes(bytes, source.Extension) : null)
            ?? throw new InvalidDataException("This file couldn't be read.");
        if (code.IsBinary) throw new InvalidDataException("This file isn't text, so it can't be shown as code. Open it in an app instead.");
        if (version != _version) return;
        CodeBox.Code = code;
        CodeBox.SearchText = FindBox.Text;
        CaptionText.Text = $"{source.Caption} · {code.Header} · read-only";
        OpenInAppButton.Visibility = source.OpenInApp is not null || path is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Code files swap the zoomable image area and its tools for the code view and find/wrap/copy.</summary>
    private void SetCodeMode(bool code)
    {
        CodePanel.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        Viewport.Visibility = code ? Visibility.Collapsed : Visibility.Visible;
        CodeTools.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        ImageTools.Visibility = code ? Visibility.Collapsed : Visibility.Visible;
        if (!code) CodeBox.Code = null;
    }

    private void UpdateMatchText()
    {
        FindPlaceholder.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        MatchText.Text = FindBox.Text.Length == 0 ? ""
            : CodeBox.MatchCount == 0 ? "No matches"
            : CodeBox.CurrentMatch > 0 ? $"{CodeBox.CurrentMatch} of {CodeBox.MatchCount}"
            : CodeBox.MatchCount == 1 ? "1 match" : $"{CodeBox.MatchCount} matches";
    }

    private void UpdateWrapButton()
    {
        WrapButton.Background = s_wrapLines ? (Brush)FindResource("Limbo.AccentTint") : (Brush)FindResource("Limbo.Card");
        WrapButton.BorderBrush = s_wrapLines ? (Brush)FindResource("Limbo.Accent") : (Brush)FindResource("Limbo.Border");
    }

    private void OnFindTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        CodeBox.SearchText = FindBox.Text;
        UpdateMatchText();
    }

    private void OnFindNext(object sender, RoutedEventArgs e) => CodeBox.FindNext();
    private void OnFindPrevious(object sender, RoutedEventArgs e) => CodeBox.FindNext(backwards: true);

    private void OnToggleWrap(object sender, RoutedEventArgs e) => ToggleWrap();

    private void ToggleWrap()
    {
        s_wrapLines = !s_wrapLines;
        CodeBox.WordWrap = s_wrapLines;
        UpdateWrapButton();
    }

    private void OnCopyAll(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(CodeBox.Text.Length == 0 ? " " : CodeBox.Text);
            CopyAllButton.Content = "Copied ✓";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            CopyAllButton.Content = "Clipboard busy";
        }
        _copiedReset.Stop();
        _copiedReset.Start();
    }

    private void OnOpenInApp(object sender, RoutedEventArgs e)
    {
        var source = _sources[_index];
        if (source.OpenInApp is { } open) open();
        else if (source.FilePath() is { } path) _options.OpenExternally(source.Name, path);
    }

    private async void OnFileListSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingList || FileList.SelectedIndex < 0 || FileList.SelectedIndex == _index) return;
        await ShowAsync(FileList.SelectedIndex);
    }

    /// <summary>
    /// Keys while a code file is shown. Typing in the find box and the editor's own keys (arrows with Shift/Ctrl,
    /// Page Up/Down, Ctrl+C, Ctrl+A…) keep working; returns false when the image-viewer keys should run instead.
    /// </summary>
    private async Task<bool> HandleCodeKeyAsync(KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var inFind = FindBox.IsKeyboardFocusWithin;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.F when mods == ModifierKeys.Control:
                FindBox.Focus();
                FindBox.SelectAll();
                return true;
            case Key.F3:
                CodeBox.FindNext(backwards: mods.HasFlag(ModifierKeys.Shift));
                return true;
            case Key.Enter when inFind:
                CodeBox.FindNext(backwards: mods.HasFlag(ModifierKeys.Shift));
                return true;
            case Key.Escape when inFind && FindBox.Text.Length > 0:
                FindBox.Clear();
                return true;
            case Key.Escape when inFind:
                CodeBox.Editor.Focus();
                return true;
            case Key.Escape when WindowStyle != WindowStyle.None:
                Close();
                return true;
            case Key.Space when !inFind:
                Close();
                return true;
            case Key.W when !inFind && mods == ModifierKeys.None:
                ToggleWrap();
                return true;
            case Key.Left when !inFind && mods == ModifierKeys.None:
                await ShowAsync(_index - 1);
                return true;
            case Key.Right when !inFind && mods == ModifierKeys.None:
                await ShowAsync(_index + 1);
                return true;
            case Key.F11 or Key.Escape:
                return false; // fullscreen handling below
            default:
                e.Handled = false; // typing, caret keys, Ctrl+C / Ctrl+A in the code
                return true;
        }
    }

    private async Task LoadGifAsync(ViewerSource source, int version)
    {
        var path = source.FilePath();
        var bytes = await Task.Run(() =>
        {
            if (path is null) return source.ReadBytes();
            return new FileInfo(path).Length > MaxGifBytes ? null : File.ReadAllBytes(path);
        }) ?? throw new InvalidDataException("This GIF is too large to preview.");
        if (version != _version) return;

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(bytes, writable: false);
        image.EndInit();
        _natural = new Size(image.PixelWidth / DpiScale, image.PixelHeight / DpiScale);
        ImageBehavior.SetAnimatedSource(ContentImage, image);
        ImageBehavior.SetRepeatBehavior(ContentImage, System.Windows.Media.Animation.RepeatBehavior.Forever);
        CaptionText.Text = $"{_sources[_index].Caption} · {image.PixelWidth:N0} × {image.PixelHeight:N0} px · animated";
    }

    private async Task LoadSvgAsync(ViewerSource source, int version)
    {
        var path = source.FilePath();
        var svg = await Task.Run(() => path is not null
            ? VectorService.LoadSvg(() => File.OpenRead(path))
            : VectorService.LoadSvg(() => new MemoryStream(source.ReadBytes() ?? throw new InvalidDataException("This SVG couldn't be read."))));
        if (version != _version) return;

        _natural = svg.Size;
        ContentImage.Source = svg.Image; // vector: stays sharp at every zoom level
        CaptionText.Text = $"{_sources[_index].Caption} · vector, {svg.Size.Width:N0} × {svg.Size.Height:N0}" +
                           (svg.RemovedUnsafeParts > 0 ? $" · {svg.RemovedUnsafeParts} unsafe part(s) removed" : "");
    }

    private async Task LoadPdfAsync(ViewerSource source, int version)
    {
        var path = source.FilePath();
        var pdf = await VectorService.OpenPdfAsync(path, path is null ? source.ReadBytes : null);
        if (version != _version)
        {
            pdf.Dispose();
            return;
        }
        _pdf = pdf;
        _page = 0;
        PagePanel.Visibility = pdf.PageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        await ShowPdfPageAsync(version);
    }

    private async Task ShowPdfPageAsync(int version)
    {
        if (_pdf is null) return;
        _natural = _pdf.PageSize(_page);
        PageText.Text = $"Page {_page + 1} / {_pdf.PageCount}";
        var fit = FitZoom();
        var width = (int)Math.Min(8000, _natural.Width * fit * DpiScale);
        var bitmap = await _pdf.RenderPageAsync(_page, width);
        if (version != _version) return;
        _renderedPdfWidth = bitmap.PixelWidth;
        ContentImage.Source = bitmap;
        CaptionText.Text = $"{_sources[_index].Caption} · {_pdf.PageCount:N0} page{(_pdf.PageCount == 1 ? "" : "s")}";
        Fit();
    }

    private void ShowMessage(string message, ViewerSource source)
    {
        StatusText.Visibility = Visibility.Collapsed;
        MessageText.Text = message;
        OpenButton.Visibility = source.FilePath() is not null ? Visibility.Visible : Visibility.Collapsed;
        MessagePanel.Visibility = Visibility.Visible;
        ZoomText.Text = "";
    }

    private void ResetContent()
    {
        _pdfRender.Stop();
        _pdf?.Dispose();
        _pdf = null;
        _rasterInfo = null;
        _upgrading = false;
        ImageBehavior.SetAnimatedSource(ContentImage, null);
        ContentImage.Source = null;
    }

    // ===================== Zoom & pan =====================

    private double FitZoom()
    {
        var width = Math.Max(1, Viewport.ActualWidth - 32);
        var height = Math.Max(1, Viewport.ActualHeight - 32);
        if (_natural.Width <= 0 || _natural.Height <= 0) return 1;
        var fit = Math.Min(width / _natural.Width, height / _natural.Height);
        // Photos are never blown up beyond 100% when fitting; vectors and pages may grow.
        return _kind is ViewerKind.Raster or ViewerKind.AnimatedGif ? Math.Min(fit, 1) : fit;
    }

    private void Fit()
    {
        _zoom = FitZoom();
        _fitMode = true;
        Center();
    }

    private void ActualSize()
    {
        _zoom = 1;
        _fitMode = false;
        Center();
    }

    private void Center()
    {
        _translate.X = (Viewport.ActualWidth - _natural.Width * _zoom) / 2;
        _translate.Y = (Viewport.ActualHeight - _natural.Height * _zoom) / 2;
        Apply();
    }

    private void ZoomAt(double factor, Point anchor)
    {
        if (ContentImage.Source is null) return;
        var target = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        _translate.X = anchor.X - (anchor.X - _translate.X) * target / _zoom;
        _translate.Y = anchor.Y - (anchor.Y - _translate.Y) * target / _zoom;
        _zoom = target;
        _fitMode = false;
        Apply();
    }

    private void Apply()
    {
        ContentImage.Width = _natural.Width;
        ContentImage.Height = _natural.Height;
        _scale.ScaleX = _scale.ScaleY = _zoom;
        ZoomText.Text = ContentImage.Source is null ? "" : $"{_zoom * 100:0}%";
        _ = UpgradeRasterIfNeededAsync();
        if (_kind == ViewerKind.Pdf)
        {
            _pdfRender.Stop();
            _pdfRender.Start();
        }
    }

    private Point ViewportCenter => new(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);

    /// <summary>When zoomed in past the decoded resolution, decode the photo again at (up to) full resolution.</summary>
    private async Task UpgradeRasterIfNeededAsync()
    {
        if (_kind != ViewerKind.Raster || _rasterInfo is not { } info || _upgrading) return;
        var shownLongSide = Math.Max(_natural.Width, _natural.Height) * _zoom * DpiScale;
        var fullLongSide = Math.Max(info.Width, info.Height);
        if (shownLongSide <= _decodedLongSide * 1.1 || _decodedLongSide >= fullLongSide) return;

        _upgrading = true;
        var version = _version;
        var source = _sources[_index];
        var pixels = (double)info.Width * info.Height;
        var target = pixels > MaxFullDecodePixels ? (int)(fullLongSide * Math.Sqrt(MaxFullDecodePixels / pixels)) : fullLongSide;
        var path = source.FilePath();
        var image = await Task.Run(() => path is not null
            ? ImageService.Load(path, target)
            : source.ReadBytes() is { } data ? ImageService.Load(data, target) : null);
        if (version != _version || image is null) return;
        _decodedLongSide = Math.Max(image.PixelWidth, image.PixelHeight);
        ContentImage.Source = image;
        _upgrading = false;
    }

    private async Task RerenderPdfAsync()
    {
        _pdfRender.Stop();
        if (_pdf is null) return;
        var needed = (int)Math.Min(8000, _natural.Width * _zoom * DpiScale);
        if (Math.Abs(needed - _renderedPdfWidth) < _renderedPdfWidth * 0.15 && needed <= _renderedPdfWidth) return;
        var version = _version;
        var page = _page;
        var bitmap = await _pdf.RenderPageAsync(page, needed);
        if (version != _version || page != _page) return;
        _renderedPdfWidth = bitmap.PixelWidth;
        ContentImage.Source = bitmap;
    }

    // ===================== Mouse =====================

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt(e.Delta > 0 ? 1.15 : 1 / 1.15, e.GetPosition(Viewport));
        e.Handled = true;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (_fitMode) ActualSize();
            else Fit();
            return;
        }
        _dragStart = e.GetPosition(Viewport);
        _dragOrigin = new Point(_translate.X, _translate.Y);
        Viewport.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(Viewport);
        _translate.X = _dragOrigin.X + (now.X - start.X);
        _translate.Y = _dragOrigin.Y + (now.Y - start.Y);
        _fitMode = false;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        Viewport.ReleaseMouseCapture();
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitMode) Fit();
    }

    // ===================== Buttons & keys =====================

    private async void OnPrevious(object sender, RoutedEventArgs e) => await ShowAsync(_index - 1);
    private async void OnNext(object sender, RoutedEventArgs e) => await ShowAsync(_index + 1);
    private async void OnPreviousPage(object sender, RoutedEventArgs e) => await ChangePageAsync(-1);
    private async void OnNextPage(object sender, RoutedEventArgs e) => await ChangePageAsync(1);
    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomAt(1.25, ViewportCenter);
    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomAt(1 / 1.25, ViewportCenter);
    private void OnFit(object sender, RoutedEventArgs e) => Fit();
    private void OnActualSize(object sender, RoutedEventArgs e) => ActualSize();
    private void OnCycleBackground(object sender, RoutedEventArgs e) => CycleBackground();
    private void OnToggleFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void OnOpenExternally(object sender, RoutedEventArgs e)
    {
        var source = _sources[_index];
        if (source.FilePath() is { } path) _options.OpenExternally(source.Name, path);
    }

    private async Task ChangePageAsync(int delta)
    {
        if (_pdf is null) return;
        var page = Math.Clamp(_page + delta, 0, _pdf.PageCount - 1);
        if (page == _page) return;
        _page = page;
        await ShowPdfPageAsync(_version);
    }

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_kind == ViewerKind.Code && await HandleCodeKeyAsync(e)) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape when WindowStyle == WindowStyle.None:
            case Key.F11:
                ToggleFullscreen();
                break;
            case Key.Escape:
            case Key.Space:
                Close();
                break;
            case Key.Left:
                await ShowAsync(_index - 1);
                break;
            case Key.Right:
                await ShowAsync(_index + 1);
                break;
            case Key.PageUp:
                await ChangePageAsync(-1);
                break;
            case Key.PageDown:
                await ChangePageAsync(1);
                break;
            case Key.OemPlus or Key.Add:
                ZoomAt(1.25, ViewportCenter);
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomAt(1 / 1.25, ViewportCenter);
                break;
            case Key.D0 or Key.NumPad0 or Key.F:
                Fit();
                break;
            case Key.D1 or Key.NumPad1:
                ActualSize();
                break;
            case Key.B:
                CycleBackground();
                break;
            default:
                e.Handled = false;
                break;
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
            WindowState = WindowState.Normal; // re-maximise so the taskbar is covered too
            WindowState = WindowState.Maximized;
        }
    }

    private void CycleBackground()
    {
        _background = (ViewerBackground)(((int)_background + 1) % Enum.GetValues<ViewerBackground>().Length);
        ApplyBackground();
        _options.SaveBackground(_background);
    }

    private void ApplyBackground()
    {
        Viewport.Background = _background switch
        {
            ViewerBackground.Dark => (Brush)FindResource("Limbo.Bg"),
            ViewerBackground.Slate => (Brush)FindResource("Limbo.Border"),
            ViewerBackground.Light => (Brush)FindResource("Limbo.Text"),
            _ => CheckerBrush(),
        };
    }

    /// <summary>Transparency checkerboard in two brand tones.</summary>
    private Brush CheckerBrush()
    {
        var light = (Brush)FindResource("Limbo.Border");
        var dark = (Brush)FindResource("Limbo.Card");
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(light, null, new GeometryGroup
        {
            Children = { new RectangleGeometry(new Rect(0, 0, 8, 8)), new RectangleGeometry(new Rect(8, 8, 8, 8)) },
        }));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 16, 16),
            ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }
}
