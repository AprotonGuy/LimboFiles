using System.Collections;
using LimboFiles.Core.Model;

namespace LimboFiles.App.ViewModels;

public sealed record SortOption(ItemSort Sort, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Adapts the Core sort rules to WPF's (non-generic) collection view sorting.</summary>
internal sealed class ItemComparer(IComparer<VaultItem> inner) : IComparer
{
    public int Compare(object? x, object? y) =>
        inner.Compare(((ItemViewModel)x!).Item, ((ItemViewModel)y!).Item);
}
