using System.Globalization;

namespace LimboFiles.Core.Model;

public enum ItemSort
{
    NewestFirst,
    OldestFirst,
    NameAscending,
    NameDescending,
    LargestFirst,
    SmallestFirst,
}

/// <summary>Search and sort rules for the item list (kept out of the UI so they can be tested).</summary>
public static class ItemQuery
{
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions SearchOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth;

    /// <summary>
    /// Every whitespace-separated term must match. A term starting with "." matches the
    /// extension (".png"); other terms match anywhere in the name, ignoring case and accents.
    /// </summary>
    public static bool MatchesSearch(VaultItem item, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        foreach (var term in search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (term.Length > 1 && term[0] == '.')
            {
                if (!string.Equals(item.Extension, term[1..], StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (Compare.IndexOf(item.OriginalName, term, SearchOptions) < 0)
            {
                return false;
            }
        }
        return true;
    }

    public static IComparer<VaultItem> Comparer(ItemSort sort) => sort switch
    {
        ItemSort.OldestFirst => Chain((a, b) => a.ImportedAtUtc.CompareTo(b.ImportedAtUtc)),
        ItemSort.NameAscending => Chain((a, b) => NaturalStringComparer.Instance.Compare(a.OriginalName, b.OriginalName)),
        ItemSort.NameDescending => Chain((a, b) => NaturalStringComparer.Instance.Compare(b.OriginalName, a.OriginalName)),
        ItemSort.LargestFirst => Chain((a, b) => b.SizeBytes.CompareTo(a.SizeBytes)),
        ItemSort.SmallestFirst => Chain((a, b) => a.SizeBytes.CompareTo(b.SizeBytes)),
        _ => Chain((a, b) => b.ImportedAtUtc.CompareTo(a.ImportedAtUtc)),
    };

    /// <summary>Adds stable tie-breakers (newest, then id) so the order never jumps around.</summary>
    private static IComparer<VaultItem> Chain(Comparison<VaultItem> primary) =>
        Comparer<VaultItem>.Create((a, b) =>
        {
            var result = primary(a, b);
            if (result != 0) return result;
            result = b.ImportedAtUtc.CompareTo(a.ImportedAtUtc);
            return result != 0 ? result : string.CompareOrdinal(a.Id, b.Id);
        });
}

/// <summary>Explorer-style name order: "img2" before "img10", case-insensitive.</summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();
    private static readonly CompareInfo Culture = CultureInfo.CurrentCulture.CompareInfo;

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var startX = i;
                var startY = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var numberX = x.AsSpan(startX, i - startX).TrimStart('0');
                var numberY = y.AsSpan(startY, j - startY).TrimStart('0');
                if (numberX.Length != numberY.Length) return numberX.Length.CompareTo(numberY.Length);
                var digits = numberX.SequenceCompareTo(numberY);
                if (digits != 0) return digits;
            }
            else
            {
                var startX = i;
                var startY = j;
                while (i < x.Length && !char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && !char.IsAsciiDigit(y[j])) j++;
                var text = Culture.Compare(x, startX, i - startX, y, startY, j - startY, CompareOptions.IgnoreCase);
                if (text != 0) return text;
            }
        }

        var remaining = (x.Length - i).CompareTo(y.Length - j);
        return remaining != 0 ? remaining : string.CompareOrdinal(x, y);
    }
}
