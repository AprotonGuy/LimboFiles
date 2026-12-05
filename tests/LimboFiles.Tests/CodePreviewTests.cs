using System.Text;
using LimboFiles.App.Services;
using LimboFiles.Core.Code;
using LimboFiles.Core.Data;
using LimboFiles.Core.Model;
using Microsoft.Data.Sqlite;

namespace LimboFiles.Tests;

/// <summary>v0.3.1: read-only code preview — recognising code, decoding text, colouring, the Code category.</summary>
public class CodePreviewTests
{
    private static List<(string Text, TokenKind Kind)> Tokens(string line, CodeFamily family)
    {
        var tokens = new List<CodeToken>();
        CodeTokenizer.Tokenize(line, family, LineState.Normal, tokens);
        return tokens.Select(t => (line.Substring(t.Start, t.Length), t.Kind)).ToList();
    }

    [Theory]
    [InlineData("index.html", "HTML", FileCategory.Code)]
    [InlineData("style.css", "CSS", FileCategory.Code)]
    [InlineData("main.js", "JavaScript", FileCategory.Code)]
    [InlineData("App.tsx", "TypeScript", FileCategory.Code)]
    [InlineData("package.json", "JSON", FileCategory.Code)]
    [InlineData("data.xml", "XML", FileCategory.Code)]
    [InlineData("Player.cs", "C#", FileCategory.Code)]
    [InlineData("Main.java", "Java", FileCategory.Code)]
    [InlineData("tool.py", "Python", FileCategory.Code)]
    [InlineData("Water.usf", "Shader", FileCategory.Code)]
    [InlineData("README.md", "Markdown", FileCategory.Document)]
    [InlineData("notes.txt", "Text", FileCategory.Document)]
    [InlineData("table.csv", "CSV", FileCategory.Document)]
    public void Code_and_text_files_are_recognised(string name, string language, FileCategory category)
    {
        var ext = FileCategorizer.NormalizeExtension(name);
        Assert.True(CodeFormats.IsText(ext));
        Assert.Equal(language, CodeFormats.LanguageOf(ext)!.Name);
        Assert.Equal(category, FileCategorizer.Categorize(ext));
    }

    [Theory]
    [InlineData("scene.gltf", FileCategory.Model3D)]
    [InlineData("logo.svg", FileCategory.Vector)]
    [InlineData("photo.png", FileCategory.Image)]
    [InlineData("report.pdf", FileCategory.Document)]
    public void Other_files_keep_their_category_and_viewer(string name, FileCategory category)
    {
        var ext = FileCategorizer.NormalizeExtension(name);
        Assert.False(CodeFormats.IsText(ext));
        Assert.Equal(category, FileCategorizer.Categorize(ext));
    }

    [Fact]
    public void Viewer_treats_code_as_code()
    {
        Assert.Equal(ViewerKind.Code, ViewerFormats.KindOf("html"));
        Assert.Equal(ViewerKind.Code, ViewerFormats.KindOf("json"));
        Assert.Equal(ViewerKind.Svg, ViewerFormats.KindOf("svg"));
        Assert.Equal(ViewerKind.None, ViewerFormats.KindOf("gltf"));
    }

    [Fact]
    public void Utf8_with_and_without_bom_is_decoded()
    {
        var text = "<p>Café ☕</p>\n";
        var plain = CodeText.Decode(Encoding.UTF8.GetBytes(text), Encoding.UTF8.GetByteCount(text));
        Assert.Equal(text, plain.Text);
        Assert.Equal("UTF-8", plain.EncodingName);
        Assert.Equal(2, plain.LineCount);

        var withBom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        var bom = CodeText.Decode(withBom, withBom.Length);
        Assert.Equal(text, bom.Text);
        Assert.Equal("UTF-8 (BOM)", bom.EncodingName);
    }

    [Fact]
    public void Utf16_and_old_windows_text_are_decoded()
    {
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hello\r\nworld")).ToArray();
        var decoded = CodeText.Decode(utf16, utf16.Length);
        Assert.Equal("hello\r\nworld", decoded.Text);
        Assert.Equal("UTF-16 LE", decoded.EncodingName);

        byte[] latin = [(byte)'c', (byte)'a', (byte)'f', 0xE9]; // "café" in Windows-1252: invalid as UTF-8
        var old = CodeText.Decode(latin, latin.Length);
        Assert.Equal("café", old.Text);
        Assert.Equal("Windows-1252", old.EncodingName);
    }

    [Fact]
    public void Binary_files_are_not_shown_as_text()
    {
        byte[] data = [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, 13];
        var result = CodeText.Decode(data, data.Length);
        Assert.True(result.IsBinary);
        Assert.Equal("", result.Text);
        Assert.Equal("Not a text file", CodePreview.FromText(result, "txt").Header);
    }

