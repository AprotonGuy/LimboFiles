namespace LimboFiles.Core.Code;

public enum TokenKind { Comment, String, Keyword, Number, Tag, Attribute, Property, Heading }

/// <summary>A coloured piece of one line. Text without a token keeps the normal text colour.</summary>
public readonly record struct CodeToken(int Start, int Length, TokenKind Kind);

/// <summary>What carries over from one line to the next (comments and tags can span lines).</summary>
public enum LineState { Normal, BlockComment, MarkupComment, InTag, Fence }

/// <summary>
/// A small, forgiving line-by-line colouring for the read-only preview. It is not a parser: it only needs to make
/// code easier to read, so unusual constructs simply stay in the normal text colour.
/// </summary>
public static class CodeTokenizer
{
    private static readonly HashSet<string> CKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch", "char", "class", "const",
        "constexpr", "continue", "def", "default", "delete", "do", "double", "dynamic", "else", "enum", "export", "extends",
        "extern", "false", "final", "finally", "float", "fn", "for", "foreach", "from", "func", "function", "get", "go", "if",
        "impl", "implements", "import", "in", "include", "inline", "inout", "instanceof", "int", "interface", "internal",
        "is", "let", "long", "match", "mod", "mut", "namespace", "new", "nil", "null", "nullptr", "object", "of", "out",
        "override", "package", "private", "protected", "pub", "public", "readonly", "ref", "return", "sealed", "self",
        "set", "short", "static", "string", "struct", "super", "switch", "template", "this", "throw", "throws", "true",
        "try", "type", "typedef", "typeof", "uint", "uniform", "unsigned", "use", "using", "val", "var", "virtual", "void",
        "volatile", "where", "while", "yield", "float2", "float3", "float4", "half", "vec2", "vec3", "vec4", "mat3", "mat4",
        "sampler2D", "Texture2D", "echo", "elseif", "endif",
    };

    private static readonly HashSet<string> HashKeywords = new(StringComparer.Ordinal)
    {
        "and", "as", "assert", "async", "await", "begin", "break", "case", "class", "continue", "def", "del", "do", "done",
        "elif", "else", "end", "esac", "except", "export", "extends", "false", "fi", "finally", "for", "foreach", "from",
        "func", "function", "global", "if", "import", "in", "is", "lambda", "local", "nil", "None", "not", "null", "or",
        "param", "pass", "process", "raise", "return", "self", "signal", "switch", "then", "true", "True", "False", "try",
        "until", "var", "while", "with", "yield", "const", "enum", "match", "onready", "require",
    };

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "add", "all", "alter", "and", "as", "asc", "begin", "between", "by", "case", "check", "commit", "constraint", "create",
        "default", "delete", "desc", "distinct", "drop", "else", "end", "exists", "foreign", "from", "group", "having", "if",
        "in", "index", "inner", "insert", "integer", "into", "is", "join", "key", "left", "like", "limit", "not", "null",
        "on", "or", "order", "outer", "primary", "real", "references", "right", "rollback", "select", "set", "table", "text",
        "then", "union", "unique", "update", "values", "varchar", "view", "when", "where", "with",
    };

    /// <summary>Colours one line. Returns the state the next line starts in.</summary>
    public static LineState Tokenize(string line, CodeFamily family, LineState state, List<CodeToken> output) => family switch
    {
        CodeFamily.Markup => Markup(line, state, output),
        CodeFamily.Css => Css(line, state, output),
        CodeFamily.CLike => CLike(line, state, output),
        CodeFamily.Hash => Hash(line, output),
        CodeFamily.Json => Json(line, state, output),
        CodeFamily.Sql => Sql(line, state, output),
        CodeFamily.Markdown => Markdown(line, state, output),
        _ => LineState.Normal,
    };

    /// <summary>Colours a whole text (handy for tests and small previews).</summary>
    public static List<List<CodeToken>> TokenizeAll(string text, CodeFamily family)
    {
        var result = new List<List<CodeToken>>();
        var state = LineState.Normal;
        foreach (var line in text.Split('\n'))
        {
            var tokens = new List<CodeToken>();
            state = Tokenize(line.TrimEnd('\r'), family, state, tokens);
            result.Add(tokens);
        }
        return result;
    }

    // ===================== Families =====================

    private static LineState Markup(string s, LineState state, List<CodeToken> o)
    {
        var i = 0;
        while (i < s.Length)
        {
            if (state == LineState.MarkupComment)
            {
                var end = s.IndexOf("-->", i, StringComparison.Ordinal);
                var stop = end < 0 ? s.Length : end + 3;
                o.Add(new(i, stop - i, TokenKind.Comment));
                i = stop;
                if (end >= 0) state = LineState.Normal;
                continue;
            }
            if (state == LineState.InTag)
            {
                var c = s[i];
                if (c == '>' || (c == '/' && At(s, i + 1) == '>') || (c == '?' && At(s, i + 1) == '>'))
                {
                    var len = c == '>' ? 1 : 2;
                    o.Add(new(i, len, TokenKind.Tag));
                    i += len;
                    state = LineState.Normal;
                }
                else if (c is '"' or '\'') i = String(s, i, c, o, allowEscape: false);
                else if (IsIdentStart(c))
                {
                    var end = Ident(s, i, extra: ":-.");
                    o.Add(new(i, end - i, TokenKind.Attribute));
                    i = end;
                }
                else i++;
                continue;
            }
            if (s[i] == '<')
            {
                if (string.CompareOrdinal(s, i, "<!--", 0, 4) == 0)
                {
                    state = LineState.MarkupComment;
                    continue;
                }
                var start = i;
                var j = i + 1;
                if (j < s.Length && s[j] is '/' or '!' or '?') j++;
                if (j < s.Length && IsIdentStart(s[j]))
                {
                    var end = Ident(s, j, extra: ":-.");
                    o.Add(new(start, end - start, TokenKind.Tag));
                    i = end;
                    state = LineState.InTag;
                    continue;
                }
            }
            else if (s[i] == '&')
            {
                var semi = s.IndexOf(';', i);
                if (semi > i && semi - i <= 10 && s.AsSpan(i + 1, semi - i - 1).IndexOfAny(" <&") < 0)
                {
                    o.Add(new(i, semi - i + 1, TokenKind.Number));
                    i = semi + 1;
                    continue;
                }
            }
            i++;
        }
        return state;
    }

    private static LineState Css(string s, LineState state, List<CodeToken> o)
    {
        var selectorLine = s.Contains('{') || s.TrimEnd().EndsWith(',');
        var i = 0;
        while (i < s.Length)
        {
            if (state == LineState.BlockComment)
            {
                i = BlockComment(s, i, o, ref state);
                continue;
            }
            var c = s[i];
            if (c == '/' && At(s, i + 1) == '*') { state = LineState.BlockComment; continue; }
            if (c == '/' && At(s, i + 1) == '/') { o.Add(new(i, s.Length - i, TokenKind.Comment)); break; }
            if (c is '"' or '\'') { i = String(s, i, c, o, allowEscape: true); continue; }
            // Selector text runs up to "{"; inside "{ … }" on the same line come declarations (".a { color: red; }").
            if (c == '{') { selectorLine = false; i++; continue; }
            if (c == '}') { selectorLine = s.IndexOf('{', i) >= 0; i++; continue; }
            if (c == '@' && i + 1 < s.Length && IsIdentStart(s[i + 1]))
            {
                var end = Ident(s, i + 1, extra: "-");
                o.Add(new(i, end - i, TokenKind.Keyword));
                i = end;
                continue;
            }
            if (c == '#' && !selectorLine && i + 1 < s.Length && Uri.IsHexDigit(s[i + 1]))
            {
                var end = i + 1;
                while (end < s.Length && Uri.IsHexDigit(s[end])) end++;
                o.Add(new(i, end - i, TokenKind.Number));
                i = end;
                continue;
            }
            if (char.IsDigit(c) || (c == '.' && char.IsDigit(At(s, i + 1)) && !selectorLine))
            {
                i = Number(s, i, o, units: true);
                continue;
            }
            if (IsIdentStart(c) || c == '-')
            {
                var end = Ident(s, i, extra: "-");
                if (end == i) { i++; continue; }
                if (selectorLine) o.Add(new(i, end - i, TokenKind.Tag));
                else if (NextNonSpace(s, end) == ':') o.Add(new(i, end - i, TokenKind.Property));
                i = end;
                continue;
            }
            i++;
        }
        return state;
    }

    private static LineState CLike(string s, LineState state, List<CodeToken> o)
    {
        var i = 0;
        var trimmed = s.TrimStart();
        if (state == LineState.Normal && trimmed.StartsWith('#') && !trimmed.StartsWith("#!"))
        {
            // Preprocessor: #include, #define, #pragma…
            var start = s.Length - trimmed.Length;
            var end = Ident(s, start + 1, extra: "");
            o.Add(new(start, end - start, TokenKind.Keyword));
            i = end;
        }
        while (i < s.Length)
        {
            if (state == LineState.BlockComment)
            {
                i = BlockComment(s, i, o, ref state);
                continue;
            }
            var c = s[i];
            if (c == '/' && At(s, i + 1) == '/') { o.Add(new(i, s.Length - i, TokenKind.Comment)); break; }
            if (c == '/' && At(s, i + 1) == '*') { state = LineState.BlockComment; continue; }
            if (c is '"' or '\'' or '`') { i = String(s, i, c, o, allowEscape: true); continue; }
            if (char.IsDigit(c)) { i = Number(s, i, o, units: false); continue; }
            if (c == '@' && i + 1 < s.Length && IsIdentStart(s[i + 1]))
            {
                var end = Ident(s, i + 1, extra: "");
                o.Add(new(i, end - i, TokenKind.Attribute));
                i = end;
                continue;
            }
            if (IsIdentStart(c) || c == '$')
            {
                var end = Ident(s, i + 1, extra: "$");
                var word = s[i..end];
                if (CKeywords.Contains(word)) o.Add(new(i, end - i, TokenKind.Keyword));
                else if (NextNonSpace(s, end) == '(') o.Add(new(i, end - i, TokenKind.Property));
                i = end;
                continue;
            }
            i++;
        }
        return state;
    }

    private static LineState Hash(string s, List<CodeToken> o)
    {
        var trimmed = s.TrimStart();
        var indent = s.Length - trimmed.Length;
        if (trimmed.StartsWith(';')) { o.Add(new(indent, trimmed.Length, TokenKind.Comment)); return LineState.Normal; }
        if (trimmed.StartsWith('[') && trimmed.TrimEnd().EndsWith(']'))
        {
            o.Add(new(indent, trimmed.TrimEnd().Length, TokenKind.Tag)); // INI / TOML section
            return LineState.Normal;
        }
        var i = 0;
        // key: value / key = value at the start of a line (YAML, TOML, INI)
        if (trimmed.Length > 0 && (IsIdentStart(trimmed[0]) || trimmed[0] == '"'))
        {
            var start = indent;
            var end = trimmed[0] == '"' ? s.IndexOf('"', start + 1) + 1 : Ident(s, start, extra: "-.");
            if (end > start)
            {
                var pos = end;
                while (pos < s.Length && s[pos] is ' ' or '\t') pos++;
                var next = At(s, pos);
                if ((next == ':' && At(s, pos + 1) is ' ' or '\t' or '\0') || (next == '=' && At(s, pos + 1) != '='))
                {
                    o.Add(new(start, end - start, TokenKind.Property));
                    i = end;
                }
            }
        }
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '#') { o.Add(new(i, s.Length - i, TokenKind.Comment)); break; }
            if (c is '"' or '\'') { i = String(s, i, c, o, allowEscape: true); continue; }
            if (char.IsDigit(c) && (i == 0 || !IsIdentPart(s[i - 1]))) { i = Number(s, i, o, units: false); continue; }
            if (c is '$' or '@' && i + 1 < s.Length && (IsIdentStart(s[i + 1]) || s[i + 1] == '{'))
            {
                var end = Ident(s, i + 1 + (s[i + 1] == '{' ? 1 : 0), extra: ":");
                if (end < s.Length && s[end] == '}') end++;
                o.Add(new(i, end - i, TokenKind.Attribute));
                i = end;
                continue;
            }
            if (IsIdentStart(c))
            {
                var end = Ident(s, i, extra: "-");
                var word = s[i..end];
                if (HashKeywords.Contains(word)) o.Add(new(i, end - i, TokenKind.Keyword));
                else if (NextNonSpace(s, end) == '(') o.Add(new(i, end - i, TokenKind.Property));
                i = end;
                continue;
            }
            i++;
        }
        return LineState.Normal;
    }

    private static LineState Json(string s, LineState state, List<CodeToken> o)
    {
        var i = 0;
        while (i < s.Length)
        {
            if (state == LineState.BlockComment)
            {
                i = BlockComment(s, i, o, ref state);
                continue;
            }
            var c = s[i];
            if (c == '/' && At(s, i + 1) == '/') { o.Add(new(i, s.Length - i, TokenKind.Comment)); break; }
            if (c == '/' && At(s, i + 1) == '*') { state = LineState.BlockComment; continue; }
            if (c == '"')
            {
                var end = StringEnd(s, i, '"', allowEscape: true);
                o.Add(new(i, end - i, NextNonSpace(s, end) == ':' ? TokenKind.Property : TokenKind.String));
                i = end;
                continue;
            }
            if (char.IsDigit(c) || (c == '-' && char.IsDigit(At(s, i + 1)))) { i = Number(s, i, o, units: false); continue; }
            if (IsIdentStart(c))
            {
                var end = Ident(s, i, extra: "");
                if (s[i..end] is "true" or "false" or "null") o.Add(new(i, end - i, TokenKind.Keyword));
                i = end;
                continue;
            }
            i++;
        }
        return state;
    }

    private static LineState Sql(string s, LineState state, List<CodeToken> o)
    {
        var i = 0;
        while (i < s.Length)
        {
            if (state == LineState.BlockComment)
            {
                i = BlockComment(s, i, o, ref state);
                continue;
            }
            var c = s[i];
            if (c == '-' && At(s, i + 1) == '-') { o.Add(new(i, s.Length - i, TokenKind.Comment)); break; }
            if (c == '/' && At(s, i + 1) == '*') { state = LineState.BlockComment; continue; }
            if (c is '\'' or '"') { i = String(s, i, c, o, allowEscape: false); continue; }
            if (char.IsDigit(c)) { i = Number(s, i, o, units: false); continue; }
            if (IsIdentStart(c))
            {
                var end = Ident(s, i, extra: "");
                if (SqlKeywords.Contains(s[i..end])) o.Add(new(i, end - i, TokenKind.Keyword));
                i = end;
                continue;
            }
            i++;
        }
        return state;
    }

    private static LineState Markdown(string s, LineState state, List<CodeToken> o)
    {
        var trimmed = s.TrimStart();
        if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
        {
            o.Add(new(0, s.Length, TokenKind.String));
            return state == LineState.Fence ? LineState.Normal : LineState.Fence;
        }
        if (state == LineState.Fence)
        {
            if (s.Length > 0) o.Add(new(0, s.Length, TokenKind.String));
            return state;
        }
        if (trimmed.StartsWith('#')) { o.Add(new(0, s.Length, TokenKind.Heading)); return state; }
        if (trimmed.StartsWith('>')) { o.Add(new(0, s.Length, TokenKind.Comment)); return state; }
        var indent = s.Length - trimmed.Length;
        if (trimmed.Length > 1 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ') o.Add(new(indent, 1, TokenKind.Keyword));
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '`')
            {
                var end = s.IndexOf('`', i + 1);
                if (end < 0) break;
                o.Add(new(i, end - i + 1, TokenKind.String));
                i = end;
            }
            else if (s[i] == '[')
            {
                var close = s.IndexOf("](", i, StringComparison.Ordinal);
                var paren = close < 0 ? -1 : s.IndexOf(')', close);
                if (paren < 0) continue;
                o.Add(new(i, close - i + 1, TokenKind.Attribute));
                o.Add(new(close + 1, paren - close, TokenKind.Comment));
                i = paren;
            }
        }
        return state;
    }

    // ===================== Helpers =====================

    private static char At(string s, int i) => i >= 0 && i < s.Length ? s[i] : '\0';

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int Ident(string s, int i, string extra)
    {
        while (i < s.Length && (IsIdentPart(s[i]) || extra.Contains(s[i]))) i++;
        return i;
    }

    private static char NextNonSpace(string s, int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t') i++;
        return At(s, i);
    }

    private static int StringEnd(string s, int i, char quote, bool allowEscape)
    {
        var j = i + 1;
        while (j < s.Length)
        {
            if (allowEscape && s[j] == '\\') { j += 2; continue; }
            if (s[j] == quote) return j + 1;
            j++;
        }
        return s.Length;
    }

    private static int String(string s, int i, char quote, List<CodeToken> o, bool allowEscape)
    {
        var end = Math.Min(StringEnd(s, i, quote, allowEscape), s.Length);
        o.Add(new(i, end - i, TokenKind.String));
        return end;
    }

    private static int Number(string s, int i, List<CodeToken> o, bool units)
    {
        var j = i;
        if (s[j] == '-') j++;
        if (At(s, j) == '0' && At(s, j + 1) is 'x' or 'X')
        {
            j += 2;
            while (j < s.Length && Uri.IsHexDigit(s[j])) j++;
        }
        else
        {
            while (j < s.Length && (char.IsDigit(s[j]) || s[j] is '.' or '_')) j++;
            if (At(s, j) is 'e' or 'E' && (char.IsDigit(At(s, j + 1)) || At(s, j + 1) is '-' or '+')) { j += 2; while (j < s.Length && char.IsDigit(s[j])) j++; }
            if (units) while (j < s.Length && (char.IsLetter(s[j]) || s[j] == '%')) j++;
            else while (j < s.Length && s[j] is 'f' or 'F' or 'd' or 'D' or 'm' or 'M' or 'u' or 'U' or 'l' or 'L') j++;
        }
        o.Add(new(i, j - i, TokenKind.Number));
        return j;
    }

    private static int BlockComment(string s, int i, List<CodeToken> o, ref LineState state)
    {
        var end = s.IndexOf("*/", i + (s.AsSpan(i).StartsWith("/*") ? 2 : 0), StringComparison.Ordinal);
        var stop = end < 0 ? s.Length : end + 2;
        o.Add(new(i, stop - i, TokenKind.Comment));
        if (end >= 0) state = LineState.Normal;
        return stop;
    }
}
