using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LimboFiles.App.Services;
using LimboFiles.Core;
using LimboFiles.Core.Archives;
using LimboFiles.Core.Images;
using LimboFiles.Core.Linked;
using LimboFiles.Core.Locations;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;
using LimboFiles.Core.Services;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Workspace;
using LimboFiles.Core.Util;

namespace LimboFiles.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly LimboVault _vault;
    private readonly IDialogs _dialogs;
    private readonly ILimboLog _log;
    private readonly ThumbnailCache _thumbnails;
    private readonly ModelThumbnails _models;
    private CancellationTokenSource? _importCts;
    private int _detailsVersion;

    public MainViewModel(LimboVault vault, IDialogs dialogs, ILimboLog log)
    {
        _vault = vault;
        _dialogs = dialogs;
        _log = log;
        Settings = vault.Settings.Load();
        _models = new ModelThumbnails(vault.Paths, log, () => Settings.BlendPreviewsWithBlender, WebViewFolder);
        _models.Changed += key => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnModelThumbnailChanged(key));
        _thumbnails = new ThumbnailCache(vault, log, _models);
        _isListView = Settings.IsListView;

        Categories =
        [
            new CategoryViewModel(null, "All Items", Glyphs.All),
            new CategoryViewModel(FileCategory.Image, "Images", Glyphs.Image),
            new CategoryViewModel(FileCategory.Archive, "Archives", Glyphs.Archive),
            new CategoryViewModel(FileCategory.Document, "Documents", Glyphs.Document),
            new CategoryViewModel(FileCategory.Code, "Code", Glyphs.Code),
            new CategoryViewModel(FileCategory.Video, "Videos", Glyphs.Video),
            new CategoryViewModel(FileCategory.Model3D, "3D Models", Glyphs.Model3D),
            new CategoryViewModel(FileCategory.Vector, "Vectors", Glyphs.Vector),
            new CategoryViewModel(FileCategory.Other, "Other Files", Glyphs.Other),
        ];
        _selectedCategory = Categories[0];

        SortOptions =
        [
            new SortOption(ItemSort.NewestFirst, "Newest first"),
            new SortOption(ItemSort.OldestFirst, "Oldest first"),
            new SortOption(ItemSort.NameAscending, "Name A–Z"),
            new SortOption(ItemSort.NameDescending, "Name Z–A"),
            new SortOption(ItemSort.LargestFirst, "Largest first"),
            new SortOption(ItemSort.SmallestFirst, "Smallest first"),
        ];
        _selectedSort = SortOptions.FirstOrDefault(o => o.Sort == Settings.Sort) ?? SortOptions[0];

        _view = new ListCollectionView(Items)
        {
            Filter = o => o is ItemViewModel item
                          && SelectedCategory.Matches(item)
                          && (ItemQuery.MatchesSearch(item.Item, SearchText) || _searchEntryMatches.Contains(item.Id)),
            CustomSort = new ItemComparer(ItemQuery.Comparer(_selectedSort.Sort)),
        };
    }

    private readonly ListCollectionView _view;

    /// <summary>Items whose contents (files inside a folder/archive) match the current search.</summary>
    private IReadOnlySet<string> _searchEntryMatches = new HashSet<string>();

    public ObservableCollection<ItemViewModel> Items { get; } = [];
    public ICollectionView ItemsView => _view;
    public IReadOnlyList<CategoryViewModel> Categories { get; }
    public IReadOnlyList<SortOption> SortOptions { get; }

    [ObservableProperty]
    private CategoryViewModel _selectedCategory;

    [ObservableProperty]
    private SortOption _selectedSort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    private string _searchText = "";

    [ObservableProperty]
    private bool _isListView;

    /// <summary>Large preview of the selected image (or its thumbnail while that loads).</summary>
    [ObservableProperty]
    private System.Windows.Media.ImageSource? _detailImage;

    /// <summary>The start of the selected code/text file, coloured in the details panel (null for other files).</summary>
    [ObservableProperty]
    private CodePreview? _detailCode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand), nameof(PreviewSelectedCommand), nameof(OpenSelectedCommand), nameof(OpenWithSelectedCommand), nameof(TogglePinSelectedCommand), nameof(BrowseSelectedCommand), nameof(SaveSelectedCommand), nameof(RenameSelectedCommand), nameof(ToggleFavoriteSelectedCommand))]
    [NotifyPropertyChangedFor(nameof(SelectedPinLabel))]
    private ItemViewModel? _selectedItem;

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>The archive/folder whose contents are being browsed (null = normal item view).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowsing))]
    private ContentsViewModel? _contents;

    public bool IsBrowsing => Contents is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportFilesCommand), nameof(MoveFilesCommand), nameof(ImportFoldersCommand), nameof(DeleteSelectedCommand), nameof(SaveSelectedCommand), nameof(EmptyLimboFilesCommand), nameof(RenameSelectedCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _canCancel;
    [ObservableProperty] private int _progressValue;
    [ObservableProperty] private int _progressMax = 1;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _statusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DragTitle), nameof(DragSubtitle))]
    private bool _dragIsMove;

    [ObservableProperty] private bool _isDragOver;

    public string DragTitle => DragIsMove ? "Drop to move into LIMBOFILES" : "Drop to copy into LIMBOFILES";

    public string DragSubtitle => DragIsMove
        ? $"Originals go to the Recycle Bin after LIMBOFILES verifies its copy{(Settings.DefaultDropMode == ImportMode.Move ? " · hold Shift to copy instead" : "")}"
        : $"Originals stay where they are{(Settings.DefaultDropMode == ImportMode.Copy ? " · hold Shift to move instead" : "")}";

    public bool IsEmpty => !ItemsView.Cast<object>().Any();

    public string EmptyTitle =>
        Items.Count == 0 ? "LIMBOFILES is empty"
        : IsSearching ? $"No matches for “{SearchText.Trim()}”"
        : $"No {SelectedCategory.Name.ToLowerInvariant()} in LIMBOFILES";

    public string EmptySubtitle => IsSearching && Items.Count > 0
        ? "Search looks at item names and at files inside folders and archives. Start a word with a dot to match a type, e.g. .png"
        : $"Drop files or folders anywhere in this window, or import them. Hold Shift while dropping to {(Settings.DefaultDropMode == ImportMode.Move ? "copy" : "move")} them in. Press {QuickMenuKeyLabel} for the quick menu.";

    public bool ShowEmptyImport => !(IsSearching && Items.Count > 0);

    public string CategorySummary
    {
        get
        {
            var visible = ItemsView.Cast<ItemViewModel>().ToList();
            return visible.Count == 0
                ? "Nothing here yet"
                : $"{visible.Count} item{(visible.Count == 1 ? "" : "s")} · {SizeFormatter.Format(visible.Sum(i => i.SizeBytes))}";
        }
    }

    public string ItemCountText
    {
        get
        {
            var stored = Items.Count(i => i.IsStored);
            var linked = Items.Count - stored;
            return $"{stored:N0} item{(stored == 1 ? "" : "s")}" + (linked > 0 ? $" · {linked:N0} in folders" : "");
        }
    }

    /// <summary>Only what LIMBOFILES stores itself (files shown from e.g. Downloads take no extra space).</summary>
    public string UsedText => $"{SizeFormatter.Format(Items.Sum(i => i.Item.TotalStoredBytes))} used";

    public string FreeText
    {
        get
        {
            var free = _vault.GetFreeSpace();
            var drive = Path.GetPathRoot(_vault.Paths.Root)?.TrimEnd('\\') ?? "";
            return free is null ? "" : $"{SizeFormatter.Format(free.Value)} free on {drive}";
        }
    }

    public string VaultLocation => _vault.Paths.Root;

    partial void OnSelectedCategoryChanged(CategoryViewModel value)
    {
        RefreshView();
        ShowLibrary();
    }

    /// <summary>
    /// Clicking a LIBRARY category always shows that part of the library — also while a folder, zip,
    /// Settings or Sessions is open in the middle (those close; the folder stays in the sidebar).
    /// </summary>
    internal void ShowLibrary()
    {
        if (Contents is not null) CloseContents();
        if (IsSettingsOpen) CloseSettings();
        if (IsSessionsOpen) IsSessionsOpen = false;
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchEntryMatches = FindEntryMatches(value);
        RefreshView();
    }

    private IReadOnlySet<string> FindEntryMatches(string? search)
    {
        try
        {
            return _vault.Items.FindItemIdsByEntry(search);
        }
        catch (Exception ex)
        {
            _log.Warn($"Content search failed: {ex.Message}");
            return new HashSet<string>();
        }
    }

    partial void OnSelectedSortChanged(SortOption value)
    {
        _view.CustomSort = new ItemComparer(ItemQuery.Comparer(value.Sort));
        UpdateSettings(s => s with { Sort = value.Sort });
    }

    partial void OnIsListViewChanged(bool value) => UpdateSettings(s => s with { IsListView = value });
    // ===================== Tile size (slider above the tiles) =====================

    private int? _tileSize;
    private System.Windows.Threading.DispatcherTimer? _tileSaveTimer;

    /// <summary>Tile width in pixels — the size slider above the tiles (library and inside zips/folders).</summary>
    public double TileWidth
    {
        get => _tileSize ??= Settings.TileSize;
        set
        {
            var size = (int)Math.Round(Math.Clamp(value, LimboSettings.MinTileSize, LimboSettings.MaxTileSize));
            if (size == _tileSize) return;
            _tileSize = size;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TileThumbHeight));
            // The slider fires many times while dragging: save once it has been still for a moment.
            _tileSaveTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(500), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => { _tileSaveTimer!.Stop(); UpdateSettings(s => s with { TileSize = _tileSize ?? s.TileSize }); },
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            _tileSaveTimer.Stop();
            _tileSaveTimer.Start();
        }
    }

    /// <summary>Thumbnail height of a tile (4:3, like photos).</summary>
    public double TileThumbHeight => Math.Round(TileWidth * 0.75);

    public double TileMin => LimboSettings.MinTileSize;
    public double TileMax => LimboSettings.MaxTileSize;

    // ===================== Settings page, shortcuts & cleanup =====================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsOpen))]
    private SettingsViewModel? _settingsPage;

    public bool IsSettingsOpen => SettingsPage is not null;

    /// <summary>Status of the system-wide shortcut, shown on the Settings page (set by the window).</summary>
    [ObservableProperty] private string? _globalHotkeyMessage;

    [ObservableProperty] private bool _globalHotkeyFailed;

    /// <summary>The key that opens the quick menu inside LIMBOFILES (Q unless changed in Settings).</summary>
    public HotkeySpec QuickMenuGesture => HotkeySpec.Parse(Settings.QuickMenuKey) is { } spec && spec.InAppProblem() is null
        ? spec
        : new HotkeySpec(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.Q);

    public string QuickMenuKeyLabel => QuickMenuGesture.ToString();

    [RelayCommand]
    private void OpenSettings()
    {
        IsQuickMenuOpen = false;
        IsSessionsOpen = false;
        SettingsPage = new SettingsViewModel(this, _vault);
    }

    internal void CloseSettings() => SettingsPage = null;

    private bool _cleanupDeclinedThisSession;
    private System.Windows.Threading.DispatcherTimer? _cleanupTimer;

    /// <summary>Checks once an hour while LIMBOFILES runs (and at startup). Does nothing unless enabled in Settings.</summary>
    private void StartCleanupSchedule()
    {
        _cleanupTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _cleanupTimer.Tick += async (_, _) => await RunCleanupAsync(manual: false);
        _cleanupTimer.Start();
    }

    /// <summary>
    /// Removes items older than the configured number of days (never pinned ones). Asks first unless the
    /// user turned that off; a "No" to an automatic run isn't repeated until LIMBOFILES restarts.
    /// </summary>
    internal async Task RunCleanupAsync(bool manual)
    {
        if (IsBusy) return;
        if (!manual && (!Settings.AutoCleanupEnabled || _cleanupDeclinedThisSession)) return;

        var days = Settings.AutoCleanupDays;
        var expired = _vault.Cleanup.FindExpired(Settings with { AutoCleanupEnabled = true }, DateTime.UtcNow);
        if (expired.Count == 0)
        {
            if (manual) StatusMessage = $"Nothing is older than {days} days";
            return;
        }

        var size = SizeFormatter.Format(expired.Sum(i => i.TotalStoredBytes));
        if (manual || Settings.AutoCleanupAsk)
        {
            var list = string.Join("\n", expired.Take(10).Select(i =>
                $"• {i.OriginalName} ({SizeFormatter.Format(i.TotalStoredBytes)}, imported {i.ImportedAtUtc.ToLocalTime():d MMM yyyy})"));
            if (expired.Count > 10) list += $"\n…and {expired.Count - 10} more";
            if (!_dialogs.Confirm("Clean up LIMBOFILES?",
                    $"{expired.Count} item{(expired.Count == 1 ? " is" : "s are")} older than {days} days and not pinned ({size}):\n\n{list}\n\n" +
                    "Delete them permanently from LIMBOFILES? Files outside LIMBOFILES are not affected. Pinned items are always kept.",
                    destructive: true))
            {
                if (!manual) _cleanupDeclinedThisSession = true;
                return;
            }
        }

        IsBusy = true;
        ProgressText = "Cleaning up…";
        CleanupResult result;
        try
        {
            result = await _vault.Cleanup.DeleteAsync(expired);
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }

        foreach (var vm in Items.Where(vm => expired.Any(e => e.Id == vm.Id) && _vault.Items.Get(vm.Id) is null).ToList())
        {
            Items.Remove(vm);
            QuickResults.Remove(vm);
            if (SelectedItem == vm) SelectedItem = null;
        }
        RefreshDerived();
        StatusMessage = $"Cleanup removed {result.Deleted} item{(result.Deleted == 1 ? "" : "s")} ({SizeFormatter.Format(result.BytesFreed)})";
        if (result.Failed.Count > 0)
            _dialogs.ShowWarning("Some items couldn't be removed", string.Join("\n", result.Failed.Take(10).Select(f => "• " + f)));
    }

    // ===================== Settings =====================

    /// <summary>Current preferences (persisted in LIMBOFILES\Settings\settings.json).</summary>
    public LimboSettings Settings { get; private set; }

    /// <summary>Raised after settings changed, e.g. so the window can re-register the global shortcut.</summary>
    public event EventHandler<LimboSettings>? SettingsChanged;

    internal void UpdateSettings(Func<LimboSettings, LimboSettings> change)
    {
        var updated = change(Settings);
        if (updated == Settings) return;
        Settings = updated;
        try
        {
            _vault.Settings.Save(updated);
        }
        catch (Exception ex)
        {
            _log.Error("Could not save settings", ex);
            StatusMessage = "Settings couldn't be saved (see the log).";
        }
        OnPropertyChanged(nameof(QuickMenuGesture));
        OnPropertyChanged(nameof(QuickMenuKeyLabel));
        SettingsChanged?.Invoke(this, updated);
    }

    /// <summary>3D pictures (rendered, saved in a .blend, made by Blender or chosen in the viewer) for library items and contents entries.</summary>
    internal ModelThumbnails ModelThumbnails => _models;

    /// <summary>WebView2 keeps its cache inside LIMBOFILES' own folder.</summary>
    private string WebViewFolder => Path.Combine(_vault.Paths.Root, "Cache", "WebView2");

    /// <summary>A 3D picture was stored, reset or Blender started/finished: show it on the tile and in the inspector.</summary>
    private void OnModelThumbnailChanged(string key)
    {
        if (key.Length == 32)
        {
            foreach (var item in Items)
            {
                if (item.Id != key) continue;
                item.RefreshThumbnail();
                if (item == SelectedItem) DetailImage = item.Thumbnail ?? DetailImage;
            }
        }
        Contents?.RefreshThumbnail(key);
    }

    partial void OnSelectedItemChanging(ItemViewModel? value)
    {
        if (SelectedItem is { } old) old.PropertyChanged -= OnSelectedItemPropertyChanged;
    }

    /// <summary>A 3D tile's picture arrives after selection: show it large in the inspector too.</summary>
    private void OnSelectedItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ItemViewModel.Thumbnail) && sender is ItemViewModel { IsModelFile: true } item && item == SelectedItem && item.HasThumbnail)
            DetailImage = item.Thumbnail;
    }

    /// <summary>Lets Blender (in the background, no window) make a picture of the selected .blend file.</summary>
    [RelayCommand]
    private async Task MakePreviewSelected()
    {
        if (SelectedItem is not { CanMakePreview: true } item) return;
        await MakeBlenderPreviewAsync(_thumbnails.ModelRequest(item.Item), item.RefreshThumbnail);
    }

    internal async Task MakeBlenderPreviewAsync(ModelThumbnailRequest request, Action refresh)
    {
        if (BlenderImport.FindNewest() is null)
        {
            _dialogs.ShowError("Blender not found", "A preview of a .blend file is made by Blender. Install Blender (blender.org) and try again.");
            return;
        }
        StatusMessage = $"Blender is making a preview of {request.Name}…";
        var task = _models.MakeBlenderPreviewAsync(request);
        refresh();
        var ok = await task;
        refresh();
        StatusMessage = ok ? $"Preview of {request.Name} is ready." : $"Blender couldn't make a preview of {request.Name}.";
    }

    partial void OnSelectedItemChanged(ItemViewModel? value)
    {
        if (IsRenaming && value != _renameTarget) _ = CommitRenameAsync(); // like Explorer: clicking elsewhere keeps the new name
        if (value is not null) value.PropertyChanged += OnSelectedItemPropertyChanged;
        _ = LoadDetailsAsync(value);
        _ = Peek.ShowAsync(value);
        RefreshOpenTarget();
        KeepCopySelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(DeleteSelectedLabel));
    }

    partial void OnContentsChanged(ContentsViewModel? value) => RefreshOpenTarget();

    private void RefreshView()
    {
        _view.Refresh();
        if (SelectedItem is not null && !_view.Contains(SelectedItem)) SelectedItem = null;
        RefreshDerived();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void ShowGrid() => IsListView = false;

    [RelayCommand]
    private void ShowList() => IsListView = true;

    /// <summary>Loads a sharper preview and the pixel dimensions of the selected image, off the UI thread.</summary>
    private async Task LoadDetailsAsync(ItemViewModel? item)
    {
        var version = ++_detailsVersion;
        DetailImage = item?.Thumbnail;
        DetailCode = null;
        if (item is not null && (item.IsFolder || item.Item is { IsArchive: true, IndexState: IndexState.Indexed }))
        {
            // A folder shown from e.g. Downloads is counted live; stored folders and archives come from the database.
            var stats = item.Item.Kind == ItemKind.Linked
                ? await Task.Run(() =>
                {
                    var entries = LinkedFolder.Enumerate(item.Item.SourcePath!, _vault.Paths.Root);
                    return new EntryStats(entries.Count(e => !e.IsDirectory), entries.Count(e => e.IsDirectory));
                })
                : await Task.Run(() => _vault.Items.GetEntryStats(item.Id));
            if (version != _detailsVersion) return;
            item.ContentsSummary = $"{stats.Files:N0} file{(stats.Files == 1 ? "" : "s")}" +
                                   (stats.Folders > 0 ? $" in {stats.Folders:N0} folder{(stats.Folders == 1 ? "" : "s")}" : "");
            return;
        }
        if (item is null || !item.CanPreview) return;

        string path;
        try
        {
            path = FilePathOf(item.Item);
        }
        catch
        {
            return;
        }

        var extension = item.Item.Extension;
        if (item.IsCodePreview)
        {
            var code = await Task.Run(() =>
            {
                try { return CodePreview.FromFile(path, extension, CodePreview.PanelBytes, CodePreview.PanelLines); }
                catch { return null; }
            });
            if (version == _detailsVersion) DetailCode = code;
            return;
        }
        var image = await Task.Run(() => PreviewRenderer.Render(extension, path, null, 720));
        var description = await PreviewRenderer.DescribeAsync(extension, path);
        if (version != _detailsVersion) return; // selection changed meanwhile

        if (description is not null) item.Dimensions = description;
        if (image is not null) DetailImage = image;
    }

    [RelayCommand(CanExecute = nameof(CanPreviewSelected))]
    private void PreviewSelected()
    {
        if (SelectedItem is not { CanPreview: true } selected) return;
        var isModel = LimboFiles.Core.Models3D.ModelFormats.IsModel(selected.Item.Extension);
        // Previous/next walk through the previewable items of the same kind (2D or 3D) in view order.
        var visible = ItemsView.Cast<ItemViewModel>()
            .Where(i => i.CanPreview && LimboFiles.Core.Models3D.ModelFormats.IsModel(i.Item.Extension) == isModel).ToList();
        if (isModel)
        {
            if (!visible.Contains(selected)) visible.Insert(0, selected);
            var models = visible.Select(i => new ModelItem(i.Name, i.Item.Extension, i.SizeBytes,
                () => new LimboFiles.Core.Models3D.SingleFileModelSource(FilePathOf(i.Item)),
                () => _ = OpenWithAsync(i.Item, null, useDefault: true), i.Item.Kind is ItemKind.File or ItemKind.LinkedFile ? i.Id : null)).ToList();
            ShowModelViewer(models, visible.IndexOf(selected));
            return;
        }
        if (!visible.Contains(selected)) visible.Insert(0, selected);
        var sources = visible.Select(i => new ViewerSource(i.Name, $"{i.TypeLabel} · {i.SizeText}", i.Item.Extension,
            () => FilePathOf(i.Item), () => null, () => _ = OpenWithAsync(i.Item, null, useDefault: true), PhotoOriginOf(i.Item))).ToList();
        ShowViewer(sources, visible.IndexOf(selected));
    }

    /// <summary>The real file behind an item: the stored original, or — for a file shown from e.g. Downloads — the file itself.</summary>
    private string FilePathOf(VaultItem item) =>
        item.Kind == ItemKind.LinkedFile ? item.SourcePath! : _vault.Paths.OriginalFile(item.Id, item.OriginalName);

    /// <summary>Opens the 3D viewer with the remembered look; WebView2 keeps its cache inside LIMBOFILES' own folder.</summary>
    internal void ShowModelViewer(IReadOnlyList<ModelItem> models, int index) =>
        _dialogs.ShowModelViewer(models, index, ModelOptions());

    internal void ShowModelCompare(ModelItem left, ModelItem right) => _dialogs.ShowModelCompare(left, right, ModelOptions());

    internal void ShowCompare(CompareSource left, CompareSource right) => _dialogs.ShowCompare(left, right);

    /// <summary>The remembered 3D look (background, light) for the viewer and the 3D compare; changes are saved back.</summary>
    private ModelViewerOptions ModelOptions() =>
        new(
            Settings.ModelBackground,
            Settings.ModelLight,
            (background, light) => UpdateSettings(s => s with
            {
                ModelBackground = background ?? s.ModelBackground,
                ModelLight = light ?? s.ModelLight,
            }),
            OpenFileExternally,
            WebViewFolder,
            _log,
            _models);

    /// <summary>Opens the built-in viewer with the remembered background and Open-with-default-app support.</summary>
    internal void ShowViewer(IReadOnlyList<ViewerSource> sources, int index) =>
        _dialogs.ShowViewer(sources, index, new ViewerOptions(
            Settings.ViewerBackground,
            background => UpdateSettings(s => s with { ViewerBackground = background }),
            OpenFileExternally,
            SavePhotoAsync));

    /// <summary>Where an edited copy of this item goes: next to a file on the PC, or into LIMBOFILES for a stored file.</summary>
    private static PhotoOrigin? PhotoOriginOf(VaultItem item) => item.Kind switch
    {
        ItemKind.LinkedFile when item.SourcePath is { } path => new PhotoOrigin(null, path),
        ItemKind.File when !item.IsArchive => new PhotoOrigin(item.Id, null),
        _ => null,
    };

    // ===================== Photo editing =====================

    /// <summary>
    /// Stores an edited photo from the viewer. A copy (the default) goes next to a file on the PC, or into LIMBOFILES as a
    /// new item for stored files and photos inside zips. Replacing overwrites the vault copy, or — for a file on the PC —
    /// sends the current version to the Recycle Bin first. The viewer has already asked before a replace.
    /// </summary>
    internal async Task<PhotoSaveResult> SavePhotoAsync(PhotoSaveRequest request)
    {
        try
        {
            if (request.Replace) return await ReplacePhotoAsync(request);
            if (request.Origin.DiskPath is { } diskPath)
            {
                var folder = Path.GetDirectoryName(diskPath)!;
                var name = PhotoSaveRules.CopyName(request.SourceName, request.Extension,
                    n => File.Exists(Path.Combine(folder, n)) || Directory.Exists(Path.Combine(folder, n)));
                var target = Path.Combine(folder, name);
                await Task.Run(() => File.Copy(request.EditedFile, target, overwrite: false));
                _log.Info($"Saved an edited copy of '{diskPath}' as '{target}'.");
                await RefreshAfterDiskChangeAsync();
                StatusMessage = $"Saved “{name}” next to the original in {Path.GetFileName(folder)}";
                return new PhotoSaveResult(true, $"Saved as “{name}” next to the original");
            }

            var copyName = PhotoSaveRules.CopyName(request.SourceName, request.Extension,
                n => Items.Any(i => string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase)));
            var temp = PhotoEditor.NewTempFolder();
            try
            {
                var file = Path.Combine(temp, copyName);
                File.Copy(request.EditedFile, file);
                var outcomes = await Task.Run(() => _vault.Import.ImportAsync([file], ImportMode.Copy));
                if (outcomes.FirstOrDefault() is not { Item: { } item })
                    return new PhotoSaveResult(false, outcomes.FirstOrDefault()?.Message ?? "The copy couldn't be added to LIMBOFILES.");
                Items.Add(new ItemViewModel(item, _thumbnails));
                RefreshDerived();
                _log.Info($"Saved an edited copy of '{request.SourceName}' in the vault as item {item.Id}.");
                StatusMessage = $"Saved “{copyName}” in LIMBOFILES";
                return new PhotoSaveResult(true, $"Saved as “{copyName}” in LIMBOFILES");
            }
            finally
            {
                PhotoEditor.RemoveTempFolder(temp);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"Saving an edited photo of '{request.SourceName}' failed", ex);
            return new PhotoSaveResult(false, ImportService.Describe(ex));
        }
    }

    private async Task<PhotoSaveResult> ReplacePhotoAsync(PhotoSaveRequest request)
    {
        if (request.Origin.StoredItemId is { } id)
        {
            var outcome = await _vault.Replace.ReplaceStoredFileAsync(id, request.EditedFile);
            if (!outcome.Replaced) return new PhotoSaveResult(false, outcome.Message ?? "The original couldn't be replaced.");
            if (Items.FirstOrDefault(i => i.Id == id) is { } vm && outcome.Item is { } fresh)
            {
                vm.Item = fresh;
                vm.RefreshThumbnail();
                if (vm == SelectedItem) _ = LoadDetailsAsync(vm); // the big picture and its colours
            }
            RefreshDerived();
            StatusMessage = $"Replaced “{request.SourceName}” with the edited photo";
            return new PhotoSaveResult(true, "The original was replaced with the edited photo");
        }
        if (request.Origin.DiskPath is not { } path) return new PhotoSaveResult(false, "A photo inside a zip or a stored folder can't be replaced — save a copy instead.");
        if (!File.Exists(path)) return new PhotoSaveResult(false, "The original file is no longer there.");

        // The edited photo is written next to the original first, so the old one only goes once the new one is complete.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.limboedit");
        await Task.Run(() =>
        {
            File.Copy(request.EditedFile, temp, overwrite: true);
            try
            {
                RecycleBin.Send(path);
            }
            catch
            {
                try { File.Delete(temp); } catch { /* best effort */ }
                throw;
            }
            try
            {
                File.Move(temp, path);
            }
            catch (Exception ex)
            {
                throw new IOException($"The old version is in the Recycle Bin, but the edited photo couldn't take its place ({ex.Message}). " +
                                      $"It was left as “{Path.GetFileName(temp)}” in the same folder.", ex);
            }
        });
        _log.Info($"Replaced '{path}' with an edited version (old version to the Recycle Bin).");
        try
        {
            File.Delete(_vault.Paths.ThumbFile(LinkedFolder.IdFor(path))); // its picture is cached by path
        }
        catch
        {
            // Not cached yet.
        }
        await RefreshAfterDiskChangeAsync();
        StatusMessage = $"Replaced “{request.SourceName}” — the old version is in the Recycle Bin";
        return new PhotoSaveResult(true, "The original was replaced — the old version is in the Recycle Bin");
    }

    /// <summary>Files shown from the PC changed: refresh the library and an open folder.</summary>
    private async Task RefreshAfterDiskChangeAsync()
    {
        await RefreshLinkedItemsAsync();
        if (Contents is { } contents && contents.Owner.Item.IsLinked) await contents.ReloadAsync();
        if (SelectedItem is { IsLinked: true } selected) _ = LoadDetailsAsync(selected);
    }

    private bool CanPreviewSelected() => SelectedItem is { CanPreview: true };

    /// <summary>Copies the whole text of the selected code file (up to the preview limit) to the clipboard.</summary>
    [RelayCommand]
    private async Task CopyCodeSelected()
    {
        if (SelectedItem is not { IsCodePreview: true } item) return;
        var path = FilePathOf(item.Item);
        var code = await Task.Run(() => { try { return CodePreview.FromFile(path, item.Item.Extension); } catch { return null; } });
        CopyCode(code, item.Name);
    }

    internal void CopyCode(CodePreview? code, string name)
    {
        if (code is not { IsBinary: false } || !TrySetClipboardText(code.Text))
        {
            StatusMessage = $"Couldn't copy the text of {name}.";
            return;
        }
        StatusMessage = code.Truncated
            ? $"Copied the first {code.LineCount:N0} lines of {name} (the file is larger than the preview limit)."
            : $"Copied {code.LineCount:N0} line{(code.LineCount == 1 ? "" : "s")} of {name}.";
    }

    private static bool TrySetClipboardText(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text.Length == 0 ? " " : text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false; // clipboard busy in another app
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private async Task OpenSelected()
    {
        if (SelectedItem is not { CanOpen: true } item) return;
        await OpenWithAsync(item.Item, null, useDefault: true);
    }

    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private async Task OpenWithSelected()
    {
        if (SelectedItem is not { CanOpen: true } item) return;
        await OpenWithAsync(item.Item, null, useDefault: false);
    }

    /// <summary>
    /// Called by the viewers with a path inside the vault (an original, a file in a folder item or an extracted
    /// file): works out which item it belongs to and opens a working copy of it.
    /// </summary>
    internal void OpenFileExternally(string name, string path)
    {
        if (ResolveVaultPath(path) is not { } target)
        {
            // Not stored in LIMBOFILES (e.g. a file shown from Downloads): open the real file with its usual app.
            if (File.Exists(path) && ShellLauncher.Open(path) is null) return;
            _dialogs.ShowError("Can't open", $"\"{name}\" couldn't be opened.");
            return;
        }
        _ = OpenWithAsync(target.Item, target.EntryPath, useDefault: true);
    }

    private (VaultItem Item, string? EntryPath)? ResolveVaultPath(string path)
    {
        try
        {
            var parts = Path.GetRelativePath(_vault.Paths.VaultDir, Path.GetFullPath(path)).Split(Path.DirectorySeparatorChar);
            if (parts.Length < 3 || _vault.Items.Get(parts[0]) is not { } item) return null;
            return parts[1] switch
            {
                "original" when item.Kind == ItemKind.Folder && parts.Length > 3 => (item, string.Join('/', parts[3..])),
                "original" => (item, null),
                "extracted" => (item, string.Join('/', parts[2..])),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private bool CanOpenSelected() => SelectedItem is { CanOpen: true };

    // ===================== Workspace: Open / Open With / sessions =====================

    /// <summary>Working copies currently in the workspace (opened in apps or dragged out).</summary>
    public ObservableCollection<SessionViewModel> Sessions { get; } = [];

    [ObservableProperty] private bool _isSessionsOpen;

    [ObservableProperty] private string? _workspaceText;

    public string SessionsLabel => Sessions.Count == 0 ? "Sessions" : $"Sessions ({Sessions.Count})";

    private SessionWatcher? _sessionWatcher;
    private System.Windows.Threading.DispatcherTimer? _processTimer;

    [RelayCommand]
    private void OpenSessions()
    {
        IsQuickMenuOpen = false;
        SettingsPage = null;
        IsSessionsOpen = true;
        _ = RescanAllSessionsAsync();
    }

    [RelayCommand]
    private void CloseSessions() => IsSessionsOpen = false;

    private async Task LoadSessionsAsync()
    {
        foreach (var message in _vault.Workspace.Reconcile()) _log.Warn(message);
        _sessionWatcher = new SessionWatcher(System.Windows.Threading.Dispatcher.CurrentDispatcher, ScanSessionAsync);
        foreach (var session in _vault.Sessions.GetAll()) AddSessionViewModel(session);
        await RescanAllSessionsAsync();

        _processTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _processTimer.Tick += (_, _) => UpdateRunningStates();
        _processTimer.Start();
    }

    private SessionViewModel AddSessionViewModel(WorkspaceSession session)
    {
        var itemName = Items.FirstOrDefault(i => i.Id == session.ItemId)?.Name ?? _vault.Items.Get(session.ItemId)?.OriginalName ?? "(deleted item)";
        var vm = new SessionViewModel(session, itemName);
        Sessions.Insert(0, vm);
        _sessionWatcher?.Watch(session.Id, _vault.Workspace.SessionPath(session));
        UpdateRunningStates();
        RefreshWorkspaceInfo();
        return vm;
    }

    private async Task RescanAllSessionsAsync()
    {
        foreach (var vm in Sessions.ToList()) await ScanSessionAsync(vm.Id);
        RefreshWorkspaceInfo();
    }

    private async Task ScanSessionAsync(string sessionId)
    {
        if (Sessions.FirstOrDefault(s => s.Id == sessionId) is not { } vm) return;
        try
        {
            var scan = await _vault.Workspace.ScanAsync(sessionId);
            vm.Update(scan, _vault.Sessions.GetFiles(sessionId));
        }
        catch (Exception ex)
        {
            _log.Warn($"Checking session {sessionId} failed: {ex.Message}");
        }
    }

    private void UpdateRunningStates()
    {
        foreach (var vm in Sessions)
            vm.IsRunning = vm.Session.ProcessId is { } pid && AppAssociations.IsRunning(pid, vm.Session.StartedUtc);
    }

    private void RefreshWorkspaceInfo()
    {
        OnPropertyChanged(nameof(SessionsLabel));
        foreach (var item in Items) item.SessionCount = Sessions.Count(s => s.ItemId == item.Id);
        _ = Task.Run(() => _vault.Workspace.WorkspaceBytes()).ContinueWith(t =>
                WorkspaceText = Sessions.Count == 0 ? null : $"{Sessions.Count} session{(Sessions.Count == 1 ? "" : "s")} · {SizeFormatter.Format(t.Result)} workspace",
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Opens a working copy of an item (or of one file inside a folder/archive) in another app.
    /// With <paramref name="useDefault"/> the remembered app — or Windows' default — is used without asking.
    /// </summary>
    internal async Task OpenWithAsync(VaultItem item, string? entryPath, bool useDefault, InstalledApp? forcedApp = null)
    {
        var fileName = entryPath is null ? item.OriginalName : entryPath[(entryPath.LastIndexOf('/') + 1)..];
        var extension = item.Kind is ItemKind.Folder or ItemKind.Linked && entryPath is null ? "" : FileCategorizer.NormalizeExtension(fileName);
        var defaultScope = WorkspaceService.DefaultScope(item, entryPath);
        var preference = extension.Length > 0 ? _vault.Sessions.GetPreference(extension) : null;
        if (preference is not null && !File.Exists(preference.AppPath)) preference = null;

        if (FileSafety.IsRiskyToOpen(extension) && !_dialogs.Confirm("Open a program file?",
                $"\"{fileName}\" is a program, script or shortcut. Opening it lets it run on your PC with your permissions.\n\n" +
                "Only continue if you trust where it came from.", destructive: true))
            return;

        OpenWithChoice choice;
        if (forcedApp is not null)
        {
            choice = new OpenWithChoice(forcedApp, false, defaultScope, false); // a favourite "Open in" button
        }
        else if (useDefault || extension.Length == 0)
        {
            choice = new OpenWithChoice(preference is null ? null : new InstalledApp(preference.AppName, preference.AppPath, false, true),
                false, defaultScope, false);
        }
        else
        {
            var picked = _dialogs.ShowOpenWith(new OpenWithRequest(fileName, extension,
                entryPath is null ? null : item.OriginalName, defaultScope, preference?.AppPath));
            if (picked is null) return;
            choice = picked;
            if (choice.App is { } app && choice.Remember) _vault.Sessions.SetPreference(extension, app.ExePath, app.Name);
            else if (!choice.Remember && preference is not null && choice.App?.ExePath == preference.AppPath) _vault.Sessions.SetPreference(extension, null, null);
            if (choice.App is { } favourite && choice.AddToFavourites) _vault.Sessions.AddFavourite(favourite.ExePath, favourite.Name);
            if (choice.Remember || choice.AddToFavourites) LoadFavourites();
        }

        // Files in a linked folder (e.g. Downloads) are the user's own files: the app gets the real file, like from
        // Explorer. Everything stored in LIMBOFILES is opened through a working copy instead.
        WorkspaceSession? session = null;
        string target;
        if (item.IsLinked)
        {
            try
            {
                target = entryPath is null ? item.SourcePath! : LinkedFolder.FullPath(item.SourcePath!, entryPath);
            }
            catch (Exception ex)
            {
                _dialogs.ShowError("Can't open", ex.Message);
                return;
            }
            if (!File.Exists(target) && !Directory.Exists(target))
            {
                _dialogs.ShowError("Can't open", $"“{fileName}” isn't in the folder any more. Press Fetch to read the folder again.");
                return;
            }
        }
        else
        {
            session = await CreateSessionAsync(item, entryPath, choice.Scope, SessionKind.OpenWith);
            if (session is null) return;
            target = _vault.Workspace.MainFilePath(session); // folders open in Explorer
        }

        string? appName;
        try
        {
            if (choice.UseWindowsDialog)
            {
                if (!AppAssociations.ShowWindowsOpenWith(target, System.Windows.Application.Current?.MainWindow))
                {
                    if (session is not null) await DiscardSessionQuietlyAsync(session.Id);
                    StatusMessage = "Cancelled";
                    return;
                }
                appName = "an app chosen in Windows";
                if (session is not null) _vault.Workspace.RecordLaunch(session.Id, null, appName, null);
            }
            else if (choice.App is { } app)
            {
                var pid = AppAssociations.Launch(app.ExePath, target);
                appName = app.Name;
                if (session is not null) _vault.Workspace.RecordLaunch(session.Id, app.ExePath, app.Name, pid);
            }
            else
            {
                if (ShellLauncher.Open(target) is { } error)
                {
                    _dialogs.ShowError("Can't open", error + "\n\nUse Open with… to pick an app.");
                    if (session is not null) await DiscardSessionQuietlyAsync(session.Id);
                    return;
                }
                var (exe, name) = AppAssociations.DefaultApp(extension);
                appName = item.Kind is ItemKind.Folder or ItemKind.Linked && entryPath is null ? "File Explorer" : name ?? "the default app";
                if (session is not null) _vault.Workspace.RecordLaunch(session.Id, exe, appName, null);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"Launching an app for '{fileName}' failed", ex);
            _dialogs.ShowError("Can't open", ex.Message);
            return;
        }

        if (session is null)
        {
            _log.Info($"Opened '{target}' (linked folder) with {appName}.");
            StatusMessage = $"Opened “{fileName}” in {appName}";
            return;
        }
        if (Sessions.FirstOrDefault(s => s.Id == session.Id) is { } vm && _vault.Sessions.Get(session.Id) is { } fresh) vm.Session = fresh;
        UpdateRunningStates();
        _log.Info($"Opened working copy {session.Id} of '{fileName}' with {appName}.");
        StatusMessage = $"Opened a working copy in {appName} — changes appear under Sessions";
    }

    // ===================== Favourite apps & "Open in" =====================

    /// <summary>The user's favourite apps, in their order (one-click "Open in" buttons, Ctrl+1…9).</summary>
    public ObservableCollection<FavouriteAppViewModel> FavouriteApps { get; } = [];

    public bool HasFavourites => FavouriteApps.Count > 0;

    /// <summary>The file an "Open" action applies to right now: the selected file inside a folder/archive, or the selected item.</summary>
    internal sealed record OpenTarget(VaultItem Item, string? EntryPath, string FileName, string Extension);

    internal OpenTarget? CurrentOpenTarget()
    {
        if (Contents is { } contents)
            return contents.SelectedEntry is { IsDirectory: false, IsBlocked: false } entry
                ? new OpenTarget(contents.Owner.Item, entry.Path, entry.Name, FileCategorizer.NormalizeExtension(entry.Name))
                : null;
        if (SelectedItems.Count > 1 || SelectedItem is not { IsAvailable: true } item) return null;
        return new OpenTarget(item.Item, null, item.Name, item.IsFolder ? "" : FileCategorizer.NormalizeExtension(item.Name));
    }

    /// <summary>Extension of the current file (without dot), or null when nothing openable is selected.</summary>
    public string? CurrentOpenExtension => CurrentOpenTarget() is { Extension.Length: > 0 } t ? t.Extension : null;

    /// <summary>LIMBOFILES' own default app for the current file type (null = Windows decides).</summary>
    public string? CurrentDefaultAppPath => CurrentOpenExtension is { } ext && _vault.Sessions.GetPreference(ext) is { } p && File.Exists(p.AppPath) ? p.AppPath : null;

    /// <summary>Name of the app Windows would use for the current file type.</summary>
    public string? WindowsDefaultAppName => CurrentOpenExtension is { } ext ? AppAssociations.DefaultApp(ext).Name : null;

    /// <summary>"Open in Illustrator" — the app the main Open button will use.</summary>
    [ObservableProperty] private string _openButtonText = "Open";

    /// <summary>Small line under the Open button: whose default it is.</summary>
    [ObservableProperty] private string _openButtonHint = "";

    internal void RefreshOpenTarget()
    {
        var target = CurrentOpenTarget();
        string text, hint;
        if (target is null)
        {
            text = "Open";
            hint = "";
        }
        else if (target.Extension.Length == 0)
        {
            text = target.EntryPath is null && target.Item.Kind is ItemKind.Folder or ItemKind.Linked ? "Open in File Explorer" : "Open";
            hint = "";
        }
        else if (_vault.Sessions.GetPreference(target.Extension) is { } preference && File.Exists(preference.AppPath))
        {
            text = $"Open in {preference.AppName}";
            hint = $"Your default for .{target.Extension} in LIMBOFILES";
        }
        else
        {
            var windows = AppAssociations.DefaultApp(target.Extension).Name;
            text = windows is null ? "Open" : $"Open in {windows}";
            // No name: Windows' default is a Microsoft Store app (e.g. Photos) or nothing is set — Open still asks Windows.
            hint = windows is null
                ? $"Windows decides the app for .{target.Extension} — use a suggestion or the arrow button to choose"
                : $"Windows' default for .{target.Extension} — the arrow button picks another";
        }
        OpenButtonText = text;
        OpenButtonHint = hint;
        _ = LoadSuggestionsAsync(target?.Extension);
        var ext = target?.Extension;
        foreach (var app in FavouriteApps)
            app.IsDefaultForCurrent = ext is { Length: > 0 } && app.DefaultExtensions.Contains(ext);
        OpenInFavouriteCommand.NotifyCanExecuteChanged();
        OpenCurrentCommand.NotifyCanExecuteChanged();
        OpenCurrentWithCommand.NotifyCanExecuteChanged();
    }

    internal void LoadFavourites()
    {
        FavouriteApps.Clear();
        var position = 1;
        foreach (var favourite in _vault.Sessions.GetFavourites())
        {
            System.Windows.Media.ImageSource? icon = null;
            try
            {
                if (File.Exists(favourite.AppPath)) icon = AppAssociations.FromExe(favourite.AppPath).Icon;
            }
            catch
            {
                // Missing icon: the button shows the app's initials.
            }
            FavouriteApps.Add(new FavouriteAppViewModel(favourite.AppPath, favourite.AppName, icon, position++,
                _vault.Sessions.GetDefaultExtensions(favourite.AppPath), SaveFavouriteExtensions));
        }
        OnPropertyChanged(nameof(HasFavourites));
        RefreshOpenTarget();
    }

    /// <summary>The big Open button: the current file in LIMBOFILES' default app (or Windows' default).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenCurrent))]
    private Task OpenCurrent() =>
        CurrentOpenTarget() is { } t ? OpenWithAsync(t.Item, t.EntryPath, useDefault: true) : Task.CompletedTask;

    /// <summary>"Other app…": the full Open with dialog for the current file.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenCurrent))]
    private Task OpenCurrentWith() =>
        CurrentOpenTarget() is { } t ? OpenWithAsync(t.Item, t.EntryPath, useDefault: false) : Task.CompletedTask;

    private bool CanOpenCurrent() => CurrentOpenTarget() is not null;

    /// <summary>One-click "Open in" a favourite app (also Ctrl+1…9). Like every Open, the app gets a working copy.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenInFavourite))]
    private async Task OpenInFavourite(FavouriteAppViewModel? app)
    {
        if (app is null || CurrentOpenTarget() is not { } target) return;
        if (!app.Exists)
        {
            _dialogs.ShowWarning("Program not found",
                $"{app.Name} can't be found any more:\n{app.AppPath}\n\nRemove it from your favourite apps in Settings, then add it again from its new place.");
            return;
        }
        await OpenWithAsync(target.Item, target.EntryPath, useDefault: false, new InstalledApp(app.Name, app.AppPath, false, false));
    }

    private bool CanOpenInFavourite(FavouriteAppViewModel? app) => app is not null && CurrentOpenTarget() is { Extension.Length: > 0 };

    /// <summary>Ctrl+1…9.</summary>
    internal void OpenInFavouriteNumber(int number)
    {
        if (number < 1 || number > FavouriteApps.Count)
        {
            StatusMessage = FavouriteApps.Count == 0 ? "No favourite apps yet — add them in Settings" : $"You have {FavouriteApps.Count} favourite app{(FavouriteApps.Count == 1 ? "" : "s")}";
            return;
        }
        var app = FavouriteApps[number - 1];
        if (OpenInFavouriteCommand.CanExecute(app)) _ = OpenInFavouriteCommand.ExecuteAsync(app);
    }

    /// <summary>Makes a favourite (or, with null, Windows' default) the app LIMBOFILES uses for the current file type.</summary>
    [RelayCommand]
    private void MakeDefaultForCurrent(FavouriteAppViewModel? app)
    {
        if (CurrentOpenExtension is not { } ext) return;
        _vault.Sessions.SetPreference(ext, app?.AppPath, app?.Name);
        LoadFavourites();
        StatusMessage = app is null
            ? $".{ext} files now open in Windows' default app ({AppAssociations.DefaultApp(ext).Name ?? "none set"})"
            : $".{ext} files now open in {app.Name} (only inside LIMBOFILES)";
    }

    [RelayCommand]
    private void AddFavouriteApp()
    {
        var exe = _dialogs.PickProgram("Choose a program to add to your favourite apps");
        if (exe is null) return;
        string name;
        try
        {
            name = AppAssociations.FromExe(exe).Name;
        }
        catch
        {
            name = Path.GetFileNameWithoutExtension(exe);
        }
        _vault.Sessions.AddFavourite(exe, name);
        LoadFavourites();
        StatusMessage = $"Added {name} to your favourite apps";
    }

    [RelayCommand]
    private void RemoveFavouriteApp(FavouriteAppViewModel? app)
    {
        if (app is null) return;
        var defaults = app.DefaultExtensions.Count == 0 ? "" : $"\n\nIt also stops being LIMBOFILES' default for {string.Join(", ", app.DefaultExtensions.Select(e => "." + e))} (Windows' defaults are used again).";
        if (!_dialogs.Confirm("Remove favourite app?", $"Remove {app.Name} from your favourite apps?{defaults}\n\nThe program itself isn't touched.")) return;
        _vault.Sessions.RemoveFavourite(app.AppPath);
        LoadFavourites();
        StatusMessage = $"Removed {app.Name} from your favourite apps";
    }

    [RelayCommand]
    private void MoveFavouriteUp(FavouriteAppViewModel? app) => MoveFavourite(app, -1);

    [RelayCommand]
    private void MoveFavouriteDown(FavouriteAppViewModel? app) => MoveFavourite(app, +1);

    private void MoveFavourite(FavouriteAppViewModel? app, int delta)
    {
        if (app is null) return;
        var order = FavouriteApps.Select(a => a.AppPath).ToList();
        var index = order.IndexOf(app.AppPath);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= order.Count) return;
        (order[index], order[target]) = (order[target], order[index]);
        _vault.Sessions.SetFavouriteOrder(order);
        LoadFavourites();
    }

    /// <summary>Settings: the file types a favourite opens by default (taken over from other apps if needed).</summary>
    private void SaveFavouriteExtensions(FavouriteAppViewModel app, IReadOnlyList<string> extensions)
    {
        var takenFrom = FavouriteApps
            .Where(a => a.AppPath != app.AppPath)
            .SelectMany(a => a.DefaultExtensions.Where(extensions.Contains).Select(e => $".{e} from {a.Name}"))
            .ToList();
        try
        {
            _vault.Sessions.SetDefaultExtensions(app.AppPath, app.Name, extensions);
        }
        catch (Exception ex)
        {
            _log.Error($"Saving default file types for {app.Name} failed", ex);
            StatusMessage = "Couldn't save the file types (see the log).";
            return;
        }
        StatusMessage = extensions.Count == 0
            ? $"{app.Name} is no longer a default app"
            : $"{app.Name} now opens {string.Join(", ", extensions.Select(e => "." + e))}" + (takenFrom.Count > 0 ? $" (moved {string.Join(", ", takenFrom)})" : "");
        // Rebuild after the text box has finished its own update.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(LoadFavourites);
    }

    // ===================== Storage locations =====================

    private LocationRegistry? _locationRegistry;
    private string _activeLocationId = "";
    private string? _startupNotice;

    /// <summary>All storage locations; exactly one is open (Settings → Storage locations, sidebar switcher).</summary>
    public ObservableCollection<LocationViewModel> Locations { get; } = [];

    [ObservableProperty] private string _activeLocationName = "Main";

    [ObservableProperty] private string _activeLocationDetail = "";

    /// <summary>Called by the app right after start-up with the list and the location that was opened.</summary>
    internal void AttachLocations(LocationRegistry registry, string activeId, string? notice)
    {
        _locationRegistry = registry;
        _activeLocationId = activeId;
        _startupNotice = notice;
        RefreshLocations();
    }

    internal void RefreshLocations()
    {
        if (_locationRegistry is null) return;
        LocationList list;
        try
        {
            list = _locationRegistry.Load();
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not read the storage location list: {ex.Message}");
            return;
        }
        Locations.Clear();
        foreach (var location in list.Locations)
        {
            var isActive = location.Id == _activeLocationId;
            var vm = new LocationViewModel(location, isActive, isActive || _locationRegistry.IsAvailable(location), RenameLocation);
            Locations.Add(vm);
            if (isActive) ActiveLocationName = location.Name;
        }
        UpdateLocationDetails();
    }

    /// <summary>Counts for the open location come from memory; the others are read (read-only) in the background.</summary>
    private void UpdateLocationDetails()
    {
        UpdateActiveLocationDetail();
        foreach (var vm in Locations)
        {
            if (vm.IsActive || !vm.IsAvailable) continue;
            var target = vm;
            _ = Task.Run(() => LocationRegistry.Summarize(target.Path)).ContinueWith(t =>
                    target.Detail = t.Result is { } s ? $"{s.Items:N0} item{(s.Items == 1 ? "" : "s")} · {SizeFormatter.Format(s.Bytes)}" : "Can't be read",
                TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    /// <summary>Item count and size of the open location (cheap: from memory), for the sidebar switcher.</summary>
    private void UpdateActiveLocationDetail()
    {
        if (Locations.FirstOrDefault(l => l.IsActive) is not { } active) return;
        var stored = Items.Count(i => i.IsStored);   // files shown from e.g. Downloads don't belong to the location
        active.Detail = $"{stored:N0} item{(stored == 1 ? "" : "s")} · {SizeFormatter.Format(Items.Sum(i => i.Item.TotalStoredBytes))}";
        ActiveLocationDetail = active.ShortDetail;
    }

    private void RenameLocation(LocationViewModel location, string name)
    {
        try
        {
            _locationRegistry?.Rename(location.Id, name);
            if (location.IsActive) ActiveLocationName = name;
            StatusMessage = $"Renamed the storage location to “{name}”";
        }
        catch (Exception ex)
        {
            _log.Error("Renaming a storage location failed", ex);
            StatusMessage = "Couldn't rename the storage location (see the log).";
        }
    }

    /// <summary>Opens another storage location: LIMBOFILES restarts there; the current one stays in the list.</summary>
    [RelayCommand]
    private void ActivateLocation(LocationViewModel? location)
    {
        if (location is null || _locationRegistry is null || location.IsActive) return;
        if (!location.IsAvailable)
        {
            _dialogs.ShowWarning("Not available", $"“{location.Name}” ({location.Path}) can't be opened right now — is the drive connected?");
            return;
        }
        if (IsBusy)
        {
            StatusMessage = "Wait until the current task has finished, then switch.";
            return;
        }
        var running = Sessions.Count(s => s.IsRunning);
        if (!_dialogs.Confirm($"Open “{location.Name}”?",
                $"LIMBOFILES restarts and opens “{location.Name}” ({location.Path}).\n\n" +
                $"“{ActiveLocationName}” closes but stays in your list with all its files — switch back any time." +
                (running > 0 ? $"\n\n{running} working cop{(running == 1 ? "y is" : "ies are")} still open in other apps; {(running == 1 ? "it stays" : "they stay")} in “{ActiveLocationName}”." : "")))
            return;
        try
        {
            _locationRegistry.Activate(location.Id);
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("Couldn't switch", ex.Message);
            return;
        }
        (System.Windows.Application.Current as App)?.Restart();
    }

    /// <summary>Starts a new, empty storage location (it takes over your favourite apps, default apps and settings).</summary>
    [RelayCommand]
    private async Task NewLocation()
    {
        if (_locationRegistry is null) return;
        var chosen = _dialogs.PickFolder("Choose a folder for the new storage location (an empty folder, e.g. on another drive)", null);
        if (chosen is null) return;
        var (root, problem) = LocationRegistry.PrepareNewRoot(chosen, _locationRegistry.Load().Locations);
        if (root is null)
        {
            _dialogs.ShowWarning("Choose another folder", problem ?? "That folder can't be used.");
            return;
        }

        // A folder in Downloads/Desktop/Documents: people usually want to SEE what's in it, so ask which one is meant.
        if (LocationRegistry.PersonalFolderOf(chosen) is { } personal)
        {
            var choice = _dialogs.Choose($"A folder in your {personal}",
                $"{chosen}\n\nDo you want to see what's in this folder, or keep LIMBOFILES' own storage there?",
                [
                    new Choice("Show it with Fetch", "See every file and sub-folder in LIMBOFILES — nothing is copied. It's added under FOLDERS in the sidebar."),
                    new Choice("Use as storage location", $"LIMBOFILES keeps its own stored copies in {root}."),
                ]);
            if (choice is null) return;
            if (choice == 0)
            {
                if (LinkFolder(chosen) is { } folder) await OpenLinkedFolder(folder);
                return;
            }
        }

        try
        {
            var newVault = LimboVault.Open(new LimboFiles.Core.Vault.VaultPaths(root), _log);
            foreach (var favourite in _vault.Sessions.GetFavourites()) newVault.Sessions.AddFavourite(favourite.AppPath, favourite.AppName);
            foreach (var preference in _vault.Sessions.GetAllPreferences()) newVault.Sessions.SetPreference(preference.Extension, preference.AppPath, preference.AppName);
            newVault.Settings.Save(Settings with { LinkedFolders = [] });
        }
        catch (Exception ex)
        {
            _log.Error($"Creating a storage location in '{root}' failed", ex);
            _dialogs.ShowError("Couldn't create the storage location", ImportService.Describe(ex));
            return;
        }

        var name = Path.GetFileName(root);
        if (string.Equals(name, "LIMBOFILES", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileName(Path.GetDirectoryName(root)) is { Length: > 0 } parent ? parent : $"LIMBOFILES on {Path.GetPathRoot(root)?.TrimEnd('\\')}";
        var list = _locationRegistry.Add(name, root, activate: false);
        RefreshLocations();
        var added = list.Locations.Last(l => string.Equals(l.Path, LocationRegistry.Normalize(root), StringComparison.OrdinalIgnoreCase));
        if (_dialogs.Confirm("Storage location created",
                $"“{added.Name}” is ready in:\n{root}\n\nYour favourite apps, default apps and settings were copied to it. Rename it in the list if you like.\n\nOpen it now? (LIMBOFILES restarts; “{ActiveLocationName}” stays in the list.)"))
        {
            _locationRegistry.Activate(added.Id);
            (System.Windows.Application.Current as App)?.Restart();
        }
    }

    /// <summary>Adds a LIMBOFILES folder that already exists (e.g. on an external drive) to the list.</summary>
    [RelayCommand]
    private void AddExistingLocation()
    {
        if (_locationRegistry is null) return;
        var chosen = _dialogs.PickFolder("Choose an existing LIMBOFILES storage folder (it contains a Database folder)", null);
        if (chosen is null) return;
        if (LocationRegistry.CheckExisting(chosen, _locationRegistry.Load().Locations) is { } problem)
        {
            _dialogs.ShowWarning("Not a LIMBOFILES storage folder", problem);
            return;
        }
        var root = LocationRegistry.Normalize(chosen);
        var name = Path.GetFileName(root) is { Length: > 0 } n && !string.Equals(n, "LIMBOFILES", StringComparison.OrdinalIgnoreCase)
            ? n : $"LIMBOFILES on {Path.GetPathRoot(root)?.TrimEnd('\\')}";
        var list = _locationRegistry.Add(name, root, activate: false);
        RefreshLocations();
        var added = list.Locations.First(l => string.Equals(l.Path, root, StringComparison.OrdinalIgnoreCase));
        if (added.Id != _activeLocationId && _dialogs.Confirm("Storage location added",
                $"“{added.Name}” is in your list now.\n\nOpen it now? (LIMBOFILES restarts; “{ActiveLocationName}” stays in the list.)"))
        {
            _locationRegistry.Activate(added.Id);
            (System.Windows.Application.Current as App)?.Restart();
        }
    }

    /// <summary>Takes a location off the list — its folder and files are never deleted.</summary>
    [RelayCommand]
    private void RemoveLocation(LocationViewModel? location)
    {
        if (location is null || _locationRegistry is null || location.IsActive) return;
        if (!_dialogs.Confirm("Remove from the list?",
                $"Remove “{location.Name}” from your storage locations?\n\nThe folder and all its files stay on disk:\n{location.Path}\n\nUse “Add existing…” to bring it back.")) return;
        try
        {
            _locationRegistry.Remove(location.Id);
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("Couldn't remove it", ex.Message);
            return;
        }
        RefreshLocations();
        StatusMessage = $"Removed “{location.Name}” from the list (its folder is untouched)";
    }

    [RelayCommand]
    private void ShowLocationFolder(LocationViewModel? location)
    {
        if (location is null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{location.Path}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open Explorer: {ex.Message}";
        }
    }

    // ===================== Linked folders & Fetch (show a folder without copying) =====================

    /// <summary>Folders on the PC that LIMBOFILES shows directly (sidebar "FOLDERS", e.g. Downloads). Nothing is copied.</summary>
    public ObservableCollection<LinkedFolderViewModel> LinkedFolders { get; } = [];

    public bool HasLinkedFolders => LinkedFolders.Count > 0;

    private void LoadLinkedFolders()
    {
        LinkedFolders.Clear();
        foreach (var path in Settings.LinkedFolders) LinkedFolders.Add(new LinkedFolderViewModel(path));
        OnPropertyChanged(nameof(HasLinkedFolders));
    }

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && string.Equals(LinkedFolder.Normalize(a), LinkedFolder.Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows everything in a linked folder — all files and sub-folders, read live from disk.</summary>
    [RelayCommand]
    private async Task OpenLinkedFolder(LinkedFolderViewModel? folder)
    {
        if (folder is null) return;
        if (LinkedFolder.CheckFolder(folder.Path, _vault.Paths) is { } problem)
        {
            _dialogs.ShowWarning("Can't show this folder", $"{problem}\n\n{folder.Path}");
            return;
        }
        IsQuickMenuOpen = false;
        SettingsPage = null;
        IsSessionsOpen = false;
        if (Contents is { IsLinked: true } open && SamePath(open.Owner.Item.SourcePath, folder.Path))
        {
            await open.RefreshAsync();
            return;
        }
        var owner = new ItemViewModel(LinkedFolder.ItemFor(folder.Path), _thumbnails);
        var contents = new ContentsViewModel(this, _vault, owner);
        Contents = contents;
        await contents.LoadAsync();
        RefreshDerived();
    }

    /// <summary>
    /// The Fetch button: reads your folders (e.g. Downloads) again and puts everything in the library — sorted into
    /// Images, Archives, 3D Models… — without copying. The first time it asks which folder.
    /// </summary>
    [RelayCommand]
    private async Task Fetch()
    {
        if (LinkedFolders.Count == 0 && AddLinkedFolderCore() is null) return;
        if (Contents is { IsLinked: true } open)
        {
            await open.RefreshAsync(); // stay in the folder view, but read it again
        }
        else
        {
            SettingsPage = null;
            IsSessionsOpen = false;
            IsQuickMenuOpen = false;
            SelectedCategory = Categories[0];
        }
        await RefreshLinkedItemsAsync();
        var count = Items.Count(i => i.IsLinked);
        StatusMessage = $"Fetched {count:N0} item{(count == 1 ? "" : "s")} from {string.Join(", ", LinkedFolders.Select(f => f.Name))} — shown where they are, nothing copied";
    }

    [RelayCommand]
    private async Task AddLinkedFolder()
    {
        if (AddLinkedFolderCore() is null) return;
        Contents = null;
        SettingsPage = null;
        IsSessionsOpen = false;
        SelectedCategory = Categories[0];
        await RefreshLinkedItemsAsync();
    }

    private LinkedFolderViewModel? AddLinkedFolderCore()
    {
        var chosen = _dialogs.PickFolder("Choose a folder to show in LIMBOFILES (e.g. Downloads) — nothing is copied", null);
        return chosen is null ? null : LinkFolder(chosen);
    }

    /// <summary>Adds a folder to FOLDERS (or finds it there already).</summary>
    private LinkedFolderViewModel? LinkFolder(string chosen)
    {
        if (LinkedFolder.CheckFolder(chosen, _vault.Paths) is { } problem)
        {
            _dialogs.ShowWarning("Choose another folder", problem);
            return null;
        }
        var full = LinkedFolder.Normalize(chosen);
        if (LinkedFolders.FirstOrDefault(f => SamePath(f.Path, full)) is { } existing) return existing;
        UpdateSettings(s => s with { LinkedFolders = [.. s.LinkedFolders, full] });
        LoadLinkedFolders();
        _ = RefreshLinkedItemsAsync();
        StatusMessage = $"“{(Path.GetFileName(full) is { Length: > 0 } shown ? shown : full)}” is now in your library and under FOLDERS in the sidebar" +
                        (Path.GetPathRoot(full) is { } drive && SamePath(drive, full) ? $" — a whole drive: LIMBOFILES lists up to {LinkedFolder.MaxEntries:N0} files of it" : "");
        return LinkedFolders.FirstOrDefault(f => SamePath(f.Path, full));
    }

    /// <summary>Takes a folder out of the sidebar. The folder and its files are not changed.</summary>
    [RelayCommand]
    private void RemoveLinkedFolder(LinkedFolderViewModel? folder)
    {
        if (folder is null) return;
        if (!_dialogs.Confirm("Stop showing this folder?",
                $"Stop showing “{folder.Name}” in LIMBOFILES?\n\n{folder.Path}\n\nThe folder and its files aren't changed.")) return;
        UpdateSettings(s => s with { LinkedFolders = s.LinkedFolders.Where(p => !SamePath(p, folder.Path)).ToList() });
        if (Contents is { IsLinked: true } open && SamePath(open.Owner.Item.SourcePath, folder.Path)) CloseContents();
        LoadLinkedFolders();
        _ = RefreshLinkedItemsAsync();
    }

    /// <summary>Delete inside a linked folder: the real files and folders go to the Recycle Bin (after a confirmation).</summary>
    internal async Task DeleteLinkedEntriesAsync(ContentsViewModel contents, IReadOnlyList<EntryViewModel> entries)
    {
        if (entries.Count == 0 || contents.Owner.Item.SourcePath is not { } root || IsBusy) return;
        if (entries.FirstOrDefault(e => LinkedFolder.HoldsStorage(LinkedFolder.FullPath(root, e.Path), _vault.Paths)) is { } holder)
        {
            _dialogs.ShowWarning("Can't delete this folder", $"“{holder.Name}” holds LIMBOFILES' own storage, so it can't be deleted from here.");
            return;
        }
        var folderName = contents.Owner.Name;
        var list = string.Join("\n", entries.Take(10).Select(e => $"• {e.Name}{(e.IsDirectory ? "  (folder, with everything in it)" : "")}"));
        if (entries.Count > 10) list += $"\n…and {entries.Count - 10} more";
        var network = root.StartsWith(@"\\", StringComparison.Ordinal) || LocationRegistry.IsNetworkPath(root);
        if (!_dialogs.Confirm("Delete from the folder?",
                $"Delete {(entries.Count == 1 ? $"“{entries[0].Name}”" : $"{entries.Count} items")} from “{folderName}”?\n\n{list}\n\n" +
                (network ? "This folder is on a network drive: there is no Recycle Bin, so this can't be undone."
                         : "They go to the Recycle Bin, so you can restore them from there."), destructive: true))
            return;

        IsBusy = true;
        ProgressText = "Deleting…";
        var failed = new List<string>();
        try
        {
            await Task.Run(() =>
            {
                foreach (var entry in entries)
                {
                    try
                    {
                        RecycleBin.Send(LinkedFolder.FullPath(root, entry.Path));
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{entry.Name}: {ImportService.Describe(ex)}");
                    }
                }
            });
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }
        _log.Info($"Deleted {entries.Count - failed.Count} entr(ies) from linked folder '{root}' (Recycle Bin).");
        await contents.RefreshAsync();
        _ = RefreshLinkedItemsAsync(); // the library shows the folder too
        StatusMessage = $"{entries.Count - failed.Count} item{(entries.Count - failed.Count == 1 ? "" : "s")} moved to the Recycle Bin";
        if (failed.Count > 0)
            _dialogs.ShowWarning("Some items couldn't be deleted", string.Join("\n", failed.Take(12).Select(f => "• " + f)) + "\n\nAre they open in another app?");
    }

    /// <summary>"Keep a copy in LIMBOFILES": imports the selected files/folders from the linked folder (they also stay where they are).</summary>
    internal Task CopyLinkedIntoVaultAsync(ContentsViewModel contents, IReadOnlyList<EntryViewModel> entries)
    {
        if (entries.Count == 0 || contents.Owner.Item.SourcePath is not { } root) return Task.CompletedTask;
        return ImportPathsAsync(entries.Select(e => LinkedFolder.FullPath(root, e.Path)).ToList(), ImportMode.Copy);
    }

    internal void ShowLinkedInExplorer(ContentsViewModel contents, EntryViewModel? entry)
    {
        if (contents.Owner.Item.SourcePath is not { } root) return;
        try
        {
            var arguments = entry is null ? $"\"{root}\"" : $"/select,\"{LinkedFolder.FullPath(root, entry.Path)}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open Explorer: {ex.Message}";
        }
    }

    // ===================== Files from linked folders in the library =====================

    private bool _linkedRefreshing;
    private DateTime _linkedRefreshedUtc = DateTime.MinValue;

    /// <summary>
    /// Puts the top level of every linked folder (e.g. Downloads) into the library, sorted into Images, Archives,
    /// 3D Models… like stored items — read from disk, nothing copied. Items that didn't change keep their tile.
    /// </summary>
    internal async Task RefreshLinkedItemsAsync()
    {
        if (_linkedRefreshing) return;
        _linkedRefreshing = true;
        try
        {
            var folders = Settings.LinkedFolders.ToList();
            var found = await Task.Run(() => folders.Where(Directory.Exists).SelectMany(f =>
            {
                try
                {
                    return LinkedFolder.ListTopLevel(f, _vault.Paths.Root);
                }
                catch (Exception ex)
                {
                    _log.Warn($"Reading folder '{f}' failed: {ex.Message}");
                    return [];
                }
            }).ToList());

            // A file LIMBOFILES already holds a copy of (e.g. a zip opened from Downloads) shows only once: as the stored copy.
            var storedCopies = Items.Where(i => i.IsStored && i.Item.SourcePath is not null)
                .Select(i => (Path: LinkedFolder.Normalize(i.Item.SourcePath!).ToUpperInvariant(), i.Item.SizeBytes)).ToHashSet();
            found = found.Where(i => i.Kind != ItemKind.LinkedFile
                                     || !storedCopies.Contains((LinkedFolder.Normalize(i.SourcePath!).ToUpperInvariant(), i.SizeBytes))).ToList();
            var wanted = found.ToDictionary(i => i.Id, StringComparer.Ordinal);
            foreach (var vm in Items.Where(i => i.IsLinked && !wanted.ContainsKey(i.Id)).ToList())
            {
                Items.Remove(vm);
                QuickResults.Remove(vm);
                if (SelectedItem == vm) SelectedItem = null;
            }
            var present = Items.Where(i => i.IsLinked).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var item in found.Where(i => !present.Contains(i.Id)))
                Items.Add(new ItemViewModel(item with { IsFavorite = IsFavoritePath(item.SourcePath) }, _thumbnails));
            _linkedRefreshedUtc = DateTime.UtcNow;
            RefreshView();
        }
        finally
        {
            _linkedRefreshing = false;
        }
    }

    /// <summary>When LIMBOFILES comes to the front again, pick up what changed in the folders meanwhile (at most every few seconds).</summary>
    internal void OnWindowActivated()
    {
        if (Settings.LinkedFolders.Count > 0 && DateTime.UtcNow - _linkedRefreshedUtc > TimeSpan.FromSeconds(5))
            _ = RefreshLinkedItemsAsync();
    }

    /// <summary>Delete for files/folders shown in the library from e.g. Downloads: the real ones go to the Recycle Bin (asks first).</summary>
    private async Task DeleteLinkedItemsAsync(IReadOnlyList<ItemViewModel> items)
    {
        var paths = items.Where(i => i.Item.SourcePath is not null).Select(i => (i.Name, Path: i.Item.SourcePath!, i.IsFolder)).ToList();
        if (paths.Count == 0) return;
        if (paths.FirstOrDefault(p => LinkedFolder.HoldsStorage(p.Path, _vault.Paths)) is { Path: not null } holder)
        {
            _dialogs.ShowWarning("Can't delete this folder", $"“{holder.Name}” holds LIMBOFILES' own storage, so it can't be deleted from here.");
            return;
        }
        var list = string.Join("\n", paths.Take(10).Select(p => $"• {p.Name}{(p.IsFolder ? "  (folder, with everything in it)" : "")}"));
        if (paths.Count > 10) list += $"\n…and {paths.Count - 10} more";
        var network = paths.Any(p => LocationRegistry.IsNetworkPath(p.Path));
        if (!_dialogs.Confirm("Delete from the folder?",
                $"{(paths.Count == 1 ? $"“{paths[0].Name}”" : $"{paths.Count} items")} {(paths.Count == 1 ? "is" : "are")} shown from a folder on your PC (not stored in LIMBOFILES). Delete {(paths.Count == 1 ? "it" : "them")} there?\n\n{list}\n\n" +
                (network ? "On a network drive there is no Recycle Bin, so this can't be undone." : "They go to the Recycle Bin, so you can restore them from there."), destructive: true))
            return;

        IsBusy = true;
        ProgressText = "Deleting…";
        var failed = new List<string>();
        try
        {
            await Task.Run(() =>
            {
                foreach (var (name, path, _) in paths)
                {
                    try
                    {
                        RecycleBin.Send(path);
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{name}: {ImportService.Describe(ex)}");
                    }
                }
            });
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }
        _log.Info($"Moved {paths.Count - failed.Count} file(s)/folder(s) shown from linked folders to the Recycle Bin.");
        await RefreshLinkedItemsAsync();
        StatusMessage = $"{paths.Count - failed.Count} item{(paths.Count - failed.Count == 1 ? "" : "s")} moved to the Recycle Bin";
        if (failed.Count > 0)
            _dialogs.ShowWarning("Some items couldn't be deleted", string.Join("\n", failed.Take(12).Select(f => "• " + f)) + "\n\nAre they open in another app?");
    }

    // ===================== Suggested apps ("Suggested for .ext") =====================

    /// <summary>Apps on this PC that can open the selected file (favourites excluded — they have their own row).</summary>
    public ObservableCollection<SuggestedAppViewModel> SuggestedApps { get; } = [];

    public bool HasSuggestions => SuggestedApps.Count > 0;

    [ObservableProperty] private string _suggestedHeader = "SUGGESTED";

    private int _suggestionVersion;

    private async Task LoadSuggestionsAsync(string? extension)
    {
        var version = ++_suggestionVersion;
        IReadOnlyList<SuggestedApp> found = [];
        if (!string.IsNullOrEmpty(extension))
        {
            try
            {
                found = await AppSuggestions.ForExtensionAsync(extension);
            }
            catch (Exception ex)
            {
                _log.Warn($"Looking up apps for .{extension} failed: {ex.Message}");
            }
        }
        if (version != _suggestionVersion) return; // the selection changed meanwhile

        var favourites = FavouriteApps.Select(f => f.AppPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SuggestedApps.Clear();
        foreach (var app in found.Where(a => !favourites.Contains(a.ExePath)))
            SuggestedApps.Add(new SuggestedAppViewModel(app));
        SuggestedHeader = extension is { Length: > 0 } ? $"SUGGESTED FOR .{extension.ToUpperInvariant()}" : "SUGGESTED";
        OnPropertyChanged(nameof(HasSuggestions));
    }

    /// <summary>One click on a suggestion: a working copy opens (or, for Blender and 3D files, is imported) in that app.</summary>
    [RelayCommand]
    private async Task OpenInSuggested(SuggestedAppViewModel? app)
    {
        if (app is null || CurrentOpenTarget() is not { } target) return;
        await OpenWithAsync(target.Item, target.EntryPath, useDefault: false, new InstalledApp(app.Name, app.ExePath, false, true));
    }

    /// <summary>The star on a suggestion.</summary>
    [RelayCommand]
    private void AddSuggestedToFavourites(SuggestedAppViewModel? app)
    {
        if (app is null) return;
        _vault.Sessions.AddFavourite(app.ExePath, app.Name);
        LoadFavourites();
        StatusMessage = $"Added {app.Name} to your favourite apps";
    }

    /// <summary>Arrow menu → Default app for .ext → a suggested app (no need to make it a favourite first).</summary>
    [RelayCommand]
    private void MakeSuggestedDefault(SuggestedAppViewModel? app)
    {
        if (app is null || CurrentOpenExtension is not { } ext) return;
        _vault.Sessions.SetPreference(ext, app.ExePath, app.Name);
        LoadFavourites();
        StatusMessage = $".{ext} files now open in {app.Name} (only inside LIMBOFILES)";
    }

    /// <summary>Creates a working copy (with progress) and starts watching it.</summary>
    private async Task<WorkspaceSession?> CreateSessionAsync(VaultItem item, string? entryPath, WorkspaceScope scope, SessionKind kind)
    {
        var wasBusy = IsBusy;
        IsBusy = true;
        ProgressText = scope == WorkspaceScope.WholeItem ? $"Preparing a working copy of “{item.OriginalName}”…" : "Preparing a working copy…";
        try
        {
            var session = await Task.Run(() => _vault.Workspace.CreateAsync(item, entryPath, scope, kind));
            AddSessionViewModel(session);
            await ScanSessionAsync(session.Id);
            return session;
        }
        catch (Exception ex)
        {
            _log.Error($"Creating a working copy of '{item.OriginalName}' failed", ex);
            _dialogs.ShowError("Couldn't prepare a working copy", ex.Message);
            return null;
        }
        finally
        {
            IsBusy = wasBusy;
            ProgressText = "";
        }
    }

    /// <summary>Drag-out: reuses an unchanged earlier copy, otherwise makes a new one. Returns the path to hand to the other app.</summary>
    internal async Task<string?> PrepareDragOutAsync(VaultItem item, string? entryPath)
    {
        if (item.State != ItemState.Ready) return null;
        if (item.IsLinked) // the user's own file in e.g. Downloads: drag the real file, like Explorer
        {
            try
            {
                var real = entryPath is null ? item.SourcePath! : LinkedFolder.FullPath(item.SourcePath!, entryPath);
                return File.Exists(real) || Directory.Exists(real) ? real : null;
            }
            catch
            {
                return null;
            }
        }
        var session = await _vault.Workspace.FindReusableDragOutAsync(item.Id, entryPath)
                      ?? await CreateSessionAsync(item, entryPath, WorkspaceScope.SingleFile, SessionKind.DragOut);
        return session is null ? null : _vault.Workspace.MainFilePath(session);
    }

    /// <summary>Drag-out diagnostics (which drag method ran and what the other app accepted).</summary>
    internal void LogDragOut(string message) => _log.Info(message);

    private SessionViewModel? FindSession(string? id) => Sessions.FirstOrDefault(s => s.Id == id);

    [RelayCommand]
    private void OpenSessionAgain(string? sessionId)
    {
        if (FindSession(sessionId) is not { } vm) return;
        var main = _vault.Workspace.MainFilePath(vm.Session);
        try
        {
            if (vm.Session.AppPath is { } app && File.Exists(app))
            {
                var pid = AppAssociations.Launch(app, main);
                _vault.Workspace.RecordLaunch(vm.Id, app, vm.Session.AppName, pid);
            }
            else if (ShellLauncher.Open(main) is { } error)
            {
                _dialogs.ShowError("Can't open", error);
                return;
            }
            if (_vault.Sessions.Get(vm.Id) is { } fresh) vm.Session = fresh;
            UpdateRunningStates();
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("Can't open", ex.Message);
        }
    }

    [RelayCommand]
    private void ShowSessionFolder(string? sessionId)
    {
        if (FindSession(sessionId) is not { } vm) return;
        var main = _vault.Workspace.MainFilePath(vm.Session);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{main}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Couldn't open Explorer: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CheckSession(string? sessionId)
    {
        if (sessionId is null) return;
        await ScanSessionAsync(sessionId);
        RefreshWorkspaceInfo();
    }

    /// <summary>Imports changed and new files from a session as new items (the stored original is never overwritten).</summary>
    [RelayCommand]
    private async Task ImportSessionChanges(string? sessionId)
    {
        if (FindSession(sessionId) is not { } vm) return;
        await ScanSessionAsync(vm.Id);
        var files = _vault.Sessions.GetFiles(vm.Id)
            .Where(f => f.Status is SessionFileStatus.Modified or SessionFileStatus.New).ToList();
        if (files.Count == 0)
        {
            StatusMessage = "Nothing changed in this working copy";
            return;
        }

        var list = string.Join("\n", files.Take(12).Select(f => $"• {f.RelativePath} ({(f.Status == SessionFileStatus.New ? "new" : "changed")})"));
        if (files.Count > 12) list += $"\n…and {files.Count - 12} more";
        if (!_dialogs.Confirm("Import changes back?",
                $"These files will be added to LIMBOFILES as new items:\n\n{list}\n\nThe original “{vm.ItemName}” stays as it is."))
            return;

        IsBusy = true;
        ProgressText = "Importing changes…";
        IReadOnlyList<ImportOutcome> outcomes;
        try
        {
            outcomes = await Task.Run(() => _vault.Workspace.ImportChangesAsync(vm.Id, files.Select(f => f.RelativePath).ToList()));
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("Import failed", ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }

        foreach (var outcome in outcomes.Where(o => o.Item is not null))
            Items.Add(new ItemViewModel(outcome.Item!, _thumbnails));
        RefreshDerived();
        await ScanSessionAsync(vm.Id);
        var count = outcomes.Count(o => o.Item is not null);
        StatusMessage = $"Imported {count} changed file{(count == 1 ? "" : "s")} back as new item{(count == 1 ? "" : "s")}";
        var problems = outcomes.Where(o => o.Status is ImportStatus.Failed or ImportStatus.Skipped).ToList();
        if (problems.Count > 0)
            _dialogs.ShowWarning("Some files weren't imported", string.Join("\n", problems.Select(p => $"• {Path.GetFileName(p.SourcePath)} — {p.Message}")));
    }

    /// <summary>Removes a working copy after making sure nothing is lost by accident.</summary>
    [RelayCommand]
    private async Task CloseSession(string? sessionId)
    {
        if (FindSession(sessionId) is not { } vm) return;
        await ScanSessionAsync(vm.Id);
        var appRunning = vm.IsRunning ? $"{vm.Session.AppName} still has it open — close it there first, or it may save into a folder that no longer exists.\n\n" : "";
        if (_vault.Workspace.HasUnimportedChanges(vm.Id))
        {
            if (!_dialogs.Confirm("Discard changes?",
                    $"{appRunning}This working copy has {vm.ChangesText.ToLowerInvariant()} that were never imported back into LIMBOFILES.\n\n" +
                    "Delete the working copy anyway? Those changes will be gone. (Use “Import changes” first to keep them.)", destructive: true))
                return;
        }
        else if (!_dialogs.Confirm("Close this session?",
                     $"{appRunning}The working copy of “{vm.Title}” will be deleted from the workspace. Your stored item in LIMBOFILES is not affected."))
        {
            return;
        }

        try
        {
            _sessionWatcher?.Unwatch(vm.Id);
            await Task.Run(() => _vault.Workspace.Discard(vm.Id));
            Sessions.Remove(vm);
            RefreshWorkspaceInfo();
            StatusMessage = $"Closed the session for “{vm.Title}”";
        }
        catch (Exception ex)
        {
            _log.Error($"Closing session {vm.Id} failed", ex);
            _dialogs.ShowError("Couldn't remove the working copy",
                $"{ImportService.Describe(ex)}\n\nIf an app still has a file open, close it and try again.");
            await ScanSessionAsync(vm.Id);
        }
    }

    private async Task DiscardSessionQuietlyAsync(string sessionId)
    {
        _sessionWatcher?.Unwatch(sessionId);
        try
        {
            await Task.Run(() => _vault.Workspace.Discard(sessionId));
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not remove unused session {sessionId}: {ex.Message}");
        }
        if (FindSession(sessionId) is { } vm) Sessions.Remove(vm);
        RefreshWorkspaceInfo();
    }

    // ===================== Contents browser (archives & folders) =====================

    [RelayCommand(CanExecute = nameof(CanBrowseSelected))]
    private async Task BrowseSelected()
    {
        if (SelectedItem is not { CanBrowse: true } item) return;
        if (item.Item.IsLinkedArchive)
        {
            await OpenLinkedArchiveAsync(item.Item.SourcePath!);
            return;
        }
        var contents = new ContentsViewModel(this, _vault, item);
        Contents = contents;
        await contents.LoadAsync();
        RefreshDerived();
    }

    private bool CanBrowseSelected() => SelectedItem is { CanBrowse: true };

    private PeekViewModel? _peek;

    /// <summary>The files inside the selected zip or folder, listed in the details panel as soon as it is selected.</summary>
    public PeekViewModel Peek => _peek ??= new PeekViewModel((item, ct) => _vault.Archives.PeekEntries(item, ct), OpenPeekLineAsync);

    /// <summary>A click in that list: opens the zip/folder (a zip from a folder on the PC gets its copy first) at that file or folder.</summary>
    private async Task OpenPeekLineAsync(LimboFiles.Core.Archives.PeekLine line)
    {
        if (SelectedItem is not { CanBrowse: true }) return;
        await BrowseSelected();
        Contents?.Reveal(line.Path, line.IsFolder);
    }

    /// <summary>
    /// A zip (or 7z, rar…) shown from e.g. Downloads: to open it inside LIMBOFILES — browse, preview and drag files
    /// straight into other apps — LIMBOFILES takes a verified copy of just that archive (the original stays where it
    /// is) and opens the copy like any stored archive. A copy taken earlier is reused.
    /// </summary>
    internal async Task OpenLinkedArchiveAsync(string path)
    {
        var stored = FindStoredCopy(path);
        if (stored is null)
        {
            await ImportPathsAsync([path], ImportMode.Copy);
            stored = FindStoredCopy(path);
            if (stored is null) return; // the import already explained what went wrong
            _log.Info($"Took a copy of '{path}' to open it inside LIMBOFILES.");
        }
        // The stored copy replaces the tile of the original in the library.
        foreach (var vm in Items.Where(i => i.Item.Kind == ItemKind.LinkedFile && SamePath(i.Item.SourcePath, path)).ToList())
        {
            Items.Remove(vm);
            QuickResults.Remove(vm);
        }
        RefreshDerived();
        Contents = null;
        SelectedItem = stored;
        if (stored.CanBrowse) await BrowseSelected();
        StatusMessage = $"Opened “{stored.Name}” — the original stays in {Path.GetFileName(Path.GetDirectoryName(path))}";
    }

    /// <summary>A stored copy of this exact file (same place and size), if LIMBOFILES already has one.</summary>
    private ItemViewModel? FindStoredCopy(string path)
    {
        long size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch
        {
            return null;
        }
        return Items.LastOrDefault(i => i.IsStored && i.Item.Kind == ItemKind.File && i.Item.State == ItemState.Ready
                                        && i.Item.SizeBytes == size && SamePath(i.Item.SourcePath, path));
    }

    /// <summary>Enter / double-click on an item: browse archives and folders, preview images.</summary>
    [RelayCommand]
    private async Task ActivateSelected()
    {
        if (SelectedItem is { CanBrowse: true }) await BrowseSelected();
        else if (SelectedItem is { CanPreview: true }) PreviewSelected();
    }

    internal void CloseContents()
    {
        var owner = Contents?.Owner;
        Contents = null;
        if (owner is not null && Items.Contains(owner)) SelectedItem = owner; // a folder opened from the sidebar isn't in the item list
        RefreshDerived();
    }


    /// <summary>Extracts entries (null = everything) with progress, a size warning and Cancel.</summary>
    internal async Task ExtractAsync(ContentsViewModel contents, IReadOnlyCollection<string>? selection)
    {
        if (IsBusy) return;
        var item = _vault.Items.Get(contents.Owner.Id);
        if (item is null) return;

        ExtractionPlan plan;
        try
        {
            plan = _vault.Archives.Plan(item, selection);
        }
        catch (ArchiveException ex)
        {
            _dialogs.ShowError("Can't extract", ex.Message);
            return;
        }

        if (plan.FileCount == 0)
        {
            StatusMessage = plan.AlreadyExtracted > 0 ? "Already extracted" : "Nothing to extract (blocked files are never extracted)";
            return;
        }
        if (plan.DeclaredBytes > _vault.Archives.Limits.WarnTotalBytes && !_dialogs.Confirm("Extract a lot of data?",
                $"This will extract {plan.FileCount:N0} files ({SizeFormatter.Format(plan.DeclaredBytes)}) into LIMBOFILES' own storage.\n\nContinue?"))
            return;

        _importCts = new CancellationTokenSource();
        IsBusy = true;
        CanCancel = true;
        ProgressMax = plan.FileCount;
        ProgressValue = 0;
        ProgressText = $"Extracting 0 / {plan.FileCount}";
        var progress = new Progress<ExtractProgress>(p =>
        {
            if (!IsBusy) return;
            ProgressValue = p.Done;
            ProgressText = $"Extracting {p.Done} / {p.Total}";
        });

        ExtractionResult? result = null;
        try
        {
            var token = _importCts.Token;
            result = await Task.Run(() => _vault.Archives.ExtractAsync(item, selection, progress, token));
        }
        catch (ArchiveException ex)
        {
            _dialogs.ShowError("Can't extract", ex.Message);
        }
        catch (Exception ex)
        {
            _log.Error($"Extraction from {item.Id} failed", ex);
            _dialogs.ShowError("Extraction failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
            CanCancel = false;
            ProgressText = "";
            _importCts.Dispose();
            _importCts = null;
        }

        await contents.ReloadAsync();
        RefreshDerived();
        if (result is null) return;

        StatusMessage = $"Extracted {result.Extracted:N0} file{(result.Extracted == 1 ? "" : "s")} ({SizeFormatter.Format(result.BytesWritten)})"
                        + (result.Blocked > 0 ? $" · {result.Blocked} blocked file{(result.Blocked == 1 ? "" : "s")} skipped" : "")
                        + (result.Cancelled ? " · cancelled" : "");
        if (result.Problems.Count > 0)
        {
            var more = result.Problems.Count > 15 ? $"\n…and {result.Problems.Count - 15} more (see the LIMBOFILES log)." : "";
            _dialogs.ShowWarning(result.Extracted > 0 ? "Some files need attention" : "Nothing was extracted",
                string.Join("\n", result.Problems.Take(15).Select(p => "• " + p)) + more);
        }
    }

    internal async Task ClearExtractedAsync(ContentsViewModel contents)
    {
        var item = _vault.Items.Get(contents.Owner.Id);
        if (item is null || item.ExtractedBytes == 0 && !contents.HasExtracted) return;
        if (!_dialogs.Confirm("Remove extracted files?",
                $"All files extracted from \"{item.OriginalName}\" ({SizeFormatter.Format(item.ExtractedBytes)}) will be deleted from LIMBOFILES.\n\n" +
                "The archive itself stays, so you can extract them again any time.", destructive: true))
            return;
        try
        {
            var freed = await Task.Run(() => _vault.Archives.ClearExtracted(item));
            StatusMessage = $"Removed extracted files ({SizeFormatter.Format(freed)} freed)";
        }
        catch (Exception ex)
        {
            _log.Error($"Clearing extracted files of {item.Id} failed", ex);
            _dialogs.ShowError("Couldn't remove extracted files", ex.Message);
        }
        await contents.ReloadAsync();
        RefreshDerived();
    }

    private bool _indexing;

    /// <summary>Reads the file lists of new archives in the background so search can find files inside them.</summary>
    private async Task IndexPendingArchivesAsync()
    {
        if (_indexing) return;
        _indexing = true;
        try
        {
            foreach (var vm in Items.Where(i => i.Item is { IsArchive: true, IndexState: IndexState.None, State: ItemState.Ready }).ToList())
            {
                try
                {
                    await Task.Run(() => _vault.Archives.Index(vm.Item));
                }
                catch (Exception)
                {
                    // Recorded on the item (shown as "Unreadable archive").
                }
                if (_vault.Items.Get(vm.Id) is { } fresh) vm.Item = fresh;
            }
        }
        finally
        {
            _indexing = false;
        }
        if (IsSearching)
        {
            _searchEntryMatches = FindEntryMatches(SearchText);
            RefreshView();
        }
    }

    public async Task InitializeAsync(string[] startupFiles)
    {
        IsBusy = true;
        ProgressText = "Opening vault…";
        try
        {
            var (report, items) = await Task.Run(() =>
            {
                var r = _vault.Recovery.Run();
                return (r, _vault.Items.GetAll());
            });

            foreach (var item in items) Items.Add(new ItemViewModel(item, _thumbnails));
            RefreshDerived();

            if (report.HasMessages)
                _dialogs.ShowInfo("LIMBOFILES checked its vault", string.Join("\n\n", report.Messages.Take(12)));
        }
        catch (Exception ex)
        {
            _log.Error("Initialisation failed", ex);
            _dialogs.ShowError("LIMBOFILES", $"LIMBOFILES couldn't load its vault.\n\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }

        _ = IndexPendingArchivesAsync();
        LoadFavourites();
        UpdateLocationDetails();
        if (_startupNotice is { } notice) _dialogs.ShowWarning("Storage location not available", notice);
        StartCleanupSchedule();
        LoadLinkedFolders();
        _ = RefreshLinkedItemsAsync(); // files from e.g. Downloads join the library
        await LoadSessionsAsync();
        if (startupFiles.Length > 0) await ImportPathsAsync(startupFiles, ImportMode.Copy);
        await RunCleanupAsync(manual: false);
    }

    [RelayCommand(CanExecute = nameof(CanStartImport))]
    private async Task ImportFilesAsync()
    {
        var files = _dialogs.PickFiles("Import files into LIMBOFILES (originals stay where they are)");
        if (files is { Length: > 0 }) await ImportPathsAsync(files, ImportMode.Copy);
    }

    [RelayCommand(CanExecute = nameof(CanStartImport))]
    private async Task MoveFilesAsync()
    {
        var files = _dialogs.PickFiles("Move files into LIMBOFILES (originals go to the Recycle Bin)");
        if (files is { Length: > 0 }) await ImportPathsAsync(files, ImportMode.Move);
    }

    [RelayCommand(CanExecute = nameof(CanStartImport))]
    private async Task ImportFoldersAsync()
    {
        var folders = _dialogs.PickFolders("Import folders into LIMBOFILES (originals stay where they are)");
        if (folders is { Length: > 0 }) await ImportPathsAsync(folders, ImportMode.Copy);
    }

    private bool CanStartImport() => !IsBusy;

    [RelayCommand]
    private void CancelImport() => _importCts?.Cancel();

    /// <summary>Imports files from the file dialog, drag-and-drop or the command line.</summary>
    public async Task ImportPathsAsync(IReadOnlyList<string> paths, ImportMode mode)
    {
        if (paths.Count == 0) return;
        if (IsBusy)
        {
            _dialogs.ShowInfo("LIMBOFILES is busy", "Please wait until the current import has finished.");
            return;
        }

        if (mode == ImportMode.Move && !_dialogs.Confirm("Move into LIMBOFILES?",
                $"{paths.Count} item{(paths.Count == 1 ? "" : "s")} will be copied into LIMBOFILES.\n\n" +
                "After LIMBOFILES has verified each copy, the original is sent to the Recycle Bin. " +
                "Files on network drives have no Recycle Bin and are deleted instead.\n\nContinue?"))
            return;

        _importCts = new CancellationTokenSource();
        IsBusy = true;
        CanCancel = true;
        ProgressMax = paths.Count;
        ProgressValue = 0;
        ProgressText = $"Importing 0 / {paths.Count}";
        StatusMessage = "";

        var progress = new Progress<ImportProgress>(p =>
        {
            if (!IsBusy) return;
            ProgressValue = p.Completed;
            ProgressText = $"Importing {p.Completed} / {p.Total}";
        });

        IReadOnlyList<ImportOutcome> results;
        try
        {
            var token = _importCts.Token;
            results = await Task.Run(() => _vault.Import.ImportAsync(paths, mode, progress, token));
        }
        catch (Exception ex)
        {
            _log.Error("Import batch failed", ex);
            _dialogs.ShowError("Import failed", ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
            CanCancel = false;
            ProgressText = "";
            _importCts.Dispose();
            _importCts = null;
        }

        ItemViewModel? last = null;
        foreach (var result in results)
        {
            if (result.Item is null) continue;
            last = new ItemViewModel(result.Item, _thumbnails);
            Items.Add(last);
        }
        RefreshDerived();
        if (last is not null && _view.Contains(last)) SelectedItem = last;
        _ = IndexPendingArchivesAsync();

        var imported = results.Count(r => r.Item is not null);
        var cancelled = results.Count(r => r.Status == ImportStatus.Skipped && r.Message?.StartsWith("Cancelled") == true);
        StatusMessage = imported == 0 ? "Nothing imported" : $"Imported {imported} item{(imported == 1 ? "" : "s")}";
        if (cancelled > 0) StatusMessage += $" · {cancelled} cancelled";

        var problems = results
            .Where(r => r.Status is ImportStatus.Failed or ImportStatus.ImportedSourceKept or ImportStatus.ImportedWithNotes
                        || (r.Status == ImportStatus.Skipped && r.Message?.StartsWith("Cancelled") != true))
            .ToList();
        if (problems.Count > 0)
        {
            var lines = problems.Take(15).Select(p => $"• {Path.GetFileName(p.SourcePath)} — {p.Message}");
            var more = problems.Count > 15 ? $"\n…and {problems.Count - 15} more (see the LIMBOFILES log)." : "";
            _dialogs.ShowWarning(
                imported > 0 ? "Some items need attention" : "Nothing was imported",
                string.Join("\n", lines) + more);
        }
    }

    // ===================== Save / Delete / Empty =====================

    private bool IsAppRunning(WorkspaceSession session) =>
        session.ProcessId is { } pid && AppAssociations.IsRunning(pid, session.StartedUtc);

    // ===================== Multi-select =====================

    /// <summary>All selected items (Ctrl/Shift+click, Ctrl+A). <see cref="SelectedItem"/> is the first of them.</summary>
    public IReadOnlyList<ItemViewModel> SelectedItems { get; private set; } = [];

    public bool IsMultiSelect => SelectedItems.Count > 1;

    public string MultiSelectionTitle => $"{SelectedItems.Count} items selected";

    public string MultiSelectionInfo
    {
        get
        {
            var bytes = SelectedItems.Sum(i => i.Item.TotalStoredBytes);
            var kinds = SelectedItems.GroupBy(i => i.TypeLabel).OrderByDescending(g => g.Count())
                .Select(g => $"{g.Count()} × {g.Key}").Take(4);
            return $"{SizeFormatter.Format(bytes)} · {string.Join(", ", kinds)}";
        }
    }

    internal void SetSelectedItems(IReadOnlyList<ItemViewModel> items)
    {
        SelectedItems = items;
        OnPropertyChanged(nameof(SelectedItems));
        OnPropertyChanged(nameof(IsMultiSelect));
        OnPropertyChanged(nameof(MultiSelectionTitle));
        OnPropertyChanged(nameof(MultiSelectionInfo));
        SaveSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        CompareSelectedCommand.NotifyCanExecuteChanged();
        KeepCopySelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(DeleteSelectedLabel));
        RefreshOpenTarget();
    }

    /// <summary>The items an action applies to: the whole selection, or just the current item.</summary>
    private IReadOnlyList<ItemViewModel> ActionItems =>
        SelectedItems.Count > 1 ? SelectedItems : SelectedItem is { } item ? [item] : [];

    private static bool IsComparable(ItemViewModel item) =>
        item.IsAvailable && item.CanPreview
        && (CompareWindow.CanCompare(item.Item.Extension) || ModelCompareWindow.CanCompare(item.Item.Extension));

    private static bool AreModels(ItemViewModel a, ItemViewModel b) =>
        ModelCompareWindow.CanCompare(a.Item.Extension) && ModelCompareWindow.CanCompare(b.Item.Extension);

    /// <summary>
    /// Side-by-side comparison of two selected pictures (images, SVGs, PDF/AI pages), two text/code files,
    /// or two 3D models with one shared camera (originals, read-only).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCompareSelected))]
    private void CompareSelected()
    {
        if (!CanCompareSelected()) return;
        var (left, right) = (SelectedItems[0], SelectedItems[1]);
        if (AreModels(left, right))
        {
            ModelItem Model(ItemViewModel i) => new(i.Name, i.Item.Extension, i.SizeBytes,
                () => new LimboFiles.Core.Models3D.SingleFileModelSource(FilePathOf(i.Item)),
                () => _ = OpenWithAsync(i.Item, null, useDefault: true));
            _dialogs.ShowModelCompare(Model(left), Model(right), ModelOptions());
            return;
        }
        CompareSource Source(ItemViewModel i) => new(i.Name, FilePathOf(i.Item), i.SizeBytes);
        _dialogs.ShowCompare(Source(left), Source(right));
    }

    private bool CanCompareSelected() => SelectedItems.Count == 2 && SelectedItems.All(IsComparable)
        && (CompareWindow.CanCompare(SelectedItems[0].Item.Extension, SelectedItems[1].Item.Extension)
            || AreModels(SelectedItems[0], SelectedItems[1]));

    /// <summary>Saves several items into one folder; afterwards offers to remove the ones that were saved completely.</summary>
    private async Task SaveManyAsync(IReadOnlyList<ItemViewModel> owners)
    {
        if (IsBusy) return;
        var folder = PickSaveFolder($"Save {owners.Count} items to…");
        if (folder is null) return;

        _importCts = new CancellationTokenSource();
        IsBusy = true;
        CanCancel = true;
        ProgressMax = owners.Count;
        ProgressValue = 0;
        var saved = new List<ItemViewModel>();
        var problems = new List<string>();
        long bytes = 0;
        var cancelled = false;
        try
        {
            foreach (var owner in owners)
            {
                if (_importCts.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                ProgressText = $"Saving and verifying {ProgressValue + 1} / {owners.Count}";
                if (_vault.Items.Get(owner.Id) is not { State: ItemState.Ready } item)
                {
                    problems.Add($"{owner.Name}: not available right now");
                    ProgressValue++;
                    continue;
                }
                try
                {
                    var token = _importCts.Token;
                    var result = await Task.Run(() => _vault.Export.SaveItemAsync(item, null, folder, null, token));
                    bytes += result.Bytes;
                    if (result.IsComplete) saved.Add(owner);
                    else problems.AddRange(result.Problems.Select(p => $"{owner.Name}: {p}"));
                    if (result.Cancelled) cancelled = true;
                    if (_vault.Items.Get(item.Id) is { } fresh) owner.Item = fresh;
                }
                catch (Exception ex)
                {
                    _log.Error($"Saving '{owner.Name}' failed", ex);
                    problems.Add($"{owner.Name}: {ImportService.Describe(ex)}");
                }
                ProgressValue++;
                if (cancelled) break;
            }
        }
        finally
        {
            IsBusy = false;
            CanCancel = false;
            ProgressText = "";
            _importCts.Dispose();
            _importCts = null;
        }

        var shortName = Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder;
        StatusMessage = $"Saved {saved.Count} of {owners.Count} items to “{shortName}” ({SizeFormatter.Format(bytes)}, verified)" + (cancelled ? " · cancelled" : "");
        if (problems.Count > 0 || cancelled)
        {
            _dialogs.ShowWarning(saved.Count > 0 ? "Not everything was saved" : "Nothing was saved",
                string.Join("\n", problems.Take(12).Select(p => "• " + p)) + (cancelled ? "\n• Cancelled — items saved before that are complete and verified." : "") +
                "\n\nNothing was removed from LIMBOFILES.");
            return;
        }
        if (_dialogs.Confirm("Saved — also remove them from LIMBOFILES?",
                $"All {saved.Count} items were saved and verified in:\n{folder}\n\n" +
                "Do you also want to remove LIMBOFILES' copies now?\n\nYes = remove them from LIMBOFILES (the saved copies stay)\nNo = keep them in LIMBOFILES as well", destructive: true))
            await DeleteItemsAsync(saved, confirm: false);
    }

    [RelayCommand(CanExecute = nameof(CanSaveSelected))]
    private async Task SaveSelected()
    {
        if (Contents is null && SelectedItems.Count > 1)
        {
            await SaveManyAsync(SelectedItems.ToList());
            return;
        }
        if (Contents is { } contents)
        {
            // Inside the contents browser Ctrl+S saves the selected files, not the whole archive/folder.
            if (contents.SaveSelectedCommand.CanExecute(null)) await contents.SaveSelectedCommand.ExecuteAsync(null);
            return;
        }
        if (SelectedItem is { } item) await SaveAsync(item, null);
    }

    private bool CanSaveSelected() => !IsBusy && ActionItems.Count > 0 && ActionItems.All(i => i.IsAvailable && i.IsStored);

    /// <summary>Files shown from e.g. Downloads: "Keep a copy" stores them in LIMBOFILES (they also stay where they are).</summary>
    [RelayCommand(CanExecute = nameof(CanKeepCopySelected))]
    private Task KeepCopySelected() =>
        ImportPathsAsync(ActionItems.Where(i => i.IsLinked && i.Item.SourcePath is not null).Select(i => i.Item.SourcePath!).ToList(), ImportMode.Copy);

    private bool CanKeepCopySelected() => !IsBusy && ActionItems.Count > 0 && ActionItems.All(i => i.IsLinked);

    /// <summary>The delete button's text: stored items leave LIMBOFILES; shown files go to the Recycle Bin.</summary>
    public string DeleteSelectedLabel => ActionItems.Count > 0 && ActionItems.All(i => i.IsLinked) ? "Recycle Bin" : "Delete";

    /// <summary>Settings → Saving: choose the folder the Save dialog starts in.</summary>
    internal bool PickDefaultSaveFolder()
    {
        var folder = _dialogs.PickFolder("Folder that “Save to folder…” starts in", Settings.LastSaveFolder);
        if (folder is null) return false;
        if (_vault.Paths.Contains(folder))
        {
            _dialogs.ShowWarning("Choose another folder", "That folder is inside LIMBOFILES' own storage. Pick a folder outside it.");
            return false;
        }
        UpdateSettings(s => s with { LastSaveFolder = folder });
        return true;
    }

    private string? PickSaveFolder(string title)
    {
        var folder = _dialogs.PickFolder(title, Settings.LastSaveFolder);
        if (folder is null) return null;
        if (_vault.Paths.Contains(folder))
        {
            _dialogs.ShowWarning("Choose another folder", "That folder is inside LIMBOFILES' own storage. Pick a folder outside it, e.g. in Documents or on another drive.");
            return null;
        }
        UpdateSettings(s => s with { LastSaveFolder = folder });
        return folder;
    }

    /// <summary>
    /// Save: a verified copy of the item (or of the selected files inside it) goes to a folder the user picks.
    /// Afterwards — and only when everything was saved — the user may choose to remove LIMBOFILES' copy.
    /// </summary>
    internal async Task SaveAsync(ItemViewModel owner, IReadOnlyCollection<string>? entryPaths)
    {
        if (IsBusy || _vault.Items.Get(owner.Id) is not { } item) return;
        var what = entryPaths is null ? $"“{item.OriginalName}”"
            : entryPaths.Count == 1 ? $"“{entryPaths.First()[(entryPaths.First().LastIndexOf('/') + 1)..]}”"
            : $"{entryPaths.Count} selected items";
        var folder = PickSaveFolder($"Save {what} to…");
        if (folder is null) return;

        _importCts = new CancellationTokenSource();
        IsBusy = true;
        CanCancel = true;
        ProgressValue = 0;
        ProgressMax = 1;
        ProgressText = "Saving…";
        var progress = new Progress<ExportProgress>(p =>
        {
            if (!IsBusy) return;
            ProgressMax = Math.Max(1, p.Total);
            ProgressValue = p.Done;
            ProgressText = $"Saving and verifying {p.Done} / {p.Total}";
        });

        ExportResult result;
        try
        {
            var token = _importCts.Token;
            result = await Task.Run(() => _vault.Export.SaveItemAsync(item, entryPaths, folder, progress, token));
        }
        catch (Exception ex)
        {
            _log.Error($"Saving '{item.OriginalName}' failed", ex);
            _dialogs.ShowError("Couldn't save", ImportService.Describe(ex));
            return;
        }
        finally
        {
            IsBusy = false;
            CanCancel = false;
            ProgressText = "";
            _importCts.Dispose();
            _importCts = null;
        }

        if (_vault.Items.Get(item.Id) is { } fresh) owner.Item = fresh;
        var where = result.SavedPaths.Count == 1 ? result.SavedPaths[0] : folder;
        if (!result.IsComplete)
        {
            StatusMessage = result.Files > 0 ? $"Saved {result.Files} file{(result.Files == 1 ? "" : "s")} to {folder} — some need attention" : "Nothing was saved";
            var lines = result.Problems.Take(12).Select(p => "• " + p).ToList();
            if (result.Cancelled) lines.Add("• Cancelled — files saved before that are complete and verified.");
            _dialogs.ShowWarning(result.Files > 0 ? "Not everything was saved" : "Nothing was saved",
                string.Join("\n", lines) + "\n\nNothing was removed from LIMBOFILES.");
            return;
        }

        StatusMessage = $"Saved {what} to “{(Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } shortName ? shortName : folder)}” ({SizeFormatter.Format(result.Bytes)}, verified)";
        if (entryPaths is not null) return; // part of an item: the item itself stays

        if (_dialogs.Confirm("Saved — also remove it from LIMBOFILES?",
                $"{what} was saved and verified:\n{where}\n\n" +
                "Do you also want to remove LIMBOFILES' copy now?\n\nYes = remove it from LIMBOFILES (the saved copy stays where you saved it)\nNo = keep it in LIMBOFILES as well", destructive: true))
            await DeleteItemsAsync([owner], confirm: false);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private Task DeleteSelectedAsync() => DeleteItemsAsync(ActionItems, confirm: true);

    private bool CanDeleteSelected() => ActionItems.Count > 0 && !IsBusy;

    /// <summary>Deletes items together with their working copies that are safe to remove; shows exactly what happens first.</summary>
    private async Task DeleteItemsAsync(IReadOnlyList<ItemViewModel> items, bool confirm)
    {
        if (IsBusy || items.Count == 0) return;
        // Files shown from e.g. Downloads are the user's own files: they go to the Recycle Bin (asked separately).
        var linked = items.Where(i => i.IsLinked).ToList();
        if (linked.Count > 0)
        {
            await DeleteLinkedItemsAsync(linked);
            items = items.Where(i => i.IsStored).ToList();
            if (items.Count == 0) return;
        }
        RemovalPlan plan;
        try
        {
            plan = await _vault.Removal.PlanDeleteAsync(items.Select(i => i.Id).ToList(), IsAppRunning);
        }
        catch (Exception ex)
        {
            _log.Error("Planning a delete failed", ex);
            _dialogs.ShowError("Couldn't delete", ex.Message);
            return;
        }
        if (plan.Items.Count == 0) return;

        var name = plan.Items.Count == 1 ? $"“{plan.Items[0].OriginalName}”" : $"{plan.Items.Count} items";
        var removed = plan.RemovedSessions;
        var kept = plan.KeptSessions;
        var message = $"{name} ({SizeFormatter.Format(plan.Items.Sum(i => i.SizeBytes))}) will be permanently deleted from LIMBOFILES.";
        if (plan.Items.Count > 1)
            message += "\n" + string.Join("", plan.Items.Take(8).Select(i => $"\n   {i.OriginalName}")) +
                       (plan.Items.Count > 8 ? $"\n   …and {plan.Items.Count - 8} more" : "");
        var extracted = plan.Items.Sum(i => i.ExtractedBytes);
        var details = "";
        if (extracted > 0) details += $"\n• Everything extracted from it ({SizeFormatter.Format(extracted)}) goes too.";
        if (removed.Count > 0)
            details += $"\n• {removed.Count} working cop{(removed.Count == 1 ? "y" : "ies")} without changes ({SizeFormatter.Format(plan.SessionBytes)}) {(removed.Count == 1 ? "is" : "are")} removed too.";
        foreach (var s in kept.Take(6))
        {
            details += s.KeepReason switch
            {
                SessionKeepReason.UnimportedChanges => $"\n• KEPT: the working copy “{s.Session.DisplayName}” has edits that were never imported or saved — resolve it under Sessions.",
                SessionKeepReason.AppRunning => $"\n• KEPT: the working copy “{s.Session.DisplayName}” is still open in {s.Session.AppName}.",
                _ => "",
            };
        }
        if (kept.Count > 6) details += $"\n• …and {kept.Count - 6} more working copies are kept.";
        if (details.Length > 0) message += "\n" + details;
        message += "\n\nThis can't be undone. Files outside LIMBOFILES are not affected.";

        if (confirm && !_dialogs.Confirm("Delete from LIMBOFILES?", message, destructive: true)) return;
        await ExecuteRemovalAsync(plan, "Deleting…");
    }

    [RelayCommand(CanExecute = nameof(CanEmpty))]
    private async Task EmptyLimboFiles()
    {
        if (IsBusy) return;
        IsBusy = true;
        ProgressText = "Checking working copies…";
        EmptyRequest request;
        try
        {
            var keep = await _vault.Removal.PlanEmptyAsync(keepPinned: true, IsAppRunning);
            var all = await _vault.Removal.PlanEmptyAsync(keepPinned: false, IsAppRunning);
            request = new EmptyRequest(keep, all);
        }
        catch (Exception ex)
        {
            _log.Error("Planning Empty LIMBOFILES failed", ex);
            _dialogs.ShowError("Couldn't empty LIMBOFILES", ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }

        foreach (var vm in Sessions) // the planning scan refreshed every working copy
            vm.Update(WorkspaceService.Summarize(_vault.Sessions.GetFiles(vm.Id)), _vault.Sessions.GetFiles(vm.Id));
        if (_dialogs.ShowEmpty(request) is not { } plan) return;
        await ExecuteRemovalAsync(plan, "Emptying LIMBOFILES…");
        if (SettingsPage is { } page) _ = page.RefreshStorageAsync();
    }

    private bool CanEmpty() => !IsBusy;

    private async Task ExecuteRemovalAsync(RemovalPlan plan, string text)
    {
        IsBusy = true;
        ProgressValue = 0;
        ProgressMax = Math.Max(1, plan.Items.Count + plan.Sessions.Count);
        ProgressText = text;
        var progress = new Progress<ExportProgress>(p =>
        {
            if (!IsBusy) return;
            ProgressValue = p.Done;
        });
        foreach (var s in plan.RemovedSessions) _sessionWatcher?.Unwatch(s.Session.Id);

        RemovalResult result;
        try
        {
            result = await Task.Run(() => _vault.Removal.ExecuteAsync(plan, IsAppRunning, progress));
        }
        catch (Exception ex)
        {
            _log.Error("Removing items failed", ex);
            _dialogs.ShowError("Couldn't delete everything", ex.Message);
            await ReloadAfterRemovalAsync();
            return;
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }

        await ReloadAfterRemovalAsync();
        var deleted = result.DeletedItemIds.Count;
        StatusMessage = $"Deleted {deleted} item{(deleted == 1 ? "" : "s")}" +
                        (result.RemovedSessionIds.Count > 0 ? $" and {result.RemovedSessionIds.Count} working cop{(result.RemovedSessionIds.Count == 1 ? "y" : "ies")}" : "") +
                        $" · {SizeFormatter.Format(result.BytesFreed)} freed" +
                        (result.KeptSessionIds.Count > 0 ? $" · {result.KeptSessionIds.Count} working cop{(result.KeptSessionIds.Count == 1 ? "y" : "ies")} kept (see Sessions)" : "");
        if (result.Problems.Count > 0)
            _dialogs.ShowWarning("Some things couldn't be deleted",
                string.Join("\n", result.Problems.Take(12).Select(p => "• " + p)) + "\n\nLIMBOFILES will try again the next time it starts.");
        UpdateLocationDetails();
    }

    /// <summary>Brings the item and session lists in line with the database after a delete.</summary>
    private async Task ReloadAfterRemovalAsync()
    {
        foreach (var vm in Items.ToList())
        {
            if (vm.IsLinked) continue; // files shown from e.g. Downloads aren't in the database
            if (_vault.Items.Get(vm.Id) is { } current)
            {
                if (current != vm.Item) vm.Item = current;
                continue;
            }
            Items.Remove(vm);
            QuickResults.Remove(vm);
            if (SelectedItem == vm) SelectedItem = null;
        }
        foreach (var vm in Sessions.ToList())
        {
            if (_vault.Sessions.Get(vm.Id) is not null) continue;
            _sessionWatcher?.Unwatch(vm.Id);
            Sessions.Remove(vm);
        }
        foreach (var vm in Sessions.ToList()) await ScanSessionAsync(vm.Id);
        RefreshWorkspaceInfo();
        RefreshDerived();
    }

    /// <summary>Saves the changed and new files of a working copy to a permanent folder (structure kept).</summary>
    [RelayCommand]
    private async Task SaveSessionChanges(string? sessionId)
    {
        if (FindSession(sessionId) is not { } vm || IsBusy) return;
        await ScanSessionAsync(vm.Id);
        var files = _vault.Sessions.GetFiles(vm.Id)
            .Where(f => f.Status is SessionFileStatus.Modified or SessionFileStatus.New)
            .Select(f => f.RelativePath).ToList();
        if (files.Count == 0)
        {
            StatusMessage = "Nothing changed in this working copy";
            return;
        }
        var folder = PickSaveFolder($"Save the {(files.Count == 1 ? "changed file" : $"{files.Count} changed files")} of “{vm.Title}” to…");
        if (folder is null) return;

        IsBusy = true;
        ProgressText = "Saving…";
        ExportResult result;
        try
        {
            result = await _vault.Export.SaveFilesAsync(_vault.Workspace.SessionPath(vm.Session), files, folder);
            var savedOk = files.Where(f => !result.Problems.Any(p => p.StartsWith(f + ":", StringComparison.OrdinalIgnoreCase))).ToList();
            if (result.Files > 0) _vault.Workspace.MarkSaved(vm.Id, savedOk);
        }
        catch (Exception ex)
        {
            _log.Error($"Saving session {vm.Id} failed", ex);
            _dialogs.ShowError("Couldn't save", ImportService.Describe(ex));
            return;
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }

        await ScanSessionAsync(vm.Id);
        StatusMessage = $"Saved {result.Files} file{(result.Files == 1 ? "" : "s")} to “{Path.GetFileName(folder.TrimEnd('\\'))}” (verified)";
        if (!result.IsComplete)
            _dialogs.ShowWarning("Not everything was saved", string.Join("\n", result.Problems.Take(12).Select(p => "• " + p)));
    }
    // ===================== Pins =====================

    public string SelectedPinLabel => SelectedItem?.IsPinned == true ? "Unpin" : "Pin";

    [RelayCommand(CanExecute = nameof(CanTogglePinSelected))]
    private void TogglePinSelected()
    {
        if (SelectedItem is { } item) TogglePin(item);
    }

    private bool CanTogglePinSelected() => SelectedItem is { IsStored: true }; // pins are stored with the item; shown files can't be pinned

    private void TogglePin(ItemViewModel item)
    {
        var pinned = !item.IsPinned;
        try
        {
            _vault.Items.SetPinned(item.Id, pinned);
        }
        catch (Exception ex)
        {
            _log.Error($"Could not change pin for {item.Id}", ex);
            _dialogs.ShowError("Couldn't pin", ex.Message);
            return;
        }
        item.Item = item.Item with { IsPinned = pinned };
        StatusMessage = pinned ? $"Pinned \"{item.Name}\" to the quick menu" : $"Unpinned \"{item.Name}\"";
        OnPropertyChanged(nameof(SelectedPinLabel));
    }

    // ===================== Favorites (star) =====================

    /// <summary>Starred items that aren't in a group, A–Z: listed below the groups in the sidebar's Favorites.</summary>
    public IReadOnlyList<ItemViewModel> FavoriteItems { get; private set; } = [];

    /// <summary>The user's folders inside Favorites, in their order.</summary>
    public IReadOnlyList<FavoriteGroupViewModel> FavoriteGroups { get; private set; } = [];

    public bool HasFavorites => FavoriteItems.Count > 0 || FavoriteGroups.Count > 0;

    /// <summary>Names of the groups, for the "Favorite group" menus.</summary>
    internal IReadOnlyList<string> FavoriteGroupNames => Settings.FavoriteGroups.Select(g => g.Name).ToList();

    private static string FavoriteKey(ItemViewModel item) =>
        item.IsLinked ? FavoriteKeys.ForPath(item.Item.SourcePath ?? "") : FavoriteKeys.ForItem(item.Id);

    /// <summary>The group a favourite is in, or null.</summary>
    internal string? FavoriteGroupOf(ItemViewModel item)
    {
        var key = FavoriteKey(item);
        return Settings.FavoriteGroups.FirstOrDefault(g => g.Members.Any(m => FavoriteKeys.Same(m, key)))?.Name;
    }

    /// <summary>
    /// The + next to "Favorites", "New group…" in the menus and the "new group" drop zone. The parameter (one item or a
    /// list) is moved into the new group.
    /// </summary>
    [RelayCommand]
    private void NewFavoriteGroup(object? parameter)
    {
        var items = AsItems(parameter);
        var name = _dialogs.Ask("New group",
            items.Count switch
            {
                0 => "Groups keep Favorites tidy. Drag favourites onto a group, or right-click them.",
                1 => $"“{items[0].Name}” goes into the new group.",
                _ => $"These {items.Count} items go into the new group.",
            },
            "", n => FavoriteKeys.GroupNameProblem(n, Settings.FavoriteGroups));
        if (name is null) return;
        UpdateSettings(s => s with { FavoriteGroups = [.. s.FavoriteGroups, new FavoriteGroup(name, [])] });
        if (items.Count > 0)
        {
            MoveToFavoriteGroup(items, name);
            return;
        }
        RefreshFavorites();
        StatusMessage = $"Made the group “{name}” in Favorites";
    }

    private static IReadOnlyList<ItemViewModel> AsItems(object? parameter) => parameter switch
    {
        ItemViewModel item => [item],
        IEnumerable<ItemViewModel> items => items.Distinct().ToList(),
        _ => [],
    };
    [RelayCommand]
    private void RenameFavoriteGroup(FavoriteGroupViewModel? group)
    {
        if (group is null) return;
        var name = _dialogs.Ask("Rename group", "The favourites in it stay where they are.", group.Name,
            n => FavoriteKeys.GroupNameProblem(n, Settings.FavoriteGroups, except: group.Name));
        if (name is null || name == group.Name) return;
        UpdateSettings(s => s with
        {
            FavoriteGroups = s.FavoriteGroups.Select(g => g.Name == group.Name ? g with { Name = name } : g).ToList(),
        });
        RefreshFavorites();
        StatusMessage = $"Renamed the group to “{name}”";
    }

    /// <summary>Removes only the group: its favourites stay in Favorites (ungrouped).</summary>
    [RelayCommand]
    private void DeleteFavoriteGroup(FavoriteGroupViewModel? group)
    {
        if (group is null) return;
        UpdateSettings(s => s with { FavoriteGroups = s.FavoriteGroups.Where(g => g.Name != group.Name).ToList() });
        RefreshFavorites();
        StatusMessage = group.Count == 0
            ? $"Deleted the group “{group.Name}”"
            : $"Deleted the group “{group.Name}” — its {group.Count} favourite(s) are still in Favorites";
    }

    /// <summary>Puts an item in a group (null = no group). An item that isn't a favourite yet gets its star too.</summary>
    internal void MoveToFavoriteGroup(ItemViewModel item, string? group) => MoveToFavoriteGroup([item], group);

    /// <summary>Puts several items in a group at once (dragged or marked ones); items without a star get one.</summary>
    internal void MoveToFavoriteGroup(IReadOnlyList<ItemViewModel> items, string? group)
    {
        foreach (var item in items.Where(i => !i.IsFavorite)) SetFavorite(item, true);
        var moving = items.Where(i => i.IsFavorite).ToList(); // ones that couldn't be starred were already explained
        if (moving.Count == 0) return;
        UpdateSettings(s => s with
        {
            FavoriteGroups = moving.Aggregate(s.FavoriteGroups, (groups, item) => FavoriteKeys.Move(groups, FavoriteKey(item), group)),
        });
        ClearFavoriteMarks();
        RefreshFavorites();
        var what = moving.Count == 1 ? $"“{moving[0].Name}”" : $"{moving.Count} items";
        StatusMessage = group is null ? $"{what} no longer in a group" : $"Moved {what} to “{group}”";
    }

    // ----- Several favourites at once: Ctrl/Shift-click in the sidebar -----

    private ItemViewModel? _favoriteAnchor;

    /// <summary>Favourites in the order the sidebar shows them (items in closed groups are hidden).</summary>
    private List<ItemViewModel> VisibleFavorites =>
        FavoriteGroups.Where(g => g.IsExpanded).SelectMany(g => g.Items).Concat(FavoriteItems).ToList();

    /// <summary>The Ctrl/Shift-clicked favourites, in sidebar order.</summary>
    internal IReadOnlyList<ItemViewModel> MarkedFavorites => VisibleFavorites.Where(i => i.IsFavoriteMarked).ToList();

    /// <summary>Ctrl-click adds/removes one; Shift-click marks everything from the last clicked one up to this one.</summary>
    internal void MarkFavorite(ItemViewModel item, bool extend)
    {
        var visible = VisibleFavorites;
        var from = _favoriteAnchor is { } anchor ? visible.IndexOf(anchor) : -1;
        if (extend && from >= 0)
        {
            var to = visible.IndexOf(item);
            if (to < 0) return;
            for (var i = 0; i < visible.Count; i++) visible[i].IsFavoriteMarked = i >= Math.Min(from, to) && i <= Math.Max(from, to);
        }
        else
        {
            // The first Ctrl-click also marks the favourite that was clicked just before, like Explorer keeps the selection.
            if (!visible.Any(i => i.IsFavoriteMarked) && _favoriteAnchor is { } last && last != item && visible.Contains(last))
                last.IsFavoriteMarked = true;
            item.IsFavoriteMarked = !item.IsFavoriteMarked;
            _favoriteAnchor = item;
        }
        var count = visible.Count(i => i.IsFavoriteMarked);
        StatusMessage = count == 0 ? "" : $"{count} favourite(s) marked — drag them onto a group (or the “new group” spot), or right-click";
    }

    internal void ClearFavoriteMarks()
    {
        foreach (var item in Items.Where(i => i.IsFavoriteMarked)) item.IsFavoriteMarked = false;
        _favoriteAnchor = null;
    }

    /// <summary>True while favourites are being dragged in the sidebar: shows the "new group" drop zone.</summary>
    [ObservableProperty]
    private bool _isDraggingFavorites;
    private void OnFavoriteGroupExpandedChanged(FavoriteGroupViewModel group, bool expanded) =>
        UpdateSettings(s => s with
        {
            FavoriteGroups = s.FavoriteGroups.Select(g => g.Name == group.Name ? g with { Collapsed = !expanded } : g).ToList(),
        });

    [RelayCommand(CanExecute = nameof(CanToggleFavoriteSelected))]
    private void ToggleFavoriteSelected()
    {
        if (SelectedItem is { } item) SetFavorite(item, !item.IsFavorite);
    }

    private bool CanToggleFavoriteSelected() => SelectedItem is not null;

    /// <summary>The star on a tile (or "Remove from Favorites" in the sidebar).</summary>
    [RelayCommand]
    private void ToggleFavoriteItem(ItemViewModel? item)
    {
        if (item is not null) SetFavorite(item, !item.IsFavorite);
    }

    /// <summary>Clicking a favourite in the sidebar shows and selects it in the library.</summary>
    [RelayCommand]
    private void ShowFavorite(ItemViewModel? item)
    {
        ClearFavoriteMarks();
        if (item is not null)
        {
            _favoriteAnchor = item;
            Reveal(item);
        }
    }

    private void SetFavorite(ItemViewModel item, bool favorite)
    {
        try
        {
            if (item.IsLinked)
            {
                // Files shown from a folder aren't in the database: their star is kept by path in the settings.
                if (item.Item.SourcePath is not { } path) return;
                var others = Settings.FavoritePaths.Where(p => !SamePath(p, path)).ToList();
                UpdateSettings(s => s with { FavoritePaths = favorite ? [.. others, path] : others });
            }
            else
            {
                _vault.Items.SetFavorite(item.Id, favorite);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"Could not change the star of {item.Id}", ex);
            _dialogs.ShowError("Couldn't change Favorites", ex.Message);
            return;
        }
        if (!favorite && FavoriteGroupOf(item) is not null) // no longer a favourite → out of its group too
            UpdateSettings(s => s with { FavoriteGroups = FavoriteKeys.Move(s.FavoriteGroups, FavoriteKey(item), null) });
        item.Item = item.Item with { IsFavorite = favorite };
        if (!favorite) item.IsFavoriteMarked = false;
        RefreshFavorites();
        StatusMessage = favorite ? $"Added “{item.Name}” to Favorites" : $"Removed “{item.Name}” from Favorites";
    }

    private bool IsFavoritePath(string? path) => path is not null && Settings.FavoritePaths.Any(p => SamePath(p, path));

    private void RefreshFavorites()
    {
        var starred = Items.Where(i => i.IsFavorite).ToList();
        var placed = new HashSet<ItemViewModel>();
        var groups = new List<FavoriteGroupViewModel>();
        foreach (var g in Settings.FavoriteGroups)
        {
            var members = starred
                .Where(i => !placed.Contains(i) && g.Members.Any(m => FavoriteKeys.Same(m, FavoriteKey(i))))
                .OrderBy(i => i.Name, NaturalStringComparer.Instance).ToList();
            placed.UnionWith(members);
            groups.Add(new FavoriteGroupViewModel(g.Name, members, !g.Collapsed, OnFavoriteGroupExpandedChanged));
        }
        FavoriteGroups = groups;
        FavoriteItems = starred.Where(i => !placed.Contains(i)).OrderBy(i => i.Name, NaturalStringComparer.Instance).ToList();
        OnPropertyChanged(nameof(FavoriteGroups));
        OnPropertyChanged(nameof(FavoriteItems));
        OnPropertyChanged(nameof(HasFavorites));
    }

    // ===================== Rename (F2, right-click, click the name) =====================

    private ItemViewModel? _renameTarget;

    /// <summary>The name in the details panel is an edit box while this is true.</summary>
    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _renameText = "";

    /// <summary>Stored items get a new name in LIMBOFILES; files shown from a folder are renamed on disk.</summary>
    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
    private void RenameSelected()
    {
        if (SelectedItem is not { } item || !CanRename(item)) return;
        _renameTarget = item;
        RenameText = item.Name;
        IsRenaming = true;
    }

    private bool CanRenameSelected() => SelectedItem is { } item && CanRename(item);

    private bool CanRename(ItemViewModel item) => !IsBusy && (item.IsLinked ? item.Item.SourcePath is not null : item.IsAvailable);

    internal void CancelRename()
    {
        IsRenaming = false;
        _renameTarget = null;
    }

    internal async Task CommitRenameAsync()
    {
        if (!IsRenaming) return;
        IsRenaming = false;
        var item = _renameTarget;
        _renameTarget = null;
        if (item is null) return;
        var newName = RenameText.Trim();
        if (newName == item.Name) return;
        if (RenameService.ChangesExtension(item.Name, newName, item.IsFolder) && !ConfirmExtensionChange()) return;

        if (item.IsLinked)
        {
            if (Contents is { } open && open.Owner == item) CloseContents();
            var outcome = _vault.Rename.RenameOnDisk(item.Item.SourcePath!, newName);
            if (!outcome.Renamed)
            {
                ShowRenameProblem(outcome.Message);
                return;
            }
            if (item.IsFavorite) // the star follows the file to its new name
            {
                var oldPath = item.Item.SourcePath!;
                UpdateSettings(s => s with
                {
                    FavoritePaths = [.. s.FavoritePaths.Where(p => !SamePath(p, oldPath)), outcome.NewPath!],
                    FavoriteGroups = FavoriteKeys.Replace(s.FavoriteGroups, FavoriteKeys.ForPath(oldPath), FavoriteKeys.ForPath(outcome.NewPath!)),
                });
            }
            var keepSelection = SelectedItem is not null && SelectedItem != item; // the user already clicked something else
            await RefreshLinkedItemsAsync();
            if (!keepSelection && Items.FirstOrDefault(i => i.IsLinked && SamePath(i.Item.SourcePath, outcome.NewPath)) is { } renamed) SelectedItem = renamed;
            StatusMessage = $"Renamed to “{newName}” in {Path.GetFileName(Path.GetDirectoryName(outcome.NewPath))}";
            return;
        }

        var result = await _vault.Rename.RenameStoredAsync(item.Id, newName);
        if (!result.Renamed)
        {
            ShowRenameProblem(result.Message);
            return;
        }
        if (result.Item is { } fresh) item.Item = fresh;
        RefreshView();
        RefreshDerived();
        StatusMessage = $"Renamed to “{newName}”";
    }

    internal bool ConfirmExtensionChange() => _dialogs.Confirm("Change the extension?",
        "If you change the extension (the part after the dot), the file might not open any more in the apps that used it.\n\nChange it anyway?");

    internal void ShowRenameProblem(string? message) => _dialogs.ShowWarning("Couldn't rename", message ?? "Something went wrong.");

    // ===================== Quick menu (Q) =====================

    private const int QuickRecentCount = 12;
    private const int QuickMaxResults = 40;

    /// <summary>Pinned items first, then the most recent — or search results while typing.</summary>
    public ObservableCollection<ItemViewModel> QuickResults { get; } = [];

    [ObservableProperty] private bool _isQuickMenuOpen;
    [ObservableProperty] private string _quickSearch = "";
    [ObservableProperty] private ItemViewModel? _quickSelected;

    public bool QuickIsEmpty => QuickResults.Count == 0;

    public string QuickEmptyText => string.IsNullOrWhiteSpace(QuickSearch)
        ? "Nothing here yet — import files, or pin your favourites to keep them at the top."
        : $"No item names match “{QuickSearch.Trim()}”. ";

    public string QuickHeader => string.IsNullOrWhiteSpace(QuickSearch)
        ? "PINNED & RECENT"
        : $"{QuickResults.Count} MATCH{(QuickResults.Count == 1 ? "" : "ES")}";

    /// <summary>Asks the window to scroll an item into view after the quick menu picked it.</summary>
    public event EventHandler<ItemViewModel>? RevealRequested;

    partial void OnQuickSearchChanged(string value) => RefreshQuickResults();

    /// <summary>What Enter (Activate), Ctrl+Enter (Open) and Shift+Enter (Reveal) do with the chosen quick-menu item.</summary>
    public enum QuickAction { Activate, Open, Reveal }

    /// <summary>A fresh quick list (pinned and recent, empty search) — used by the in-app menu and the floating one.</summary>
    public void ResetQuickResults()
    {
        QuickSearch = "";
        RefreshQuickResults();
    }

    [RelayCommand]
    private void OpenQuickMenu()
    {
        ResetQuickResults();
        IsQuickMenuOpen = true;
    }

    [RelayCommand]
    private void CloseQuickMenu() => IsQuickMenuOpen = false;

    private void RefreshQuickResults()
    {
        var available = Items.Where(i => i.IsAvailable);
        List<ItemViewModel> results;
        if (string.IsNullOrWhiteSpace(QuickSearch))
        {
            var pinned = available.Where(i => i.IsPinned).OrderBy(i => i.Name, NaturalStringComparer.Instance);
            var recent = available.Where(i => !i.IsPinned).OrderByDescending(i => i.ImportedAtUtc).Take(QuickRecentCount);
            results = pinned.Concat(recent).ToList();
        }
        else
        {
            var contentMatches = FindEntryMatches(QuickSearch);
            results = available.Where(i => ItemQuery.MatchesSearch(i.Item, QuickSearch) || contentMatches.Contains(i.Id))
                .OrderByDescending(i => i.IsPinned).ThenByDescending(i => i.ImportedAtUtc)
                .Take(QuickMaxResults).ToList();
        }

        var keep = QuickSelected;
        QuickResults.Clear();
        foreach (var item in results) QuickResults.Add(item);
        QuickSelected = keep is not null && QuickResults.Contains(keep) ? keep : QuickResults.FirstOrDefault();
        OnPropertyChanged(nameof(QuickIsEmpty));
        OnPropertyChanged(nameof(QuickEmptyText));
        OnPropertyChanged(nameof(QuickHeader));
    }

    public void MoveQuickSelection(int delta)
    {
        if (QuickResults.Count == 0) return;
        var index = QuickSelected is null ? -1 : QuickResults.IndexOf(QuickSelected);
        QuickSelected = QuickResults[Math.Clamp(index + delta, 0, QuickResults.Count - 1)];
    }

    /// <summary>Enter / double-click: open the item inside LIMBOFILES.</summary>
    [RelayCommand]
    private Task QuickActivate() => RunQuickActionFromOverlayAsync(QuickAction.Activate);

    /// <summary>Ctrl+Enter: open with the default Windows app.</summary>
    [RelayCommand]
    private Task QuickOpen() => RunQuickActionFromOverlayAsync(QuickAction.Open);

    /// <summary>Shift+Enter: just select it in the main window.</summary>
    [RelayCommand]
    private Task QuickReveal() => RunQuickActionFromOverlayAsync(QuickAction.Reveal);

    private Task RunQuickActionFromOverlayAsync(QuickAction action)
    {
        if (QuickSelected is not { } item) return Task.CompletedTask;
        IsQuickMenuOpen = false;
        return RunQuickActionAsync(action, item);
    }

    /// <summary>
    /// Acts on a quick-menu item. Activate: zips and folders open on their contents (a zip shown from e.g. Downloads
    /// via a copy of just that zip), images / SVG / PDF / 3D open in the viewer, anything else is selected in the
    /// main window (with "Open in" ready). Open: the default Windows app. Reveal: only select it.
    /// </summary>
    public async Task RunQuickActionAsync(QuickAction action, ItemViewModel item)
    {
        if (!Items.Contains(item)) return;
        Reveal(item);
        switch (action)
        {
            case QuickAction.Activate when item.CanBrowse:
                await BrowseSelected();
                break;
            case QuickAction.Activate when item.CanPreview:
                PreviewSelected();
                break;
            case QuickAction.Open when item.CanOpen:
                await OpenSelected();
                break;
        }
    }

    /// <summary>Ctrl+P: pin or unpin without leaving the quick menu.</summary>
    [RelayCommand]
    private void QuickTogglePin()
    {
        if (QuickSelected is not { } item) return;
        TogglePin(item);
        RefreshQuickResults();
    }

    private void Reveal(ItemViewModel item)
    {
        // Show the library list (not Settings, Sessions or an open zip) so the item is visible.
        if (IsSettingsOpen) CloseSettings();
        if (IsSessionsOpen) IsSessionsOpen = false;
        if (Contents is not null) CloseContents();
        if (!_view.Contains(item))
        {
            SearchText = "";
            SelectedCategory = Categories[0];
        }
        SelectedItem = item;
        RevealRequested?.Invoke(this, item);
    }

    private void RefreshDerived()
    {
        foreach (var category in Categories)
            category.Count = Items.Count(category.Matches);
        RefreshFavorites();

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptySubtitle));
        OnPropertyChanged(nameof(ShowEmptyImport));
        OnPropertyChanged(nameof(CategorySummary));
        OnPropertyChanged(nameof(ItemCountText));
        OnPropertyChanged(nameof(UsedText));
        OnPropertyChanged(nameof(FreeText));
        UpdateActiveLocationDetail();
    }
}
