using CommunityToolkit.Mvvm.ComponentModel;
using LimboFiles.Core.Locations;

namespace LimboFiles.App.ViewModels;

/// <summary>One storage location in Settings and in the sidebar switcher.</summary>
public sealed partial class LocationViewModel : ObservableObject
{
    private readonly Action<LocationViewModel, string> _rename;
    private string _name;

    internal LocationViewModel(StorageLocation location, bool isActive, bool isAvailable, Action<LocationViewModel, string> rename)
    {
        Location = location;
        IsActive = isActive;
        IsAvailable = isAvailable;
        _name = location.Name;
        _rename = rename;
        _detail = isAvailable ? "…" : "Not available — drive not connected or folder moved";
    }

    public StorageLocation Location { get; }
    public string Id => Location.Id;
    public string Path => Location.Path;
    public bool IsActive { get; }
    public bool IsAvailable { get; }
    public bool CanActivate => !IsActive && IsAvailable;
    public bool CanRemove => !IsActive;
    public string Drive => System.IO.Path.GetPathRoot(Path)?.TrimEnd('\\') ?? "";

    /// <summary>Editable in Settings; saved when the box loses focus.</summary>
    public string Name
    {
        get => _name;
        set
        {
            var trimmed = value.Trim();
            if (trimmed.Length == 0 || trimmed == _name) return;
            _name = trimmed;
            OnPropertyChanged();
            _rename(this, trimmed);
        }
    }

    /// <summary>"128 items · 2,1 GB", or why it can't be opened.</summary>
    [ObservableProperty] private string _detail;

    public string ShortDetail => IsAvailable ? $"{Drive} · {Detail}" : $"{Drive} · not connected";

    partial void OnDetailChanged(string value) => OnPropertyChanged(nameof(ShortDetail));
}
