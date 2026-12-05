using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using LimboFiles.App.Services;
using LimboFiles.Core.Code;

namespace LimboFiles.App.Controls;

/// <summary>
/// Read-only code view with line numbers and LIMBOFILES' own colours (they follow the dark/light theme via the
/// Code.* brushes). Used small in the details panel and full size in the Preview window. Nothing is ever written back.
/// </summary>
public sealed class CodeView : ContentControl
{
    public static readonly DependencyProperty CodeProperty = DependencyProperty.Register(
        nameof(Code), typeof(CodePreview), typeof(CodeView), new PropertyMetadata(null, (d, _) => ((CodeView)d).Load()));

    public static readonly DependencyProperty WordWrapProperty = DependencyProperty.Register(
        nameof(WordWrap), typeof(bool), typeof(CodeView), new PropertyMetadata(false, (d, e) => ((CodeView)d).Editor.WordWrap = (bool)e.NewValue));

    public static readonly DependencyProperty SearchTextProperty = DependencyProperty.Register(
        nameof(SearchText), typeof(string), typeof(CodeView), new PropertyMetadata("", (d, _) => ((CodeView)d).UpdateSearch()));

    public static readonly DependencyProperty CodeFontSizeProperty = DependencyProperty.Register(
        nameof(CodeFontSize), typeof(double), typeof(CodeView), new PropertyMetadata(13.0, (d, e) => ((CodeView)d).Editor.FontSize = (double)e.NewValue));

