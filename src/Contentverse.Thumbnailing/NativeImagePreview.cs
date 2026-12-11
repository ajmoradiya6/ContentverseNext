using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace Contentverse.Thumbnailing;

public static class NativeImagePreview
{
    public static string? MediaType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif",
        ".bmp" => "image/bmp", ".webp" => "image/webp", ".ico" => "image/x-icon",
        ".svg" => "image/svg+xml", _ => null
    };

    public static byte[] SanitizeSvg(Stream input)
    {
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 });
        var xml = XDocument.Load(reader);
        XNamespace svg = "http://www.w3.org/2000/svg";
        if (xml.Root?.Name != svg + "svg") throw new InvalidDataException("Invalid SVG document.");
        var allowed = new HashSet<string>("svg g defs path rect circle ellipse line polyline polygon text tspan textPath title desc linearGradient radialGradient stop clipPath mask pattern symbol use marker".Split(' '));
        foreach (var element in xml.Root.DescendantsAndSelf().ToArray())
        {
            if (element.Name.Namespace != svg || !allowed.Contains(element.Name.LocalName)) { element.Remove(); continue; }
            foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration).ToArray())
            {
                var name = attribute.Name.LocalName;
                var value = attribute.Value.Trim();
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name is "style" or "base" ||
                    (name == "href" && !value.StartsWith('#')) ||
                    (value.Contains("url", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(value, @"^url\(\s*#[A-Za-z_][\w.-]*\s*\)$")))
                    attribute.Remove();
            }
        }
        foreach (var instruction in xml.DescendantNodes().OfType<XProcessingInstruction>().ToArray()) instruction.Remove();
        return Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));
    }
}
