using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LimboFiles.App.Services;
using LimboFiles.Core;
using LimboFiles.Core.Archives;
using LimboFiles.Core.Linked;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;

namespace LimboFiles.App.ViewModels;

/// <summary>
/// Browses the files and folders inside an archive or folder item — without extracting anything.
/// Extraction, previews and opening go through the main view model so progress and errors are shown consistently.
/// </summary>
public sealed partial class ContentsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly LimboVault _vault;
    private List<ItemEntry> _all = [];
    private Dictionary<string, (long Bytes, int Children)> _folderStats = new(StringComparer.OrdinalIgnoreCase);
    private int _previewVersion;

    internal ContentsViewModel(MainViewModel main, LimboVault vault, ItemViewModel owner)
    {
        _main = main;
        _vault = vault;
        Owner = owner;
        _isListView = main.Settings.ContentsListView;
    }

    /// <summary>Tiles (large previews of photos inside the zip/folder) or list rows; remembered for next time.</summary>
    [ObservableProperty] private bool _isListView;

    partial void OnIsListViewChanged(bool value) => _main.UpdateSettings(s => s with { ContentsListView = value });

    public ItemViewModel Owner { get; }
    public bool IsArchive => Owner.Item.IsArchive;

    /// <summary>A folder on the PC shown directly (e.g. Downloads): real files, nothing copied.</summary>
    public bool IsLinked => Owner.Item.Kind == ItemKind.Linked;

    public bool IsStored => !IsLinked;

    /// <summary>Where a linked folder is, shown under its name.</summary>
    public string? LinkedPath => IsLinked ? Owner.Item.SourcePath : null;

    public string KindLabel => IsArchive ? "archive" : "folder";
    /// <summary>The blue bar above the tiles: the main thing you can do here.</summary>
    public string BannerText => IsArchive
        ? $"Browsing {Owner.Name} without extracting. Drag any file straight into Photoshop, Illustrator, Blender or the desktop — the zip stays untouched."
        : IsLinked
            ? $"Shown directly from {LinkedPath} — nothing is copied. Drag any file straight into another program."
            : "Drag any file straight into another program. It gets a working copy; your stored folder stays untouched.";

    /// <summary>Where the selected file sits, under its name in the details panel.</summary>
    public string? SelectedEntryWhere
    {
        get
        {
            if (SelectedEntry is null) return null;
            var slash = SelectedEntry.Path.LastIndexOf('/');
            var place = Owner.Name + (slash > 0 ? " › " + SelectedEntry.Path[..slash].Replace("/", " › ") : "");
            return IsArchive ? $"Inside {place} — not extracted" : IsLinked ? $"In {place} — the real file" : $"In {place}";
        }
    }

    /// <summary>The drag hint in the details panel (files only).</summary>
    public string? DragHint => SelectedEntry is null || SelectedEntry.IsDirectory || SelectedEntry.IsBlocked ? null
        : IsArchive
            ? "Drag this file straight into any program or onto the desktop — no extracting needed. The program gets a working copy; the zip never changes."
            : IsLinked
                ? "Drag this file straight into any program. It's the real file from the folder."
                : "Drag this file straight into any program. It gets a working copy; the stored file never changes.";

    public ObservableCollection<EntryViewModel> Entries { get; } = [];

    /// <summary>Set by the window from the list's multi-selection.</summary>
    public IReadOnlyList<EntryViewModel> SelectedEntries { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Breadcrumbs), nameof(ListHeader), nameof(CanGoUp))]
    [NotifyCanExecuteChangedFor(nameof(GoUpCommand))]
    private string _currentFolder = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltering), nameof(ListHeader))]
    private string _filter = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewEntryCommand), nameof(OpenEntryFileCommand), nameof(OpenEntryWithCommand))]
    [NotifyPropertyChangedFor(nameof(SelectedEntryWhere), nameof(DragHint))]
    private EntryViewModel? _selectedEntry;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private ImageSource? _entryPreview;

    /// <summary>The start of the selected code/text file, coloured in the details panel.</summary>
    [ObservableProperty] private CodePreview? _entryCode;

    public bool IsFiltering => !string.IsNullOrWhiteSpace(Filter);
    public bool CanGoUp => CurrentFolder.Length > 0;
    public bool IsListEmpty => !IsLoading && ErrorText is null && Entries.Count == 0;

    public string ListHeader => IsFiltering
        ? $"Results for “{Filter.Trim()}”"
        : CurrentFolder.Length == 0 ? "Top level" : CurrentFolder;

    public IReadOnlyList<Crumb> Breadcrumbs
    {
        get
        {
            var crumbs = new List<Crumb> { new(Owner.Name, "") };
            if (CurrentFolder.Length == 0) return crumbs;
            var parts = CurrentFolder.Split('/');
            for (var i = 0; i < parts.Length; i++) crumbs.Add(new Crumb(parts[i], string.Join('/', parts[..(i + 1)])));
            return crumbs;
        }
    }

    public string Summary
    {
        get
        {
            var files = _all.Where(e => !e.IsDirectory).ToList();
            var text = $"{files.Count(f => !f.IsBlocked):N0} files · {_all.Count(e => e.IsDirectory):N0} folders · " +
                       SizeFormatter.Format(files.Where(f => !f.IsBlocked).Sum(f => f.SizeBytes));
            if (IsLinked && _all.Count >= Core.Linked.LinkedFolder.MaxEntries)
                text += $" · very big: only the first {Core.Linked.LinkedFolder.MaxEntries:N0} are listed (deep folders may be incomplete; add one under FOLDERS to see all of it)";
            if (IsArchive)
            {
                var extracted = files.Count(f => f.IsExtracted);
                text += extracted > 0 ? $" · {extracted:N0} extracted ({SizeFormatter.Format(Owner.Item.ExtractedBytes)})" : " · nothing extracted";
            }
            var blocked = files.Count(f => f.IsBlocked);
            if (blocked > 0) text += $" · {blocked} blocked";
            return text;
        }
    }

    public bool HasExtracted => IsArchive && _all.Any(e => e.IsExtracted);

    public async Task LoadAsync()
    {
        IsLoading = true;
        ErrorText = null;
        OnPropertyChanged(nameof(IsListEmpty));
        try
        {
            var item = _vault.Items.Get(Owner.Id) ?? Owner.Item;
            _all = (await Task.Run(() => _vault.Archives.GetEntries(item))).ToList();
            ComputeFolderStats();
            Show();
        }
        catch (ArchiveException ex)
        {
            ErrorText = ex.Message;
            Entries.Clear();
        }
        catch (Exception ex)
        {
            ErrorText = $"LIMBOFILES couldn't list this {KindLabel}: {ex.Message}";
            Entries.Clear();
        }
        finally
        {
            IsLoading = false;
            if (_vault.Items.Get(Owner.Id) is { } fresh) Owner.Item = fresh;
            NotifySummary();
        }
    }

    /// <summary>Reloads entries after an extraction, keeping the current folder and selection.</summary>
    internal async Task ReloadAsync()
    {
        var keep = SelectedEntries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var item = _vault.Items.Get(Owner.Id) ?? Owner.Item;
        Owner.Item = item;
        _all = (await Task.Run(() => _vault.Archives.GetEntries(item))).ToList();
        ComputeFolderStats();
        foreach (var row in Entries)
            if (_all.FirstOrDefault(e => e.Path == row.Path) is { } updated) row.Entry = updated;
        SelectedEntry = Entries.FirstOrDefault(e => keep.Contains(e.Path)) ?? SelectedEntry;
        NotifySummary();
    }

    partial void OnCurrentFolderChanged(string value) => Show();

    partial void OnFilterChanged(string value) => Show();

    partial void OnSelectedEntryChanging(EntryViewModel? value)
    {
        if (IsRenamingEntry && value != _renameTarget) _ = CommitEntryRenameAsync(); // clicking elsewhere keeps the new name
        if (SelectedEntry is { } old) old.PropertyChanged -= OnSelectedEntryPropertyChanged;
    }

    /// <summary>A 3D file's picture arrives (or changes) while it is selected: show it large in the details panel.</summary>
    private void OnSelectedEntryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EntryViewModel.Thumbnail) && sender is EntryViewModel { IsModel: true } entry && entry == SelectedEntry && entry.HasThumbnail)
            EntryPreview = entry.Thumbnail;
    }

    /// <summary>The stored picture of a 3D file inside this zip/folder: changes when the file itself changes.</summary>
    private string? ThumbnailKeyOf(ItemEntry entry) =>
        !entry.IsDirectory && LimboFiles.Core.Vault.VaultPaths.IsValidId(Owner.Id) && LimboFiles.Core.Models3D.ModelFormats.IsModel(FileCategorizer.NormalizeExtension(entry.Name))
            ? LimboFiles.Core.Models3D.ModelThumbnailKeys.ForEntry(Owner.Id, entry)
            : null;

    /// <summary>Shows a new or reset 3D picture on the matching tile.</summary>
    internal void RefreshThumbnail(string key)
    {
        foreach (var entry in Entries)
            if (entry.ThumbnailKey == key) entry.RefreshThumbnail();
    }

    /// <summary>Lets Blender (in the background, no window) make a picture of the selected .blend file.</summary>
    [RelayCommand]
    private async Task MakeEntryPreview()
    {
        if (SelectedEntry is not { CanMakePreview: true } entry) return;
        await _main.MakeBlenderPreviewAsync(ModelRequest(entry), entry.RefreshThumbnail);
    }

    private ModelThumbnailRequest ModelRequest(EntryViewModel entry)
    {
        var item = Owner.Item;
        var all = _all;
        var itemEntry = entry.Entry;
        return new ModelThumbnailRequest(entry.ThumbnailKey!, entry.Name, entry.Extension, itemEntry.SizeBytes,
            () => ModelSource(item, all, itemEntry),
            () => _vault.Archives.GetEntryFilePath(item, itemEntry),
            () => _vault.Archives.ReadEntryBytes(item, itemEntry));
    }

    /// <summary>A model inside a folder or archive, with its textures served from the same place.</summary>
    private LimboFiles.Core.Models3D.IModelFileSource ModelSource(VaultItem item, List<ItemEntry> all, ItemEntry entry) =>
        item.Kind is ItemKind.Folder or ItemKind.Linked
            ? new LimboFiles.Core.Models3D.FolderModelSource(
                item.Kind == ItemKind.Linked ? item.SourcePath! : _vault.Paths.OriginalFile(item.Id, item.OriginalName), entry.Path)
            : new LimboFiles.Core.Models3D.ArchiveModelSource(item, all, entry, _vault.Archives);

    partial void OnSelectedEntryChanged(EntryViewModel? value)
    {
        if (value is not null) value.PropertyChanged += OnSelectedEntryPropertyChanged;
        _ = LoadEntryPreviewAsync(value);
        _main.RefreshOpenTarget();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        CopyIntoLimboFilesCommand.NotifyCanExecuteChanged();
    }

    internal void SetSelection(IReadOnlyList<EntryViewModel> selection)
    {
        SelectedEntries = selection;
        ExtractSelectedCommand.NotifyCanExecuteChanged();
        SaveSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        CopyIntoLimboFilesCommand.NotifyCanExecuteChanged();
        CompareEntriesCommand.NotifyCanExecuteChanged();
    }

    private void Show()
    {
        IEnumerable<ItemEntry> visible;
        if (IsFiltering)
        {
            var terms = Filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            visible = _all.Where(e => terms.All(t => e.Path.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            visible = _all.Where(e => string.Equals(ParentOf(e.Path), CurrentFolder, StringComparison.OrdinalIgnoreCase));
        }

        Entries.Clear();
        foreach (var entry in visible.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.IsBlocked).ThenBy(e => e.Name, NaturalStringComparer.Instance))
        {
            var stats = entry.IsDirectory && _folderStats.TryGetValue(entry.Path, out var s) ? s : (0, 0);
            Entries.Add(new EntryViewModel(entry, stats.Item1, stats.Item2, IsArchive, _vault.Archives.Limits.MaxPreviewBytes, LoadThumbnailAsync)
            {
                ThumbnailKey = ThumbnailKeyOf(entry),
                Models = _main.ModelThumbnails,
            });
        }
        SelectedEntry = null;
        SetSelection([]);
        OnPropertyChanged(nameof(IsListEmpty));
    }

    private void ComputeFolderStats()
    {
        var stats = new Dictionary<string, (long Bytes, int Children)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _all)
        {
            var parent = ParentOf(entry.Path);
            if (parent.Length > 0)
            {
                var (bytes, children) = stats.GetValueOrDefault(parent);
                stats[parent] = (bytes, children + 1);
            }
            if (entry.IsDirectory || entry.IsBlocked) continue;
            for (var folder = parent; folder.Length > 0; folder = ParentOf(folder))
            {
                var (bytes, children) = stats.GetValueOrDefault(folder);
                stats[folder] = (bytes + entry.SizeBytes, children);
            }
        }
        _folderStats = stats;
    }

    private static string ParentOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasExtracted));
        OnPropertyChanged(nameof(IsListEmpty));
        ExtractAllCommand.NotifyCanExecuteChanged();
        ClearExtractedCommand.NotifyCanExecuteChanged();
        OpenEntryFileCommand.NotifyCanExecuteChanged();
    }

    // ===================== Navigation =====================

    /// <summary>Enter / double-click: open a folder, or preview an image.</summary>
    [RelayCommand]
    private void OpenEntry(EntryViewModel? entry)
    {
        entry ??= SelectedEntry;
        if (entry is null) return;
        if (entry.IsDirectory)
        {
            Filter = "";
            CurrentFolder = entry.Path;
        }
        else if (LinkedPath is { } root && !entry.IsBlocked
                 && FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(entry.Name)) == FileCategory.Archive)
        {
            // A zip in e.g. Downloads: open it inside LIMBOFILES (takes a copy of just that zip first).
            _ = _main.OpenLinkedArchiveAsync(Core.Linked.LinkedFolder.FullPath(root, entry.Path));
        }
        else if (entry.CanPreview)
        {
            PreviewEntry();
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp() => CurrentFolder = ParentOf(CurrentFolder);

    [RelayCommand]
    private void Navigate(string? path)
    {
        Filter = "";
        CurrentFolder = path ?? "";
    }

    /// <summary>Goes to a folder, or to a file's folder with that file selected (from the list in the details panel).</summary>
    internal void Reveal(string path, bool isFolder)
    {
        var target = path.TrimEnd('/');
        Navigate(isFolder ? target : ParentOf(target));
        if (!isFolder)
            SelectedEntry = Entries.FirstOrDefault(e => string.Equals(e.Path.TrimEnd('/'), target, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private void Close() => _main.CloseContents();

    // ===================== Actions =====================

    [RelayCommand(CanExecute = nameof(CanPreviewEntry))]
    private void PreviewEntry()
    {
        if (SelectedEntry is not { CanPreview: true } selected) return;
        var item = Owner.Item;
        if (selected.IsModel)
        {
            // Models open in the 3D viewer, with their textures served from the same folder or archive.
            var modelEntries = Entries.Where(e => e.CanPreview && e.IsModel).ToList();
            var all = _all;
            var models = modelEntries.Select(e => new ModelItem(e.Name, e.Extension, e.Entry.SizeBytes,
                () => ModelSource(item, all, e.Entry),
                () => _ = _main.OpenWithAsync(item, e.Path, useDefault: true), e.ThumbnailKey)).ToList();
            _main.ShowModelViewer(models, modelEntries.IndexOf(selected));
            return;
        }
        // Previous/next walk through the previewable files in the current folder or search results.
        var visible = Entries.Where(e => e.CanPreview).ToList();
        var sources = visible.Select(e => new ViewerSource(e.Name, $"{e.SizeText} · in {Owner.Name}", e.Extension,
            () => _vault.Archives.GetEntryFilePath(item, e.Entry),
            () => _vault.Archives.ReadEntryBytes(item, e.Entry),
            () => _ = _main.OpenWithAsync(item, e.Path, useDefault: true),
            // Photo editing: a file in a folder on the PC is saved next to itself; inside a zip/stored folder the copy goes into LIMBOFILES.
            new PhotoOrigin(null, item.Kind == ItemKind.Linked && item.SourcePath is { } root ? LinkedFolder.FullPath(root, e.Path) : null))).ToList();
        _main.ShowViewer(sources, visible.IndexOf(selected));
    }

    /// <summary>
    /// Two selected files in this folder or archive side by side: pictures/PDFs, text/code, or 3D models with one
    /// shared camera (their textures come from the same folder or archive). Nothing is extracted into the vault.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCompareEntries))]
    private async Task CompareEntriesAsync()
    {
        if (!CanCompareEntries()) return;
        var (left, right) = (SelectedEntries[0], SelectedEntries[1]);
        var item = Owner.Item;
        if (AreModels(left, right))
        {
            var all = _all;
            ModelItem Model(EntryViewModel e) => new(e.Name, e.Extension, e.Entry.SizeBytes,
                () => ModelSource(item, all, e.Entry),
                () => _ = _main.OpenWithAsync(item, e.Path, useDefault: true));
            _main.ShowModelCompare(Model(left), Model(right));
            return;
        }

        _main.StatusMessage = "Preparing the comparison…";
        Task<CompareSource?> Source(EntryViewModel e) => CompareFiles.CreateAsync(e.Name,
            () => _vault.Archives.GetEntryFilePath(item, e.Entry),
            () => _vault.Archives.ReadEntryBytes(item, e.Entry));
        var a = await Source(left);
        var b = await Source(right);
        if (a is null || b is null)
        {
            CompareFiles.Remove(a?.TempFolder);
            CompareFiles.Remove(b?.TempFolder);
            _main.StatusMessage = $"“{(a is null ? left.Name : right.Name)}” couldn't be read for comparing (too large or unreadable).";
            return;
        }
        _main.StatusMessage = "";
        _main.ShowCompare(a, b);
    }

    private bool CanCompareEntries() => SelectedEntries.Count == 2 && SelectedEntries.All(e => e.CanPreview)
        && (CompareWindow.CanCompare(SelectedEntries[0].Extension, SelectedEntries[1].Extension)
            || AreModels(SelectedEntries[0], SelectedEntries[1]));

    private static bool AreModels(EntryViewModel a, EntryViewModel b) =>
        ModelCompareWindow.CanCompare(a.Extension) && ModelCompareWindow.CanCompare(b.Extension);

    private readonly SemaphoreSlim _thumbnailGate = new(2);

    /// <summary>
    /// Row thumbnails: from disk (folder items, extracted files) or — for ZIPs, which allow cheap random
    /// access — straight from the archive for files up to 16 MB. Solid 7Z/RAR would be too slow.
    /// </summary>
    private async Task<ImageSource?> LoadThumbnailAsync(EntryViewModel entry)
    {
        var item = Owner.Item;
        if (entry.IsModel)
            return entry.ThumbnailKey is null ? null : await _main.ModelThumbnails.GetAsync(ModelRequest(entry));
        var path = _vault.Archives.GetEntryFilePath(item, entry.Entry);
        var fromZip = path is null && item.Extension == "zip" && entry.Entry.SizeBytes <= 16L * 1024 * 1024
                      && ViewerFormats.KindOf(entry.Extension) is not ViewerKind.Pdf;
        if (path is null && !fromZip) return null;

        await _thumbnailGate.WaitAsync();
        try
        {
            return await Task.Run(() => PreviewRenderer.Render(entry.Extension, path,
                fromZip ? () => _vault.Archives.ReadEntryBytes(item, entry.Entry) : null, 320)); // sharp enough for tiles up to the largest slider size
        }
        finally
        {
            _thumbnailGate.Release();
        }
    }

    private bool CanPreviewEntry() => SelectedEntry is { CanPreview: true };

    /// <summary>Copies the whole text of the selected code file — straight out of the zip, nothing extracted.</summary>
    [RelayCommand]
    private async Task CopyEntryCode()
    {
        if (SelectedEntry is not { IsCodePreview: true } entry) return;
        var item = Owner.Item;
        var code = await Task.Run(() => ReadCode(item, entry.Entry, LimboFiles.Core.Code.CodeFormats.MaxPreviewBytes, int.MaxValue));
        _main.CopyCode(code, entry.Name);
    }

    /// <summary>From disk when the file exists (folder item, linked folder, extracted), otherwise straight from the archive.</summary>
    private CodePreview? ReadCode(VaultItem item, ItemEntry entry, long maxBytes, int maxLines)
    {
        try
        {
            var extension = FileCategorizer.NormalizeExtension(entry.Name);
            if (_vault.Archives.GetEntryFilePath(item, entry) is { } path) return CodePreview.FromFile(path, extension, maxBytes, maxLines);
            return _vault.Archives.ReadEntryBytes(item, entry) is { } data ? CodePreview.FromBytes(data, extension, maxBytes, maxLines) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Open in the default app — via a working copy, so even files inside archives open without extracting.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenEntryFile))]
    private Task OpenEntryFile() =>
        SelectedEntry is { } entry ? _main.OpenWithAsync(Owner.Item, entry.Path, useDefault: true) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanOpenEntryFile))]
    private Task OpenEntryWith() =>
        SelectedEntry is { } entry ? _main.OpenWithAsync(Owner.Item, entry.Path, useDefault: false) : Task.CompletedTask;

    private bool CanOpenEntryFile() => SelectedEntry is { IsDirectory: false, IsBlocked: false };

    [RelayCommand(CanExecute = nameof(CanExtractSelected))]
    private Task ExtractSelected() =>
        _main.ExtractAsync(this, SelectedEntries.Where(e => !e.IsBlocked).Select(e => e.Path).ToList());

    private bool CanExtractSelected() => IsArchive && SelectedEntries.Any(e => !e.IsBlocked);

    [RelayCommand(CanExecute = nameof(CanExtractAll))]
    private Task ExtractAll() => _main.ExtractAsync(this, null);

    private bool CanExtractAll() => IsArchive && ErrorText is null && _all.Any(e => !e.IsDirectory && !e.IsBlocked && !e.IsExtracted);

    /// <summary>Saves the selected files and folders (verified copies) to a folder outside LIMBOFILES.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveSelected))]
    private Task SaveSelected() =>
        _main.SaveAsync(Owner, SelectedEntries.Where(e => !e.IsBlocked).Select(e => e.Path).ToList());

    private bool CanSaveSelected() => !IsLinked && ErrorText is null && SelectedEntries.Any(e => !e.IsBlocked);

    // ===================== Linked folder (e.g. Downloads) =====================

    /// <summary>Fetch inside a linked folder: reads the folder again from disk (new, changed and removed files).</summary>
    [RelayCommand]
    internal async Task RefreshAsync()
    {
        var folder = CurrentFolder;
        await LoadAsync();
        if (folder.Length > 0 && _all.Any(e => e.IsDirectory && e.Path == folder)) CurrentFolder = folder;
    }

    private IReadOnlyList<EntryViewModel> ActionEntries =>
        SelectedEntries.Count > 0 ? SelectedEntries : SelectedEntry is { } one ? [one] : [];

    /// <summary>Delete in a linked folder: the real files go to the Recycle Bin (asks first).</summary>
    [RelayCommand(CanExecute = nameof(CanActOnLinked))]
    internal Task DeleteSelected() => _main.DeleteLinkedEntriesAsync(this, ActionEntries);

    /// <summary>Keeps a copy of the selected files/folders in LIMBOFILES (the originals stay in the folder).</summary>
    [RelayCommand(CanExecute = nameof(CanActOnLinked))]
    private Task CopyIntoLimboFiles() => _main.CopyLinkedIntoVaultAsync(this, ActionEntries);

    [RelayCommand]
    private void ShowInExplorer() => _main.ShowLinkedInExplorer(this, SelectedEntry);

    private bool CanActOnLinked() => IsLinked && ErrorText is null && ActionEntries.Count > 0;

    // ===================== Rename (only in folders shown from the PC) =====================

    private EntryViewModel? _renameTarget;

    [ObservableProperty]
    private bool _isRenamingEntry;

    [ObservableProperty]
    private string _entryRenameText = "";

    /// <summary>Tooltip on the entry name in the details panel.</summary>
    public string RenameEntryHint => IsLinked ? "Click to rename (F2) — renames the real file on your PC"
        : IsArchive ? "Files inside a zip can't be renamed"
        : "Files inside a stored folder can't be renamed — rename the folder itself in the library";

    [RelayCommand]
    private void RenameEntry()
    {
        if (!CanRenameEntry())
        {
            if (SelectedEntry is not null) _main.StatusMessage = RenameEntryHint;
            return;
        }
        _renameTarget = SelectedEntry;
        EntryRenameText = SelectedEntry!.Name;
        IsRenamingEntry = true;
    }

    public bool CanRenameEntry() => IsLinked && ErrorText is null && SelectedEntry is { IsBlocked: false };

    internal void CancelEntryRename()
    {
        IsRenamingEntry = false;
        _renameTarget = null;
    }

    internal async Task CommitEntryRenameAsync()
    {
        if (!IsRenamingEntry) return;
        IsRenamingEntry = false;
        var entry = _renameTarget;
        _renameTarget = null;
        if (entry is null || LinkedPath is not { } root) return;
        var newName = EntryRenameText.Trim();
        if (newName == entry.Name) return;
        if (LimboFiles.Core.Services.RenameService.ChangesExtension(entry.Name, newName, entry.IsDirectory) && !_main.ConfirmExtensionChange()) return;

        var outcome = _vault.Rename.RenameOnDisk(LimboFiles.Core.Linked.LinkedFolder.FullPath(root, entry.Path), newName);
        if (!outcome.Renamed)
        {
            _main.ShowRenameProblem(outcome.Message);
            return;
        }
        var slash = entry.Path.LastIndexOf('/');
        var newPath = (slash >= 0 ? entry.Path[..(slash + 1)] : "") + newName;
        await RefreshAsync();
        SelectedEntry = Entries.FirstOrDefault(e => string.Equals(e.Path, newPath, StringComparison.OrdinalIgnoreCase)) ?? SelectedEntry;
        _main.StatusMessage = $"Renamed to “{newName}”";
    }

    [RelayCommand(CanExecute = nameof(HasExtracted))]
    private Task ClearExtracted() => _main.ClearExtractedAsync(this);

    // ===================== Preview in the details panel =====================

    private async Task LoadEntryPreviewAsync(EntryViewModel? entry)
    {
        var version = ++_previewVersion;
        EntryPreview = null;
        EntryCode = null;
        if (entry is { IsModel: true })
        {
            EntryPreview = entry.Thumbnail; // the rendered picture; arrives later through OnSelectedEntryPropertyChanged
            return;
        }
        if (entry is not { CanPreview: true }) return;
        var item = Owner.Item;
        if (entry.IsCodePreview)
        {
            var code = await Task.Run(() => ReadCode(item, entry.Entry, CodePreview.PanelBytes, CodePreview.PanelLines));
            if (version == _previewVersion) EntryCode = code;
            return;
        }
        var image = await Task.Run(() => LoadImage(item, entry.Entry, 640));
        if (version == _previewVersion) EntryPreview = image;
    }

    /// <summary>From disk when the file exists (folder item / extracted), otherwise read straight from the archive.</summary>
    private System.Windows.Media.Imaging.BitmapSource? LoadImage(VaultItem item, ItemEntry entry, int maxSide) =>
        PreviewRenderer.Render(FileCategorizer.NormalizeExtension(entry.Name), _vault.Archives.GetEntryFilePath(item, entry),
            () => _vault.Archives.ReadEntryBytes(item, entry), maxSide);
}
