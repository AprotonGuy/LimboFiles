namespace LimboFiles.Core.Code;

public enum DiffKind { Same, Changed, Removed, Added }

/// <summary>
/// One row of a side-by-side comparison. Removed rows only have a left side, Added rows only a right side;
/// Changed rows pair a removed line with the added line that replaced it.
/// </summary>
public sealed record DiffRow(DiffKind Kind, int? LeftNumber, string? LeftText, int? RightNumber, string? RightText);

/// <summary>Line-by-line differences between two texts (Myers' algorithm), for showing them side by side.</summary>
public static class TextDiff
{
    /// <summary>Above this many changed lines the exact search stops and the middle part is shown as one changed block.</summary>
    public const int DefaultMaxEdits = 2000;

    /// <summary>Splits text into lines; "\r\n", "\n" and "\r" all end a line. An empty text has no lines.</summary>
    public static IReadOnlyList<string> SplitLines(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return text.EndsWith('\n') || text.EndsWith('\r') ? lines[..^1] : lines;
    }

    public static IReadOnlyList<DiffRow> Compare(string left, string right, int maxEdits = DefaultMaxEdits) =>
        Compare(SplitLines(left), SplitLines(right), maxEdits);

    public static IReadOnlyList<DiffRow> Compare(IReadOnlyList<string> left, IReadOnlyList<string> right, int maxEdits = DefaultMaxEdits)
    {
        // Same lines get the same number, so comparing is cheap.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string line)
        {
            if (!ids.TryGetValue(line, out var id)) ids[line] = id = ids.Count;
            return id;
        }
        var a = left.Select(Id).ToArray();
        var b = right.Select(Id).ToArray();

        // Lines that are the same at the start and the end don't need the search.
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;

        var ops = new List<Op>(a.Length + b.Length);
        for (var i = 0; i < prefix; i++) ops.Add(new Op(OpKind.Equal, i, i));
        var midA = a[prefix..^suffix];
        var midB = b[prefix..^suffix];
        var middle = Myers(midA, midB, maxEdits);
        if (middle is null)
        {
            // Too different to search exactly: all of the middle is shown as changed.
            for (var i = 0; i < midA.Length; i++) ops.Add(new Op(OpKind.Delete, prefix + i, -1));
            for (var j = 0; j < midB.Length; j++) ops.Add(new Op(OpKind.Insert, -1, prefix + j));
        }
        else
        {
            foreach (var op in middle) ops.Add(op with { A = op.A < 0 ? -1 : op.A + prefix, B = op.B < 0 ? -1 : op.B + prefix });
        }
        for (var i = 0; i < suffix; i++) ops.Add(new Op(OpKind.Equal, a.Length - suffix + i, b.Length - suffix + i));

        return ToRows(ops, left, right);
    }

    /// <summary>The part of a changed line that differs: start, and its length on each side (same start and end are left out).</summary>
    public static (int Start, int LeftLength, int RightLength) ChangedSpan(string left, string right)
    {
        var start = 0;
        while (start < left.Length && start < right.Length && left[start] == right[start]) start++;
        var end = 0;
        while (end < left.Length - start && end < right.Length - start && left[^(end + 1)] == right[^(end + 1)]) end++;
        return (start, left.Length - start - end, right.Length - start - end);
    }

    private enum OpKind { Equal, Delete, Insert }

    private readonly record struct Op(OpKind Kind, int A, int B);

    /// <summary>Removed and added lines between two unchanged parts are paired up as "changed" lines.</summary>
    private static List<DiffRow> ToRows(List<Op> ops, IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var rows = new List<DiffRow>(ops.Count);
        var deletes = new List<int>();
        var inserts = new List<int>();
        void Flush()
        {
            var pairs = Math.Min(deletes.Count, inserts.Count);
            for (var i = 0; i < pairs; i++)
                rows.Add(new DiffRow(DiffKind.Changed, deletes[i] + 1, left[deletes[i]], inserts[i] + 1, right[inserts[i]]));
            for (var i = pairs; i < deletes.Count; i++) rows.Add(new DiffRow(DiffKind.Removed, deletes[i] + 1, left[deletes[i]], null, null));
            for (var i = pairs; i < inserts.Count; i++) rows.Add(new DiffRow(DiffKind.Added, null, null, inserts[i] + 1, right[inserts[i]]));
            deletes.Clear();
            inserts.Clear();
        }
        foreach (var op in ops)
        {
            switch (op.Kind)
            {
                case OpKind.Delete: deletes.Add(op.A); break;
                case OpKind.Insert: inserts.Add(op.B); break;
                default:
                    Flush();
                    rows.Add(new DiffRow(DiffKind.Same, op.A + 1, left[op.A], op.B + 1, right[op.B]));
                    break;
            }
        }
        Flush();
        return rows;
    }

    /// <summary>
    /// The shortest list of deleted/inserted lines turning <paramref name="a"/> into <paramref name="b"/>
    /// (E. Myers, "An O(ND) Difference Algorithm", 1986), or null when more than <paramref name="maxEdits"/> are needed.
    /// </summary>
    private static List<Op>? Myers(int[] a, int[] b, int maxEdits)
    {
        int n = a.Length, m = b.Length;
        if (n == 0 || m == 0)
        {
            var simple = new List<Op>(n + m);
            for (var i = 0; i < n; i++) simple.Add(new Op(OpKind.Delete, i, -1));
            for (var j = 0; j < m; j++) simple.Add(new Op(OpKind.Insert, -1, j));
            return simple;
        }

        // trace[d][k + d] = furthest x reached on diagonal k after d edits.
        var trace = new List<int[]>();
        var limit = Math.Min(n + m, maxEdits);
        var found = -1;
        for (var d = 0; d <= limit && found < 0; d++)
        {
            var v = new int[2 * d + 1];
            var prev = d > 0 ? trace[d - 1] : null;
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (d == 0) x = 0;
                else if (k == -d || (k != d && prev![k - 1 + d - 1] < prev[k + 1 + d - 1])) x = prev![k + 1 + d - 1]; // down: insert
                else x = prev![k - 1 + d - 1] + 1; // right: delete
                var y = x - k;
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }
                v[k + d] = x;
                if (x >= n && y >= m) found = d;
            }
            trace.Add(v);
        }
        if (found < 0) return null;

        // Walk back from the end to the start.
        var ops = new List<Op>(n + m);
        int px = n, py = m;
        for (var d = found; d > 0; d--)
        {
            var prev = trace[d - 1];
            var k = px - py;
            var down = k == -d || (k != d && prev[k - 1 + d - 1] < prev[k + 1 + d - 1]);
            var prevK = down ? k + 1 : k - 1;
            var prevX = prev[prevK + d - 1];
            var prevY = prevX - prevK;
            var startX = down ? prevX : prevX + 1;
            var startY = down ? prevY + 1 : prevY;
            while (px > startX && py > startY)
            {
                px--;
                py--;
                ops.Add(new Op(OpKind.Equal, px, py));
            }
            if (down) ops.Add(new Op(OpKind.Insert, -1, prevY));
            else ops.Add(new Op(OpKind.Delete, prevX, -1));
            px = prevX;
            py = prevY;
        }
        while (px > 0 && py > 0)
        {
            px--;
            py--;
            ops.Add(new Op(OpKind.Equal, px, py));
        }
        ops.Reverse();
        return ops;
    }
}