    [Fact]
    public void Long_files_are_cut_at_the_line_limit()
    {
        var text = string.Join("\n", Enumerable.Range(1, 1000).Select(i => $"line {i}"));
        var bytes = Encoding.UTF8.GetBytes(text);
        var result = CodeText.Decode(bytes, bytes.Length, maxLines: 300);
        Assert.True(result.Truncated);
        Assert.Equal(300, result.LineCount);
        Assert.EndsWith("line 300", result.Text);
        Assert.Equal("Text · first 300 lines · UTF-8", CodePreview.FromText(result, "txt").Header);
    }

    [Fact]
    public void A_cut_read_never_splits_a_character()
    {
        var bytes = Encoding.UTF8.GetBytes("ab€"); // € is 3 bytes
        var result = CodeText.Decode(bytes.AsSpan(0, 4), bytes.Length); // read stopped inside the €
        Assert.Equal("ab", result.Text);
        Assert.True(result.Truncated);
        Assert.False(result.IsBinary);
    }

    [Fact]
    public void Reading_a_file_from_disk_works_while_it_is_open_elsewhere()
    {
        var path = Path.Combine(Path.GetTempPath(), $"limbo-code-{Guid.NewGuid():N}.js");
        try
        {
            File.WriteAllText(path, "const a = 1;\nconsole.log(a);\n");
            using var other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var preview = CodePreview.FromFile(path, "js");
            Assert.Equal("JavaScript · 3 lines · UTF-8", preview.Header);
            Assert.StartsWith("const a", preview.Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Html_tags_attributes_strings_and_comments_are_coloured()
    {
        var tokens = Tokens("<a class=\"btn\" href='#work'>See &amp; go</a>", CodeFamily.Markup);
        Assert.Contains(("<a", TokenKind.Tag), tokens);
        Assert.Contains(("class", TokenKind.Attribute), tokens);
        Assert.Contains(("\"btn\"", TokenKind.String), tokens);
        Assert.Contains(("'#work'", TokenKind.String), tokens);
        Assert.Contains(("&amp;", TokenKind.Number), tokens);
        Assert.Contains(("</a", TokenKind.Tag), tokens);
        Assert.DoesNotContain(tokens, t => t.Text.Contains("See"));

        var lines = CodeTokenizer.TokenizeAll("<!-- start\nstill comment -->\n<div\n  id=\"x\">", CodeFamily.Markup);
        Assert.Equal(TokenKind.Comment, lines[1].Single().Kind);
        Assert.Contains(lines[3], t => t.Kind == TokenKind.Attribute); // attribute on the next line of a tag
    }

    [Fact]
    public void Css_selectors_properties_and_values_are_coloured()
    {
        Assert.Contains(("hero", TokenKind.Tag), Tokens(".hero {", CodeFamily.Css));
        var declaration = Tokens("  background: #3d86f0; padding: 12px 20px;", CodeFamily.Css);
        Assert.Contains(("background", TokenKind.Property), declaration);
        Assert.Contains(("#3d86f0", TokenKind.Number), declaration);
        Assert.Contains(("12px", TokenKind.Number), declaration);
        Assert.Contains(("@media", TokenKind.Keyword), Tokens("@media (max-width: 600px) {", CodeFamily.Css));

        var oneLine = Tokens(":root { --accent: #3d86f0; } .b { color: red; }", CodeFamily.Css);
        Assert.Contains(("root", TokenKind.Tag), oneLine);
        Assert.Contains(("--accent", TokenKind.Property), oneLine);
        Assert.Contains(("#3d86f0", TokenKind.Number), oneLine);
        Assert.Contains(("b", TokenKind.Tag), oneLine);
        Assert.Contains(("color", TokenKind.Property), oneLine);
    }

    [Fact]
    public void C_like_keywords_strings_calls_and_comments_are_coloured()
    {
        var tokens = Tokens("const hero = document.querySelector('.hero'); // find it", CodeFamily.CLike);
        Assert.Contains(("const", TokenKind.Keyword), tokens);
        Assert.Contains(("querySelector", TokenKind.Property), tokens);
        Assert.Contains(("'.hero'", TokenKind.String), tokens);
        Assert.Contains(("// find it", TokenKind.Comment), tokens);
        Assert.Contains(("#include", TokenKind.Keyword), Tokens("#include \"Engine.h\"", CodeFamily.CLike));
        Assert.Contains(("\"a \\\" b\"", TokenKind.String), Tokens("x = \"a \\\" b\";", CodeFamily.CLike));

        var lines = CodeTokenizer.TokenizeAll("/* one\n two */ int x = 0x1F;", CodeFamily.CLike);
        Assert.Equal(TokenKind.Comment, lines[0].Single().Kind);
        Assert.Equal(TokenKind.Comment, lines[1][0].Kind);
        Assert.Contains(lines[1], t => t.Kind == TokenKind.Keyword);
        Assert.Contains(lines[1], t => t.Kind == TokenKind.Number);
    }

    [Fact]
    public void Json_keys_and_values_differ()
    {
        var tokens = Tokens("  \"name\": \"studio\", \"private\": true, \"port\": 8080", CodeFamily.Json);
        Assert.Contains(("\"name\"", TokenKind.Property), tokens);
        Assert.Contains(("\"studio\"", TokenKind.String), tokens);
        Assert.Contains(("true", TokenKind.Keyword), tokens);
        Assert.Contains(("8080", TokenKind.Number), tokens);
    }

    [Fact]
    public void Hash_comment_languages_and_config_files_are_coloured()
    {
        var python = Tokens("def build(path):  # make it", CodeFamily.Hash);
        Assert.Contains(("def", TokenKind.Keyword), python);
        Assert.Contains(("# make it", TokenKind.Comment), python);
        Assert.Contains(("name", TokenKind.Property), Tokens("name: studio-nightfall", CodeFamily.Hash));
        Assert.Contains(("[server]", TokenKind.Tag), Tokens("[server]", CodeFamily.Hash));
        Assert.Contains(("$path", TokenKind.Attribute), Tokens("Write-Host $path", CodeFamily.Hash));
    }

    [Fact]
    public void Markdown_headings_and_code_fences_are_coloured()
    {
        var lines = CodeTokenizer.TokenizeAll("# Title\ntext with `code`\n```js\nlet a;\n```\nafter", CodeFamily.Markdown);
        Assert.Equal(TokenKind.Heading, lines[0].Single().Kind);
        Assert.Contains(lines[1], t => t.Kind == TokenKind.String);
        Assert.All(lines.Skip(2).Take(3), l => Assert.Equal(TokenKind.String, l.Single().Kind));
        Assert.Empty(lines[5]);
    }

    [Fact]
    public void Plain_text_and_odd_input_never_throw()
    {
        foreach (var family in Enum.GetValues<CodeFamily>())
        {
            foreach (var line in new[] { "", "\"", "'", "<", "</", "<!--", "/*", "*/", "@", "$", "#", "0x", "1e", "&;", "[", "](", "-", ":", "=" })
                CodeTokenizer.TokenizeAll(line + "\n" + line, family);
        }
        Assert.Empty(Tokens("anything at all <b>", CodeFamily.Plain));
    }

    [Fact]
    public void Database_upgrade_moves_existing_code_files_to_the_code_category()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"limbo-v7-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "old.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = LimboDatabase.Schema.V1 + """
                    PRAGMA user_version = 1;
                    INSERT INTO items (id, original_name, extension, category, size_bytes, imported_at_utc, state)
                    VALUES ('00000000000000000000000000000001', 'index.html', 'html', 0, 10, '2026-01-01T00:00:00.0000000Z', 1),
                           ('00000000000000000000000000000002', 'data.json', 'json', 3, 10, '2026-01-01T00:00:00.0000000Z', 1),
                           ('00000000000000000000000000000003', 'notes.txt', 'txt', 3, 10, '2026-01-01T00:00:00.0000000Z', 1),
                           ('00000000000000000000000000000004', 'site.zip', 'zip', 2, 10, '2026-01-01T00:00:00.0000000Z', 1);
                    INSERT INTO archive_entries (item_id, entry_path, is_directory, size_bytes, compressed_bytes, category)
                    VALUES ('00000000000000000000000000000004', 'web/Main.JS', 0, 5, 5, 0),
                           ('00000000000000000000000000000004', 'web.v2/readme', 0, 5, 5, 0),
                           ('00000000000000000000000000000004', 'img/a.png', 0, 5, 5, 1);
                    """;
                command.ExecuteNonQuery();
            }

            var db = new LimboDatabase(path);
            db.Migrate();

            var items = new ItemRepository(db);
            Assert.Equal(FileCategory.Code, items.Get("00000000000000000000000000000001")!.Category);
            Assert.Equal(FileCategory.Code, items.Get("00000000000000000000000000000002")!.Category);
            Assert.Equal(FileCategory.Document, items.Get("00000000000000000000000000000003")!.Category);
            Assert.Equal(FileCategory.Archive, items.Get("00000000000000000000000000000004")!.Category);

            using var check = db.Open();
            using var entries = check.CreateCommand();
            entries.CommandText = "SELECT entry_path, category FROM entries ORDER BY entry_path;";
            using var reader = entries.ExecuteReader();
            var categories = new Dictionary<string, long>();
            while (reader.Read()) categories[reader.GetString(0)] = reader.GetInt64(1);
            Assert.Equal(7, categories["web/Main.JS"]);
            Assert.Equal(0, categories["web.v2/readme"]);
            Assert.Equal(1, categories["img/a.png"]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
