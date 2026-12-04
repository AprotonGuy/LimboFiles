using CommunityToolkit.Mvvm.ComponentModel;
using LimboFiles.Core.Model;

namespace LimboFiles.App.ViewModels;

public sealed partial class CategoryViewModel(FileCategory? category, string name, string glyph) : ObservableObject
{
    /// <summary>null means "All Items".</summary>
    public FileCategory? Category { get; } = category;
    public string Name { get; } = name;
    public string Glyph { get; } = glyph;

    [ObservableProperty]
    private int _count;

    public bool Matches(ItemViewModel item) => Category is null || item.Category == Category;
}
