using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LimboFiles.App.Services;
using LimboFiles.Core.Images;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Util;
using WpfAnimatedGif;

namespace LimboFiles.App;

/// <summary>One file the viewer can show. A real file path is preferred; otherwise the bytes are read (e.g. from an archive).</summary>
/// <param name="OpenInApp">Opens a working copy in the default app (also for files inside archives); null = only real files can be opened.</param>
/// <param name="Photo">Where the file lives, for photo editing (null = no Edit button).</param>
public sealed record ViewerSource(string Name, string Caption, string Extension, Func<string?> FilePath, Func<byte[]?> ReadBytes, Action? OpenInApp = null,
    PhotoOrigin? Photo = null);

/// <param name="SavePhoto">Stores an edited photo (a copy, or in place of the original); null = editing is off.</param>
public sealed record ViewerOptions(ViewerBackground Background, Action<ViewerBackground> SaveBackground, Action<string, string> OpenExternally,
    Func<PhotoSaveRequest, Task<PhotoSaveResult>>? SavePhoto = null);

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
        Closing += (_, e) =>
        {
            if (_saving || (_editing && !_edit.IsEmpty && !ConfirmDiscard())) e.Cancel = true;
        };
        Closed += (_, _) => ResetContent();
    }

    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    // ===================== Loading =====================

    private async Task ShowAsync(int index)
    {
        if (_sources.Count == 0 || _saving) return;
        if (_editing)
        {
            if (!_edit.IsEmpty && !ConfirmDiscard()) return;
            EndEdit(restore: false);
        }
        EditButton.Visibility = Visibility.Collapsed;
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
        EditButton.Visibility = CanEdit ? Visibility.Visible : Visibility.Collapsed;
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
        UpdateCropOverlay();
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
        if (_kind != ViewerKind.Raster || _rasterInfo is not { } info || _upgrading || _editing) return;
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
        if (version != _version || image is null || _editing)
        {
            _upgrading = false;
            return;
        }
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
        if (_editing && HitCrop(e.GetPosition(Viewport)) is var handle and not CropHandle.None)
        {
            _cropDrag = handle;
            _cropStart = _edit.Crop;
            _cropDragStart = e.GetPosition(Viewport);
            Viewport.CaptureMouse();
            return;
        }
        _dragStart = e.GetPosition(Viewport);
        _dragOrigin = new Point(_translate.X, _translate.Y);
        Viewport.CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_editing && _cropDrag != CropHandle.None && e.LeftButton == MouseButtonState.Pressed)
        {
            DragCrop(e.GetPosition(Viewport));
            return;
        }
        if (_editing && _dragStart is null) Viewport.Cursor = CursorFor(HitCrop(e.GetPosition(Viewport)));
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(Viewport);
        _translate.X = _dragOrigin.X + (now.X - start.X);
        _translate.Y = _dragOrigin.Y + (now.Y - start.Y);
        _fitMode = false;
        UpdateCropOverlay();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _cropDrag = CropHandle.None;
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
        if (_editing && await HandleEditKeyAsync(e)) return;
        if (_kind == ViewerKind.Code && await HandleCodeKeyAsync(e)) return;
        if (e.Key == Key.E && CanEdit && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            StartEdit();
            return;
        }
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

    // ===================== Photo editing =====================
    // Rotate / flip / crop are kept as numbers (PhotoEdit) and shown on the screen-size picture; only saving
    // decodes the photo at full size and writes a file. The original is never changed unless "Replace original" is chosen.

    private bool _editing;
    private bool _saving;
    private PhotoEdit _edit = PhotoEdit.None;
    private BitmapSource? _editBase;
    private CropRatio _ratio = CropRatio.Free;
    private CropHandle _cropDrag;
    private NormRect _cropStart;
    private Point _cropDragStart;

    private bool CanEdit =>
        _kind == ViewerKind.Raster && _rasterInfo is not null && _options.SavePhoto is not null
        && _sources.Count > 0 && _sources[_index].Photo is not null && ContentImage.Source is BitmapSource;

    private void OnStartEdit(object sender, RoutedEventArgs e) => StartEdit();

    private void StartEdit()
    {
        if (_editing || !CanEdit || ContentImage.Source is not BitmapSource shown) return;
        var source = _sources[_index];
        var origin = source.Photo!;
        _editing = true;
        _editBase = shown;
        _edit = PhotoEdit.None;
        _ratio = CropRatio.Free;
        RatioFree.IsChecked = true;

        var writable = PhotoSaveRules.CanReplace(source.Extension);
        var canReplace = origin.CanReplace && writable;
        ReplaceButton.IsEnabled = canReplace;
        ReplaceButton.ToolTip = canReplace
            ? origin.DiskPath is not null
                ? "Overwrite the file on your PC with the edited photo (asks first; the current version goes to the Recycle Bin)"
                : "Overwrite the copy stored in LIMBOFILES with the edited photo (asks first)"
            : !origin.CanReplace
                ? "A photo inside a zip or a stored folder can't be replaced — save a copy instead"
                : $"Windows can't write .{source.Extension} files — save a copy (as PNG) instead";
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(ReplaceButton, true);
        var where = origin.DiskPath is not null ? "as a new file next to the original" : "as a new item in LIMBOFILES";
        SaveCopyButton.ToolTip = $"Save the edited photo {where}{(writable ? "" : " (as PNG)")}. The original stays as it is. (Enter)";

        EditButton.Visibility = Visibility.Collapsed;
        EditBar.Visibility = Visibility.Visible;
        CropLayer.Visibility = Visibility.Visible;
        RefreshEditView(refit: true);
    }

    /// <summary>Leaves edit mode; <paramref name="restore"/> puts the unedited picture back on screen.</summary>
    private void EndEdit(bool restore = true)
    {
        if (!_editing) return;
        _editing = false;
        _cropDrag = CropHandle.None;
        EditBar.Visibility = Visibility.Collapsed;
        CropLayer.Visibility = Visibility.Collapsed;
        CropLayer.Children.Clear();
        Viewport.Cursor = Cursors.SizeAll;
        if (restore && _editBase is not null && _rasterInfo is { } info)
        {
            ContentImage.Source = _editBase;
            _natural = new Size(info.Width / DpiScale, info.Height / DpiScale);
            Fit();
            EditButton.Visibility = Visibility.Visible;
        }
        _editBase = null;
        _edit = PhotoEdit.None;
    }

    private bool ConfirmDiscard() =>
        MessageBox.Show(this, "Your rotating, flipping or cropping hasn't been saved. Throw it away?", "Discard the edits?",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Shows the turned/mirrored picture (the crop is drawn as a frame on top, not cut yet).</summary>
    private void RefreshEditView(bool refit)
    {
        if (_editBase is null || _rasterInfo is not { } info) return;
        ContentImage.Source = PhotoEditor.Render(_editBase, _edit, crop: false);
        var (width, height) = _edit.RotatedSize(info.Width, info.Height);
        _natural = new Size(width / DpiScale, height / DpiScale);
        if (refit) Fit();
        else Apply();
        UpdateEditSize();
    }

    private void UpdateEditSize()
    {
        if (_rasterInfo is not { } info) return;
        var (width, height) = _edit.OutputSize(info.Width, info.Height);
        EditSizeText.Text = _edit.IsEmpty ? $"{width:N0} × {height:N0} px · drag the frame's edges to crop" : $"{width:N0} × {height:N0} px";
    }

    private void OnRotateLeft(object sender, RoutedEventArgs e) => ChangeEdit(_edit.RotateLeft(), refit: true);
    private void OnRotateRight(object sender, RoutedEventArgs e) => ChangeEdit(_edit.RotateRight(), refit: true);
    private void OnFlipHorizontal(object sender, RoutedEventArgs e) => ChangeEdit(_edit.FlipHorizontal(), refit: false);
    private void OnFlipVertical(object sender, RoutedEventArgs e) => ChangeEdit(_edit.FlipVertical(), refit: false);
    private void OnCancelEdit(object sender, RoutedEventArgs e) => EndEdit();

    private void OnResetEdit(object sender, RoutedEventArgs e)
    {
        RatioFree.IsChecked = true;
        ChangeEdit(PhotoEdit.None, refit: true);
    }

    private void ChangeEdit(PhotoEdit edit, bool refit)
    {
        if (!_editing) return;
        _edit = edit;
        RefreshEditView(refit);
    }

    private void OnRatioChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<CropRatio>(tag, out var ratio)) return;
        _ratio = ratio;
        if (!_editing) return;
        if (CropAspect() is { } aspect) _edit = _edit with { Crop = CropMath.FitRatio(_edit.Crop, aspect) };
        UpdateCropOverlay();
        UpdateEditSize();
    }

    /// <summary>The chosen crop ratio in 0…1 units of the turned picture; null = free.</summary>
    private double? CropAspect()
    {
        if (_rasterInfo is not { } info) return null;
        var (width, height) = _edit.RotatedSize(info.Width, info.Height);
        return CropMath.PixelAspect(_ratio, width, height) is { } aspect ? CropMath.NormAspect(aspect, width, height) : null;
    }

    private Rect ImageRect() => new(_translate.X, _translate.Y, _natural.Width * _zoom, _natural.Height * _zoom);

    private Rect CropRect(Rect image) =>
        new(image.X + _edit.Crop.X * image.Width, image.Y + _edit.Crop.Y * image.Height, _edit.Crop.Width * image.Width, _edit.Crop.Height * image.Height);

    private void DragCrop(Point now)
    {
        var image = ImageRect();
        if (image.Width <= 0 || image.Height <= 0) return;
        var crop = CropMath.Drag(_cropStart, _cropDrag, (now.X - _cropDragStart.X) / image.Width, (now.Y - _cropDragStart.Y) / image.Height, CropAspect());
        _edit = _edit with { Crop = crop };
        UpdateCropOverlay();
        UpdateEditSize();
    }

    /// <summary>Edges and corners within a few pixels resize; inside the frame moves it; elsewhere the picture pans.</summary>
    private CropHandle HitCrop(Point p)
    {
        if (!_editing) return CropHandle.None;
        var crop = CropRect(ImageRect());
        const double reach = 9;
        var inX = p.X >= crop.Left - reach && p.X <= crop.Right + reach;
        var inY = p.Y >= crop.Top - reach && p.Y <= crop.Bottom + reach;
        var handle = CropHandle.None;
        if (inY && Math.Abs(p.X - crop.Left) <= reach) handle |= CropHandle.Left;
        else if (inY && Math.Abs(p.X - crop.Right) <= reach) handle |= CropHandle.Right;
        if (inX && Math.Abs(p.Y - crop.Top) <= reach) handle |= CropHandle.Top;
        else if (inX && Math.Abs(p.Y - crop.Bottom) <= reach) handle |= CropHandle.Bottom;
        if (handle == CropHandle.None && crop.Contains(p)) handle = CropHandle.Move;
        return handle;
    }

    private static Cursor CursorFor(CropHandle handle) => handle switch
    {
        (CropHandle.Left | CropHandle.Top) or (CropHandle.Right | CropHandle.Bottom) => Cursors.SizeNWSE,
        (CropHandle.Right | CropHandle.Top) or (CropHandle.Left | CropHandle.Bottom) => Cursors.SizeNESW,
        CropHandle.Left or CropHandle.Right => Cursors.SizeWE,
        CropHandle.Top or CropHandle.Bottom => Cursors.SizeNS,
        CropHandle.Move => Cursors.Hand,
        _ => Cursors.SizeAll,
    };

    /// <summary>Darkens what will be cut off and draws the frame, thirds and eight handles.</summary>
    private void UpdateCropOverlay()
    {
        if (!_editing)
        {
            if (CropLayer.Children.Count > 0) CropLayer.Children.Clear();
            return;
        }
        CropLayer.Children.Clear();
        var image = ImageRect();
        var crop = CropRect(image);
        var shade = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
        CropLayer.Children.Add(new System.Windows.Shapes.Path
        {
            Fill = shade,
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(image), new RectangleGeometry(crop)),
        });
        var thirds = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
        for (var i = 1; i <= 2; i++)
        {
            var x = crop.X + crop.Width * i / 3;
            var y = crop.Y + crop.Height * i / 3;
            CropLayer.Children.Add(new System.Windows.Shapes.Line { X1 = x, X2 = x, Y1 = crop.Top, Y2 = crop.Bottom, Stroke = thirds, StrokeThickness = 1 });
            CropLayer.Children.Add(new System.Windows.Shapes.Line { X1 = crop.Left, X2 = crop.Right, Y1 = y, Y2 = y, Stroke = thirds, StrokeThickness = 1 });
        }
        var frame = new System.Windows.Shapes.Rectangle { Width = crop.Width, Height = crop.Height, Stroke = Brushes.White, StrokeThickness = 1.5 };
        System.Windows.Controls.Canvas.SetLeft(frame, crop.X);
        System.Windows.Controls.Canvas.SetTop(frame, crop.Y);
        CropLayer.Children.Add(frame);
        const double size = 11;
        foreach (var (hx, hy) in new[]
                 {
                     (crop.Left, crop.Top), (crop.X + crop.Width / 2, crop.Top), (crop.Right, crop.Top),
                     (crop.Left, crop.Y + crop.Height / 2), (crop.Right, crop.Y + crop.Height / 2),
                     (crop.Left, crop.Bottom), (crop.X + crop.Width / 2, crop.Bottom), (crop.Right, crop.Bottom),
                 })
        {
            var dot = new System.Windows.Shapes.Rectangle
            {
                Width = size, Height = size, RadiusX = 2, RadiusY = 2, Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromArgb(200, 20, 20, 22)), StrokeThickness = 1,
            };
            System.Windows.Controls.Canvas.SetLeft(dot, hx - size / 2);
            System.Windows.Controls.Canvas.SetTop(dot, hy - size / 2);
            CropLayer.Children.Add(dot);
        }
    }

    private async Task<bool> HandleEditKeyAsync(KeyEventArgs e)
    {
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Escape when WindowStyle != WindowStyle.None:
                EndEdit();
                break;
            case Key.R:
                ChangeEdit(shift ? _edit.RotateLeft() : _edit.RotateRight(), refit: true);
                break;
            case Key.H:
                ChangeEdit(_edit.FlipHorizontal(), refit: false);
                break;
            case Key.V:
                ChangeEdit(_edit.FlipVertical(), refit: false);
                break;
            case Key.Enter:
                await SaveEditAsync(replace: false);
                break;
            case Key.Left or Key.Right or Key.Space or Key.PageUp or Key.PageDown or Key.E:
                break; // no stepping to another file or closing while editing
            default:
                return false;
        }
        e.Handled = true;
        return true;
    }

    private async void OnSaveCopy(object sender, RoutedEventArgs e) => await SaveEditAsync(replace: false);

    private async void OnReplaceOriginal(object sender, RoutedEventArgs e)
    {
        if (!_editing || _saving) return;
        var source = _sources[_index];
        var origin = source.Photo!;
        if (_edit.IsEmpty)
        {
            UpdateEditSize();
            EditSizeText.Text = "Nothing changed yet — rotate, flip or crop first";
            return;
        }
        var message = origin.DiskPath is not null
            ? $"“{source.Name}” on your PC will be overwritten with the edited photo.\n\n" +
              (LimboFiles.Core.Locations.LocationRegistry.IsNetworkPath(origin.DiskPath)
                  ? "It is on a network drive: there is no Recycle Bin there, so the current version can't be brought back."
                  : "The current version goes to the Recycle Bin, so you can get it back from there.")
            : $"The copy of “{source.Name}” stored in LIMBOFILES will be overwritten with the edited photo. This can't be undone.\n\n" +
              "Its name, star and groups stay. Files elsewhere on your PC aren't touched.";
        var choice = new ChoiceWindow("Replace the original?", message,
        [
            new Choice("Save as a copy instead", "Keep the original as it is and save the edited photo as a new file."),
            new Choice("Replace the original", "Overwrite it with the edited photo."),
        ]) { Owner = this };
        if (choice.ShowDialog() != true || choice.Selected is not { } selected) return;
        await SaveEditAsync(replace: selected == 1);
    }

    /// <summary>Decodes the photo at full size, applies the edits, writes a temporary file and lets LIMBOFILES store it.</summary>
    private async Task SaveEditAsync(bool replace)
    {
        if (!_editing || _saving || _options.SavePhoto is not { } save || _rasterInfo is not { } info) return;
        if (_edit.IsEmpty)
        {
            EditSizeText.Text = "Nothing changed yet — rotate, flip or crop first";
            return;
        }
        var source = _sources[_index];
        var extension = PhotoSaveRules.SaveExtension(source.Extension);
        var edit = _edit;
        var index = _index;
        _saving = true;
        EditBar.IsEnabled = false;
        StatusText.Text = "Saving…";
        StatusText.Visibility = Visibility.Visible;
        string? folder = null;
        PhotoSaveResult? result = null;
        try
        {
            folder = PhotoEditor.NewTempFolder();
            var file = Path.Combine(folder, "edited." + extension);
            var path = source.FilePath();
            var longSide = Math.Max(info.Width, info.Height);
            await Task.Run(() =>
            {
                var full = (path is not null ? ImageService.Load(path, longSide)
                               : source.ReadBytes() is { } bytes ? ImageService.Load(bytes, longSide) : null)
                           ?? throw new InvalidDataException("The photo couldn't be read again at full size.");
                PhotoEditor.Save(PhotoEditor.Render(full, edit), extension, file);
            });
            result = await save(new PhotoSaveRequest(source.Photo!, source.Name, file, extension, replace));
        }
        catch (Exception ex)
        {
            result = new PhotoSaveResult(false, $"The edited photo couldn't be saved: {ex.Message}");
        }
        finally
        {
            PhotoEditor.RemoveTempFolder(folder);
            _saving = false;
            EditBar.IsEnabled = true;
            StatusText.Visibility = Visibility.Collapsed;
        }

        if (!result.Saved)
        {
            MessageBox.Show(this, result.Message, "Couldn't save the photo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        EndEdit(restore: !replace);
        if (replace) await ShowAsync(index); // shows the new version
        CaptionText.Text = "✓ " + result.Message;
    }

    // ===================== Compare with… =====================

    private void OnCompareWith(object sender, RoutedEventArgs e)
    {
        if (_sources.Count == 0) return;
        var current = _sources[_index];
        var others = _sources.Where((s, i) => i != _index && CompareWindow.CanCompare(current.Extension, s.Extension))
            .Select(s => new CompareMenu.Choice(s.Name, () => _ = CompareWithAsync(current, s))).ToList();
        CompareMenu.Show((FrameworkElement)sender, null, current.Name, others,
            extension => CompareWindow.CanCompare(current.Extension, extension),
            path => _ = CompareWithAsync(current, null, path));
    }

    /// <summary>Opens the compare window: the current file on the left, the chosen one (from the list or the PC) on the right.</summary>
    private async Task CompareWithAsync(ViewerSource current, ViewerSource? other, string? pcFile = null)
    {
        var left = await CompareFiles.CreateAsync(current.Name, current.FilePath, current.ReadBytes);
        CompareSource? right = other is not null
            ? await CompareFiles.CreateAsync(other.Name, other.FilePath, other.ReadBytes)
            : pcFile is not null && File.Exists(pcFile) ? new CompareSource(Path.GetFileName(pcFile), pcFile, new FileInfo(pcFile).Length) : null;
        if (left is null || right is null)
        {
            CompareFiles.Remove(left?.TempFolder);
            CompareFiles.Remove(right?.TempFolder);
            MessageBox.Show(this, $"“{(left is null ? current.Name : other?.Name ?? Path.GetFileName(pcFile))}” couldn't be read for comparing (too large or unreadable).",
                "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var window = new CompareWindow(left, right) { Owner = Owner };
        window.Show();
        window.Activate();
    }
}