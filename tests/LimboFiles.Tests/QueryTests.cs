using LimboFiles.Core.Model;

namespace LimboFiles.Tests;

public class QueryTests
{
    private static VaultItem Item(string name, long size = 100, int minutesAgo = 0) => new(
        Guid.NewGuid().ToString("N"), name, FileCategorizer.NormalizeExtension(name),
        FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(name)), size, null,
        new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(-minutesAgo),
        ItemState.Ready, false, ExtractState.None, 0, ThumbState.None, null, null);

    [Theory]
    [InlineData("concept", true)]
    [InlineData("CONCEPT art", true)]
    [InlineData("art v2", true)]
    [InlineData("concept sketch", false)]
    [InlineData(".png", true)]
    [InlineData(".jpg", false)]
    [InlineData("concept .png", true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    public void Search_matches_all_terms_in_the_name_or_extension(string search, bool expected) =>
        Assert.Equal(expected, ItemQuery.MatchesSearch(Item("Concept Art v2.png"), search));

    [Fact]
    public void Search_ignores_accents_and_case()
    {
        Assert.True(ItemQuery.MatchesSearch(Item("Ünïcödé Café.txt"), "unicode cafe"));
        Assert.True(ItemQuery.MatchesSearch(Item("日本語のファイル.txt"), "日本"));
    }

    [Fact]
    public void Name_sort_is_natural_like_Explorer()
    {
        var names = new[] { "img10.png", "img2.png", "Img1.png", "img002b.png", "alpha.png", "img20.png" };
        var sorted = names.Select(n => Item(n)).Order(ItemQuery.Comparer(ItemSort.NameAscending)).Select(i => i.OriginalName);
        Assert.Equal(["alpha.png", "Img1.png", "img2.png", "img002b.png", "img10.png", "img20.png"], sorted);
    }

    [Fact]
    public void Size_and_date_sorts_order_correctly_with_stable_ties()
    {
        var items = new[] { Item("a", 300, 5), Item("b", 100, 1), Item("c", 200, 3), Item("d", 200, 2) };

        Assert.Equal(new[] { "a", "d", "c", "b" }, Names(ItemSort.LargestFirst)); // equal sizes: newest first
        Assert.Equal(new[] { "b", "d", "c", "a" }, Names(ItemSort.SmallestFirst));
        Assert.Equal(new[] { "b", "d", "c", "a" }, Names(ItemSort.NewestFirst));
        Assert.Equal(new[] { "a", "c", "d", "b" }, Names(ItemSort.OldestFirst));
        Assert.Equal(new[] { "d", "c", "b", "a" }, Names(ItemSort.NameDescending));

        IEnumerable<string> Names(ItemSort sort) => items.Order(ItemQuery.Comparer(sort)).Select(i => i.OriginalName);
    }

    [Theory]
    [InlineData("exe", true)]
    [InlineData("PS1", true)]
    [InlineData("lnk", true)]
    [InlineData("docm", true)]
    [InlineData("png", false)]
    [InlineData("zip", false)]
    [InlineData("", false)]
    public void Program_files_are_flagged_before_opening(string extension, bool risky) =>
        Assert.Equal(risky, FileSafety.IsRiskyToOpen(extension));
}
