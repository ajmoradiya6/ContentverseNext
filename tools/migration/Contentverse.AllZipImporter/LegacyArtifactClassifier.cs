using System.Text.RegularExpressions;
using Contentverse.Modules.Repository;

namespace Contentverse.AllZipImporter;

public sealed record LegacyArtifactClassification(DocumentArtifactType ArtifactType, int? PageNumber, string MediaType, bool Skip, string? Reason);

public static partial class LegacyArtifactClassifier
{
    public static LegacyArtifactClassification Classify(string entryName)
    {
        var name = Path.GetFileName(entryName);
        if (string.Equals(name, "cripjed.txt", StringComparison.OrdinalIgnoreCase))
            return new(DocumentArtifactType.Other, null, "text/plain", true, "Legacy encryption marker is replaced by authenticated object encryption.");
        if (string.Equals(name, "Pagesinfo.xml", StringComparison.OrdinalIgnoreCase))
            return new(DocumentArtifactType.PageMetadata, null, "application/xml", false, null);

        var match = PageFile().Match(name);
        if (match.Success)
        {
            var page = int.Parse(match.Groups[1].Value);
            return match.Groups[2].Value.ToLowerInvariant() switch
            {
                "vw" => new(DocumentArtifactType.Page, page, "application/vnd.contentverse.legacy-page", false, null),
                "tw" => new(DocumentArtifactType.Thumbnail, page, "application/vnd.contentverse.legacy-thumbnail", false, null),
                _ => new(DocumentArtifactType.Annotation, page, "application/xml", false, null)
            };
        }

        return new(DocumentArtifactType.Original, null, MediaType(name), false, null);
    }

    private static string MediaType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".tif" or ".tiff" => "image/tiff",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".txt" => "text/plain",
        ".xml" => "application/xml",
        _ => "application/octet-stream"
    };

    [GeneratedRegex(@"^(\d+).*\.(vw|tw|xml)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageFile();
}
