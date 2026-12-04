using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LimboFiles.App.ViewModels;

/// <summary>One favourite app: a one-click "Open in" button (Ctrl+number) and, in Settings, its default file types.</summary>
public sealed partial class FavouriteAppViewModel : ObservableObject
{
    private readonly Action<FavouriteAppViewModel, IReadOnlyList<string>> _saveExtensions;
    private string _defaultTypesText;

    internal FavouriteAppViewModel(string appPath, string name, ImageSource? icon, int position,
        IReadOnlyList<string> defaultExtensions, Action<FavouriteAppViewModel, IReadOnlyList<string>> saveExtensions)
    {
        AppPath = appPath;
        Name = name;
        Icon = icon;
        Position = position;
        DefaultExtensions = defaultExtensions;
        _saveExtensions = saveExtensions;
        _defaultTypesText = string.Join(", ", defaultExtensions.Select(e => "." + e));
    }

    public string AppPath { get; }
    public string Name { get; }
    public ImageSource? Icon { get; }

    /// <summary>1-based place in the list (Ctrl+1…9 for the first nine).</summary>
    public int Position { get; }

    public IReadOnlyList<string> DefaultExtensions { get; }

    public bool Exists => File.Exists(AppPath);

    public string ShortcutText => Position <= 9 ? $"Ctrl+{Position}" : "";

    public string ToolTip => $"Open in {Name}{(Position <= 9 ? $" ({ShortcutText})" : "")}\n{AppPath}" +
                             (Exists ? "" : "\nThis program can't be found any more.");

    /// <summary>"Default for .ai, .eps" (Settings list).</summary>
    public string DefaultSummary => DefaultExtensions.Count == 0 ? "Not a default for any file type" : "Default for " + string.Join(", ", DefaultExtensions.Select(e => "." + e));

    /// <summary>True when it is LIMBOFILES' default app for the file that is selected right now.</summary>
    [ObservableProperty] private bool _isDefaultForCurrent;

    /// <summary>Editable list in Settings, e.g. ".ai, .eps, svg". Saved when the box loses focus.</summary>
    public string DefaultTypesText
    {
        get => _defaultTypesText;
        set
        {
            if (value == _defaultTypesText) return;
            _defaultTypesText = value;
            OnPropertyChanged();
            var parsed = value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(LimboFiles.Core.Data.SessionRepository.NormalizeExtension).OfType<string>().Distinct().ToList();
            _saveExtensions(this, parsed);
        }
    }

    public string Initials => Name.Length >= 2 ? Name[..2] : Name;
}
