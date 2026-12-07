using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LimboFiles.Core.Archives;
using LimboFiles.Core.Model;
using LimboFiles.Core.Util;

namespace LimboFiles.App.ViewModels;

/// <summary>One line of the "In this zip" list: a folder or a file, indented under its folder.</summary>
public sealed class PeekRowViewModel(PeekLine line)
{
    public PeekLine Line { get; } = line;
    public string Name => Line.Name;
    public string Prefix => Line.Prefix;
    public bool HasPrefix => Line.Prefix.Length > 0;
    public bool IsFolder => Line.IsFolder;
    public Thickness Indent => new(8 + Line.Depth * 16, 0, 8, 0);
    public string SizeText => Line.IsFolder ? $"{Line.FileCount:N0} file{(Line.FileCount == 1 ? "" : "s")}" : SizeFormatter.Format(Line.SizeBytes);
    public ImageSource? Icon
    {
        get
        {
            var extension = Line.IsFolder ? "" : FileCategorizer.NormalizeExtension(Line.Name);
            return TypeIcons.For(Line.IsFolder, Line.IsFolder ? FileCategory.Other : FileCategorizer.Categorize(extension), extension);
        }
    }
    public string Tip => Line.IsFolder ? $"{Line.Path} — click to open it there" : $"{Line.Path} — click to open it there";
}

/// <summary>
/// The contents of the selected zip/archive or folder, shown in the details panel as soon as it is selected
/// (nothing is extracted or copied). Clicking a line opens the item at that file or folder.
/// </summary>
public sealed partial class PeekViewModel : ObservableObject
{
    private readonly Func<VaultItem, CancellationToken, IReadOnlyList<ItemEntry>> _read;
    private readonly Func<PeekLine, Task> _open;
    private IReadOnlyList<ItemEntry> _entries = [];
    private CancellationTokenSource? _loading;
    private int _version;

    internal PeekViewModel(Func<VaultItem, CancellationToken, IReadOnlyList<ItemEntry>> read, Func<PeekLine, Task> open)
    {
        _read = read;
        _open = open;
    }

    public ObservableCollection<PeekRowViewModel> Rows { get; } = [];

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? _problem;

    public bool HasProblem => Problem is not null;
    public bool HasMore => MoreText is not null;
    public string OpenHint => Title == "IN THIS ZIP" ? "Double-click the zip to open it" : "Double-click the folder to open it";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    private string? _moreText;
    [ObservableProperty] private string _search = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenHint))]
    private string _title = "IN THIS ZIP";

    public bool IsEmpty => !IsLoading && Problem is null && Rows.Count == 0;

    partial void OnSearchChanged(string value) => Fill();

    /// <summary>Shows the contents of a browsable item (zip, folder); hides the list for anything else.</summary>
    internal async Task ShowAsync(ItemViewModel? item)
    {
        _loading?.Cancel();
        var version = ++_version;
        _entries = [];
        Rows.Clear();
        Problem = null;
        MoreText = null;
        Search = "";
        IsVisible = item is { CanBrowse: true };
        if (!IsVisible || item is null) return;

        Title = item.Item.IsArchive || item.Item.IsLinkedArchive ? "IN THIS ZIP" : "IN THIS FOLDER";
        Summary = "Reading…";
        IsLoading = true;
        var cts = _loading = new CancellationTokenSource();
        try
        {
            var vault = item.Item;
            var entries = await Task.Run(() => _read(vault, cts.Token), cts.Token);
            if (version != _version) return;
            _entries = entries;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (version != _version) return;
            Problem = ex is ArchiveException ? ex.Message : $"The contents couldn't be read: {ex.Message}";
        }
        finally
        {
            if (version == _version) IsLoading = false;
        }
        Fill();
    }

    private void Fill()
    {
        Rows.Clear();
        if (Problem is not null)
        {
            Summary = "";
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }
        var list = ContentsPeek.Build(_entries, Search, max: 1500);
        foreach (var line in list.Lines) Rows.Add(new PeekRowViewModel(line));
        Summary = $"{list.FileCount:N0} file{(list.FileCount == 1 ? "" : "s")}"
                  + (list.FolderCount > 0 ? $" in {list.FolderCount:N0} folder{(list.FolderCount == 1 ? "" : "s")}" : "")
                  + $" · {SizeFormatter.Format(list.TotalBytes)} unpacked";
        MoreText = list.Hidden > 0 ? $"… and {list.Hidden:N0} more — open the zip to see everything" : null;
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private Task Open(PeekRowViewModel? row) => row is null ? Task.CompletedTask : _open(row.Line);

    [RelayCommand]
    private void ClearSearch() => Search = "";
}
