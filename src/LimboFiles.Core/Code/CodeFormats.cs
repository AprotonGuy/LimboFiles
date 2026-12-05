namespace LimboFiles.Core.Code;

/// <summary>How a text file is coloured. One tokenizer handles them all with a few per-family rules.</summary>
public enum CodeFamily
{
    /// <summary>No colours: plain text, logs, CSV.</summary>
    Plain,
    /// <summary>HTML, XML, XAML, SVG source, Vue/Svelte templates.</summary>
    Markup,
    /// <summary>CSS, SCSS, Less.</summary>
    Css,
    /// <summary>C-style languages: JavaScript, TypeScript, C#, Java, C/C++, shaders, Go, Rust, PHP…</summary>
    CLike,
    /// <summary>Python, shell, PowerShell, YAML, TOML, INI and other '#'-comment languages.</summary>
    Hash,
    Json,
    Sql,
    Markdown,
}

public sealed record CodeLanguage(string Name, CodeFamily Family);

/// <summary>
/// Text and code files LIMBOFILES can show itself (read-only, with colours). Code files also get their own
/// "Code" category in the library; plain text (txt, md, csv…) stays under Documents but is previewed the same way.
/// </summary>
public static class CodeFormats
{
    /// <summary>Larger files are not previewed (the viewer would get slow); they can still be opened in an app.</summary>
    public const long MaxPreviewBytes = 4L * 1024 * 1024;

    private static readonly Dictionary<string, CodeLanguage> Languages = Build(out CodeExtensions);

    /// <summary>Extensions that belong to the Code category (not plain text).</summary>
    public static readonly IReadOnlySet<string> CodeExtensions;

    private static Dictionary<string, CodeLanguage> Build(out IReadOnlySet<string> code)
    {
        var map = new Dictionary<string, CodeLanguage>(StringComparer.OrdinalIgnoreCase);
        var codeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, CodeFamily family, bool isCode, params string[] extensions)
        {
            var language = new CodeLanguage(name, family);
            foreach (var ext in extensions)
            {
                map[ext] = language;
                if (isCode) codeSet.Add(ext);
            }
        }

        Add("HTML", CodeFamily.Markup, true, "html", "htm", "xhtml", "shtml");
        Add("XML", CodeFamily.Markup, true, "xml", "xaml", "xsd", "xsl", "xslt", "plist", "csproj", "vcxproj", "props", "targets", "resx", "config", "manifest", "uproject", "uplugin");
        Add("Vue", CodeFamily.Markup, true, "vue");
        Add("Svelte", CodeFamily.Markup, true, "svelte");
        Add("CSS", CodeFamily.Css, true, "css");
        Add("SCSS", CodeFamily.Css, true, "scss", "sass");
        Add("Less", CodeFamily.Css, true, "less");
        Add("JavaScript", CodeFamily.CLike, true, "js", "mjs", "cjs", "jsx");
        Add("TypeScript", CodeFamily.CLike, true, "ts", "tsx", "mts", "cts");
        Add("C#", CodeFamily.CLike, true, "cs", "csx");
        Add("Java", CodeFamily.CLike, true, "java");
        Add("Kotlin", CodeFamily.CLike, true, "kt", "kts");
        Add("C", CodeFamily.CLike, true, "c", "h");
        Add("C++", CodeFamily.CLike, true, "cpp", "cc", "cxx", "hpp", "hh", "hxx", "inl");
        Add("Shader", CodeFamily.CLike, true, "glsl", "hlsl", "shader", "cginc", "usf", "ush", "frag", "vert", "wgsl", "compute");
        Add("Go", CodeFamily.CLike, true, "go");
        Add("Rust", CodeFamily.CLike, true, "rs");
        Add("Swift", CodeFamily.CLike, true, "swift");
        Add("Dart", CodeFamily.CLike, true, "dart");
        Add("PHP", CodeFamily.CLike, true, "php");
        Add("GDScript", CodeFamily.Hash, true, "gd");
        Add("Python", CodeFamily.Hash, true, "py", "pyw");
        Add("Ruby", CodeFamily.Hash, true, "rb");
        Add("Shell", CodeFamily.Hash, true, "sh", "bash", "zsh");
        Add("PowerShell", CodeFamily.Hash, true, "ps1", "psm1", "psd1");
        Add("Batch", CodeFamily.Plain, true, "bat", "cmd");
        Add("YAML", CodeFamily.Hash, true, "yaml", "yml");
        Add("TOML", CodeFamily.Hash, true, "toml");
        Add("INI", CodeFamily.Hash, true, "ini", "cfg", "conf", "properties", "env", "editorconfig", "gitignore", "gitattributes");
        Add("Lua", CodeFamily.Hash, true, "lua");
        Add("JSON", CodeFamily.Json, true, "json", "jsonc", "json5", "webmanifest", "gltf");
        Add("SQL", CodeFamily.Sql, true, "sql");
        Add("Markdown", CodeFamily.Markdown, false, "md", "markdown");
        Add("Text", CodeFamily.Plain, false, "txt", "text", "log", "nfo", "srt", "vtt", "diff", "patch");
        Add("CSV", CodeFamily.Plain, false, "csv", "tsv");
        // .gltf is JSON but stays a 3D model in the library; the 3D viewer wins for it.
        codeSet.Remove("gltf");
        code = codeSet;
        return map;
    }

    /// <summary>The language of a file extension (lowercase, no dot), or null when LIMBOFILES doesn't show it as text.</summary>
    public static CodeLanguage? LanguageOf(string extension) =>
        Languages.TryGetValue(extension, out var language) ? language : null;

    /// <summary>Files shown as (coloured) text by the built-in preview.</summary>
    public static bool IsText(string extension) => extension != "gltf" && Languages.ContainsKey(extension);

    /// <summary>Files that go into the Code category.</summary>
    public static bool IsCode(string extension) => CodeExtensions.Contains(extension);
}
