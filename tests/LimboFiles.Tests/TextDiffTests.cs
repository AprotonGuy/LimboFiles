using LimboFiles.Core.Code;

namespace LimboFiles.Tests;

public class TextDiffTests
{
    private static string Kinds(IReadOnlyList<DiffRow> rows) => string.Concat(rows.Select(r => r.Kind switch
    {
        DiffKind.Same => '=',
        DiffKind.Changed => '~',
        DiffKind.Removed => '-',
        _ => '+',
    }));

    [Fact]
    public void Identical_texts_are_all_the_same()
    {
        var rows = TextDiff.Compare("a\nb\nc\n", "a\r\nb\r\nc");
        Assert.Equal("===", Kinds(rows));
        Assert.Equal([1, 2, 3], rows.Select(r => r.RightNumber!.Value));
    }

    [Fact]
    public void A_changed_line_is_paired_with_its_replacement()
    {
        var rows = TextDiff.Compare("one\ntwo\nthree", "one\nTWO\nthree");
        Assert.Equal("=~=", Kinds(rows));
        Assert.Equal(("two", "TWO"), (rows[1].LeftText, rows[1].RightText));
        Assert.Equal((2, 2), (rows[1].LeftNumber, rows[1].RightNumber));
    }

    [Fact]
    public void Added_and_removed_lines_keep_the_rest_lined_up()
    {
        var rows = TextDiff.Compare("a\nb\nc\nd", "a\nc\nd\ne");
        Assert.Equal("=-==+", Kinds(rows));
        Assert.Null(rows[1].RightNumber);
        Assert.Equal("b", rows[1].LeftText);
        Assert.Equal((3, 2), (rows[2].LeftNumber, rows[2].RightNumber));
        Assert.Equal(("e", 4), (rows[4].RightText, rows[4].RightNumber));
    }

    [Fact]
    public void Empty_sides_are_all_added_or_all_removed()
    {
        Assert.Equal("++", Kinds(TextDiff.Compare("", "x\ny")));
        Assert.Equal("--", Kinds(TextDiff.Compare("x\ny", "")));
        Assert.Empty(TextDiff.Compare("", ""));
    }

    [Fact]
    public void The_result_rebuilds_both_texts_exactly()
    {
        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var left = Enumerable.Range(0, random.Next(0, 30)).Select(_ => "l" + random.Next(0, 6)).ToList();
            var right = Enumerable.Range(0, random.Next(0, 30)).Select(_ => "l" + random.Next(0, 6)).ToList();
            var rows = TextDiff.Compare(left, right);
            Assert.Equal(left, rows.Where(r => r.LeftText is not null).Select(r => r.LeftText!));
            Assert.Equal(right, rows.Where(r => r.RightText is not null).Select(r => r.RightText!));
            Assert.Equal(Enumerable.Range(1, left.Count), rows.Where(r => r.LeftNumber is not null).Select(r => r.LeftNumber!.Value));
            Assert.All(rows.Where(r => r.Kind == DiffKind.Same), r => Assert.Equal(r.LeftText, r.RightText));
            // Never more differences than the plain "remove everything, add everything".
            Assert.True(rows.Count(r => r.Kind != DiffKind.Same) <= Math.Max(left.Count, right.Count) + Math.Min(left.Count, right.Count));
        }
    }

    [Fact]
    public void Very_different_texts_fall_back_to_one_changed_block()
    {
        var left = Enumerable.Range(0, 50).Select(i => "a" + i).ToList();
        var right = Enumerable.Range(0, 50).Select(i => "b" + i).ToList();
        var rows = TextDiff.Compare(["same", .. left, "end"], ["same", .. right, "end"], maxEdits: 10);
        Assert.Equal("=" + new string('~', 50) + "=", Kinds(rows));
    }

    [Fact]
    public void The_changed_part_of_a_line_leaves_out_the_same_start_and_end()
    {
        Assert.Equal((9, 0, 1), TextDiff.ChangedSpan("var x = 1 + 2;", "var x = 10 + 2;"));
        Assert.Equal((4, 3, 3), TextDiff.ChangedSpan("int red = 1;", "int one = 1;"));
        Assert.Equal((3, 0, 2), TextDiff.ChangedSpan("abc", "abcde"));
    }
}
