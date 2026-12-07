using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LimboFiles.App.ViewModels;

/// <summary>A folder inside the sidebar's Favorites: a name, its favourites (A–Z) and whether it's open.</summary>
public sealed partial class FavoriteGroupViewModel : ObservableObject
{
    private readonly Action<FavoriteGroupViewModel, bool> _expandedChanged;
    private bool _isExpanded;

    public FavoriteGroupViewModel(string name, IReadOnlyList<ItemViewModel> items, bool isExpanded, Action<FavoriteGroupViewModel, bool> expandedChanged)
    {
        Name = name;
        Items = items;
        _isExpanded = isExpanded;
        _expandedChanged = expandedChanged;
    }

    public string Name { get; }

    public IReadOnlyList<ItemViewModel> Items { get; }

    public int Count => Items.Count;

    public bool IsEmpty => Items.Count == 0;

    /// <summary>Open or closed in the sidebar (remembered in the settings).</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value)) _expandedChanged(this, value);
        }
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}