    /// <summary>Static preview (details panel): no scroll bars, no caret, clicks go to the panel underneath.</summary>
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(CodeView), new PropertyMetadata(false, (d, _) => ((CodeView)d).ApplyCompact()));

    private readonly TokenColorizer _colorizer = new();
    private readonly MatchColorizer _matches = new();
    private string _text = "";

    public CodeView()
    {
        Editor = new TextEditor
        {
            IsReadOnly = true,
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Cascadia Mono, Cascadia Code, Consolas, Courier New"),
            FontSize = 13,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 8, 0, 8),
        };
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.AllowScrollBelowDocument = false;
        Editor.Options.HighlightCurrentLine = false;
        Editor.TextArea.TextView.LineTransformers.Add(_colorizer);
        Editor.TextArea.TextView.LineTransformers.Add(_matches);
        AutomationProperties.SetName(Editor, "Code");
        Content = Editor;
        ApplyTheme();
    }

    /// <summary>The underlying AvalonEdit editor (read-only).</summary>
    public TextEditor Editor { get; }

    public CodePreview? Code
    {
        get => (CodePreview?)GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    public bool WordWrap
    {
        get => (bool)GetValue(WordWrapProperty);
        set => SetValue(WordWrapProperty, value);
    }

    public string SearchText
    {
        get => (string)GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public double CodeFontSize
    {
        get => (double)GetValue(CodeFontSizeProperty);
        set => SetValue(CodeFontSizeProperty, value);
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    /// <summary>How often <see cref="SearchText"/> occurs (case-insensitive).</summary>
    public int MatchCount { get; private set; }

    /// <summary>1-based number of the match last jumped to, or 0.</summary>
    public int CurrentMatch { get; private set; }

    public event EventHandler? MatchesChanged;

    public string Text => _text;

    private void Load()
    {
        var code = Code;
        _text = code is { IsBinary: false } ? code.Text : "";
        var family = code?.Language.Family ?? CodeFamily.Plain;
        _colorizer.Family = family;
        _colorizer.States = LineStates(_text, family);
        Editor.Document = new TextDocument(_text) { UndoStack = { SizeLimit = 0 } };
        Editor.ScrollToHome();
        UpdateSearch();
    }

    private static LineState[] LineStates(string text, CodeFamily family)
    {
        if (family == CodeFamily.Plain) return [];
        var states = new List<LineState>();
        var tokens = new List<CodeToken>();
        var state = LineState.Normal;
        var start = 0;
        while (true)
        {
            var end = text.IndexOf('\n', start);
            var line = end < 0 ? text[start..] : text[start..end];
            states.Add(state);
            tokens.Clear();
            state = CodeTokenizer.Tokenize(line.TrimEnd('\r'), family, state, tokens);
            if (end < 0) break;
            start = end + 1;
        }
        return [.. states];
    }

    private void UpdateSearch()
    {
        var query = SearchText ?? "";
        _matches.Query = query;
        MatchCount = 0;
        CurrentMatch = 0;
        if (query.Length > 0)
        {
            var i = 0;
            while ((i = _text.IndexOf(query, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                MatchCount++;
                i += query.Length;
            }
        }
        Editor.TextArea.TextView.Redraw();
        MatchesChanged?.Invoke(this, EventArgs.Empty);
        if (MatchCount > 0) FindNext(fromStart: true);
    }

    /// <summary>Selects the next (or previous) match and scrolls it into view. Wraps around at the end.</summary>
    public void FindNext(bool backwards = false, bool fromStart = false)
    {
        var query = SearchText ?? "";
        if (query.Length == 0 || MatchCount == 0) return;
        var area = Editor.TextArea;
        int found;
        if (backwards)
        {
            var before = Editor.SelectionLength > 0 ? Editor.SelectionStart : area.Caret.Offset;
            found = before > 0 ? _text.LastIndexOf(query, before - 1, StringComparison.OrdinalIgnoreCase) : -1;
            if (found < 0) found = _text.LastIndexOf(query, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var from = fromStart ? 0 : area.Selection.IsEmpty ? area.Caret.Offset : Editor.SelectionStart + Editor.SelectionLength;
            found = _text.IndexOf(query, Math.Min(from, _text.Length), StringComparison.OrdinalIgnoreCase);
            if (found < 0) found = _text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        }
        if (found < 0) return;
        Editor.Select(found, query.Length);
        var line = Editor.Document.GetLineByOffset(found);
        Editor.ScrollTo(line.LineNumber, found - line.Offset);
        CurrentMatch = CountBefore(found, query) + 1;
        MatchesChanged?.Invoke(this, EventArgs.Empty);
    }

    private int CountBefore(int offset, string query)
    {
        var count = 0;
        var i = 0;
        while ((i = _text.IndexOf(query, i, StringComparison.OrdinalIgnoreCase)) >= 0 && i < offset)
        {
            count++;
            i += query.Length;
        }
        return count;
    }

    private void ApplyCompact()
    {
        var compact = IsCompact;
        Editor.HorizontalScrollBarVisibility = compact ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        Editor.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        Editor.IsHitTestVisible = !compact;
        Editor.Focusable = !compact;
        Editor.TextArea.Caret.CaretBrush = compact ? Brushes.Transparent : Brush("Limbo.Text");
    }

    private void ApplyTheme()
    {
        Editor.Background = Brush("Code.Bg");
        Editor.Foreground = Brush("Limbo.Text");
        Editor.LineNumbersForeground = Brush("Code.LineNumber");
        Editor.TextArea.SelectionBrush = Brush("Code.Selection");
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.SelectionCornerRadius = 2;
        Editor.TextArea.Caret.CaretBrush = Brush("Limbo.Text");
        foreach (var margin in Editor.TextArea.LeftMargins)
        {
            if (margin is System.Windows.Shapes.Line separator) separator.Stroke = Brushes.Transparent;
            else if (margin is LineNumberMargin numbers) numbers.Margin = new Thickness(10, 0, 14, 0);
        }
        _colorizer.Brushes = new Dictionary<TokenKind, Brush>
        {
            [TokenKind.Comment] = Brush("Code.Comment"),
            [TokenKind.String] = Brush("Code.String"),
            [TokenKind.Keyword] = Brush("Code.Keyword"),
            [TokenKind.Number] = Brush("Code.Number"),
            [TokenKind.Tag] = Brush("Code.Tag"),
            [TokenKind.Attribute] = Brush("Code.Attribute"),
            [TokenKind.Property] = Brush("Code.Property"),
            [TokenKind.Heading] = Brush("Code.Keyword"),
        };
        _matches.Brush = Brush("Code.Match");
    }

    private static Brush Brush(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Colours each visible line with <see cref="CodeTokenizer"/>, starting from the state precomputed for that line.</summary>
    private sealed class TokenColorizer : DocumentColorizingTransformer
    {
        private readonly List<CodeToken> _tokens = [];
        public CodeFamily Family { get; set; }
        public LineState[] States { get; set; } = [];
        public Dictionary<TokenKind, Brush> Brushes { get; set; } = [];

        protected override void ColorizeLine(DocumentLine line)
        {
            var index = line.LineNumber - 1;
            if (Family == CodeFamily.Plain || index >= States.Length || line.Length == 0) return;
            var text = CurrentContext.Document.GetText(line);
            _tokens.Clear();
            CodeTokenizer.Tokenize(text, Family, States[index], _tokens);
            foreach (var token in _tokens)
            {
                var start = line.Offset + Math.Max(0, token.Start);
                var end = Math.Min(line.EndOffset, start + token.Length);
                if (end <= start || !Brushes.TryGetValue(token.Kind, out var brush)) continue;
                var italic = token.Kind == TokenKind.Comment;
                var bold = token.Kind == TokenKind.Heading;
                ChangeLinePart(start, end, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(brush);
                    if (!italic && !bold) return;
                    var face = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily, italic ? FontStyles.Italic : face.Style,
                        bold ? FontWeights.SemiBold : face.Weight, face.Stretch));
                });
            }
        }
    }

    /// <summary>Marks every occurrence of the search text.</summary>
    private sealed class MatchColorizer : DocumentColorizingTransformer
    {
        public string Query { get; set; } = "";
        public Brush Brush { get; set; } = System.Windows.Media.Brushes.Transparent;

        protected override void ColorizeLine(DocumentLine line)
        {
            if (Query.Length == 0 || line.Length < Query.Length) return;
            var text = CurrentContext.Document.GetText(line);
            var i = 0;
            while ((i = text.IndexOf(Query, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                ChangeLinePart(line.Offset + i, line.Offset + i + Query.Length, e => e.TextRunProperties.SetBackgroundBrush(Brush));
                i += Query.Length;
            }
        }
    }
}
