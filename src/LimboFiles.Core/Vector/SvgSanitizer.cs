using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LimboFiles.Core.Vector;

/// <summary>
/// Makes an untrusted SVG safe to render: DTDs/external entities are refused (no XXE, no "billion laughs"),
/// scripts, foreign content and event handlers are removed, and every reference that would leave the file
/// (http, file, other documents) is dropped. Only in-document references ("#id") and embedded raster images
/// ("data:image/…") remain. The original file is never modified — this returns a cleaned copy.
/// </summary>
public static partial class SvgSanitizer
{
    public const long MaxSvgBytes = 32L * 1024 * 1024;

    private static readonly HashSet<string> RemovedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "iframe", "embed", "object", "audio", "video", "canvas", "handler", "listener",
    };

    public sealed record Result(string Svg, int RemovedCount);

    public static Result Sanitize(Stream input)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSvgBytes,
            IgnoreProcessingInstructions = true,
            IgnoreComments = true,
        };

        XDocument document;
        try
        {
            using var reader = XmlReader.Create(input, settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"This SVG can't be read safely: {ex.Message}", ex);
        }

        if (document.Root is null || !document.Root.Name.LocalName.Equals("svg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This file doesn't contain an SVG image.");

        var removed = 0;
        foreach (var element in document.Root.DescendantsAndSelf().ToList())
        {
            if (element.Parent is not null && RemovedElements.Contains(element.Name.LocalName))
            {
                element.Remove();
                removed++;
                continue;
            }

            foreach (var attribute in element.Attributes().ToList())
            {
                var name = attribute.Name.LocalName;
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                {
                    attribute.Remove();
                    removed++;
                }
                else if (name is "href" or "src" && !IsSafeReference(attribute.Value))
                {
                    attribute.Remove();
                    removed++;
                }
                else if (name == "style" && ContainsUnsafeUrl(attribute.Value))
                {
                    attribute.Value = CleanCss(attribute.Value);
                    removed++;
                }
            }

            if (element.Name.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase) && ContainsUnsafeUrl(element.Value))
            {
                element.Value = CleanCss(element.Value);
                removed++;
            }
        }

        // <image>/<use> elements that lost their reference are just removed.
        foreach (var element in document.Root.Descendants().Where(e =>
                     e.Name.LocalName is "image" or "use" && !e.Attributes().Any(a => a.Name.LocalName == "href")).ToList())
        {
            element.Remove();
            removed++;
        }

        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { OmitXmlDeclaration = true }))
            document.Save(writer);
        return new Result(builder.ToString(), removed);
    }

    private static bool IsSafeReference(string value)
    {
        var v = value.Trim();
        return v.StartsWith('#')
               || v.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase)
               || v.StartsWith("data:image/jpeg", StringComparison.OrdinalIgnoreCase)
               || v.StartsWith("data:image/gif", StringComparison.OrdinalIgnoreCase)
               || v.StartsWith("data:image/webp", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsUnsafeUrl(string css) =>
        css.Contains("@import", StringComparison.OrdinalIgnoreCase)
        || CssUrl().Matches(css).Any(m => !IsSafeReference(m.Groups["ref"].Value.Trim('\'', '"', ' ')));

    private static string CleanCss(string css)
    {
        css = CssImport().Replace(css, "");
        return CssUrl().Replace(css, m => IsSafeReference(m.Groups["ref"].Value.Trim('\'', '"', ' ')) ? m.Value : "none");
    }

    [GeneratedRegex(@"url\((?<ref>[^)]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"@import[^;]*;?", RegexOptions.IgnoreCase)]
    private static partial Regex CssImport();
}
