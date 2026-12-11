namespace Contentverse.Modules.Capture;

public sealed record CaptureOcrPageResult(int Ordinal, string Text, decimal Confidence);

public sealed record CaptureSeparatorDirectives(
    string? DocumentType,
    string? Profile,
    IReadOnlyDictionary<string, string> Values);

public sealed record CaptureCandidateDefinition(
    int Ordinal,
    IReadOnlyList<int> PageOrdinals,
    int? SeparatorPageOrdinal,
    CaptureSeparatorDirectives Directives,
    decimal Confidence);

public enum CaptureCandidateStatus
{
    Detected,
    Completed,
    NeedsReview
}

public sealed record CaptureDocumentCandidate(
    Guid CandidateId,
    string TenantId,
    Guid SessionId,
    int Ordinal,
    IReadOnlyList<int> PageOrdinals,
    int? SeparatorPageOrdinal,
    CaptureSeparatorDirectives Directives,
    decimal Confidence,
    IReadOnlyDictionary<string, string?> ExtractedMetadata,
    IReadOnlyDictionary<string, string?> MetadataOverrides,
    decimal? ExtractionConfidence,
    string? ExtractionResultJson,
    Guid? DocumentTypeId,
    long? DocumentTypeRowVersion,
    decimal? ClassificationConfidence,
    string? ClassificationResultJson,
    CaptureCandidateStatus Status,
    Guid? DocumentId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public static class CaptureBatchSplitter
{
    public const string SeparatorToken = "CV-SEPARATOR";

    public static IReadOnlyList<CaptureCandidateDefinition> Split(IReadOnlyList<CaptureOcrPageResult> pages)
    {
        var candidates = new List<CaptureCandidateDefinition>();
        var currentPages = new List<CaptureOcrPageResult>();
        var directives = EmptyDirectives();
        int? separatorOrdinal = null;

        foreach (var page in pages.OrderBy(page => page.Ordinal))
        {
            if (TryParseSeparator(page.Text, out var parsed))
            {
                Flush();
                directives = parsed;
                separatorOrdinal = page.Ordinal;
                continue;
            }
            currentPages.Add(page);
        }
        Flush();
        return candidates;

        void Flush()
        {
            if (currentPages.Count == 0) return;
            candidates.Add(new CaptureCandidateDefinition(
                candidates.Count + 1,
                currentPages.Select(page => page.Ordinal).ToArray(),
                separatorOrdinal,
                directives,
                decimal.Round(currentPages.Average(page => page.Confidence), 4, MidpointRounding.AwayFromZero)));
            currentPages.Clear();
            directives = EmptyDirectives();
            separatorOrdinal = null;
        }
    }

    public static IReadOnlyList<CaptureCandidateDefinition> SingleDocument(
        IReadOnlyList<CaptureOcrPageResult> pages)
    {
        var ordered = pages.OrderBy(page => page.Ordinal).ToArray();
        if (ordered.Length == 0) return [];
        return
        [
            new CaptureCandidateDefinition(
                1,
                ordered.Select(page => page.Ordinal).ToArray(),
                null,
                EmptyDirectives(),
                decimal.Round(ordered.Average(page => page.Confidence), 4, MidpointRounding.AwayFromZero))
        ];
    }

    public static IReadOnlyList<CaptureCandidateDefinition> SplitFixed(
        IReadOnlyList<CaptureOcrPageResult> pages, int pagesPerDocument)
    {
        if (pagesPerDocument is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(pagesPerDocument));
        var ordered = pages.OrderBy(page => page.Ordinal).ToArray();
        var candidates = new List<CaptureCandidateDefinition>();
        for (var offset = 0; offset < ordered.Length; offset += pagesPerDocument)
        {
            var content = ordered.Skip(offset).Take(pagesPerDocument).ToArray();
            candidates.Add(new CaptureCandidateDefinition(candidates.Count + 1,
                content.Select(page => page.Ordinal).ToArray(), null, EmptyDirectives(),
                decimal.Round(content.Average(page => page.Confidence), 4, MidpointRounding.AwayFromZero)));
        }
        return candidates;
    }

    public static IReadOnlyList<CaptureCandidateDefinition> SplitOnBlankPages(
        IReadOnlyList<CaptureOcrPageResult> pages,
        IReadOnlyCollection<int> blankPageOrdinals)
    {
        var orderedPages = pages.OrderBy(page => page.Ordinal).ToArray();
        var orderedSeparators = blankPageOrdinals.Where(ordinal => ordinal > 0).Distinct().Order().ToArray();
        var candidates = new List<CaptureCandidateDefinition>();
        var content = new List<CaptureOcrPageResult>();
        var separatorIndex = 0;
        int? separatorOrdinal = null;

        foreach (var page in orderedPages)
        {
            while (separatorIndex < orderedSeparators.Length && orderedSeparators[separatorIndex] < page.Ordinal)
            {
                Flush();
                separatorOrdinal = orderedSeparators[separatorIndex++];
            }
            content.Add(page);
        }
        Flush();
        return candidates;

        void Flush()
        {
            if (content.Count == 0) return;
            candidates.Add(new CaptureCandidateDefinition(candidates.Count + 1,
                content.Select(page => page.Ordinal).ToArray(), separatorOrdinal, EmptyDirectives(),
                decimal.Round(content.Average(page => page.Confidence), 4, MidpointRounding.AwayFromZero)));
            content.Clear();
            separatorOrdinal = null;
        }
    }

    public static IReadOnlyList<CaptureCandidateDefinition> SplitByManualGroups(
        IReadOnlyList<CaptureOcrPageResult> pages,
        IReadOnlyDictionary<int, int> groupsByPageOrdinal)
    {
        if (pages.Count == 0) return [];
        if (pages.Any(page => !groupsByPageOrdinal.ContainsKey(page.Ordinal)))
            throw new CaptureStateException("A manual document boundary is missing a processed page.");
        var candidates = new List<CaptureCandidateDefinition>();
        foreach (var group in pages.OrderBy(page => page.Ordinal).GroupBy(page => groupsByPageOrdinal[page.Ordinal]))
        {
            var content = new List<CaptureOcrPageResult>();
            var directives = EmptyDirectives();
            int? separatorOrdinal = null;
            foreach (var page in group)
            {
                if (TryParseSeparator(page.Text, out var parsed))
                {
                    directives = parsed;
                    separatorOrdinal = page.Ordinal;
                }
                else content.Add(page);
            }
            if (content.Count == 0) continue;
            candidates.Add(new CaptureCandidateDefinition(
                candidates.Count + 1,
                content.Select(page => page.Ordinal).ToArray(),
                separatorOrdinal,
                directives,
                decimal.Round(content.Average(page => page.Confidence), 4, MidpointRounding.AwayFromZero)));
        }
        return candidates;
    }

    public static bool TryParseSeparator(string text, out CaptureSeparatorDirectives directives)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!lines.Any(line => string.Equals(line, SeparatorToken, StringComparison.OrdinalIgnoreCase)))
        {
            directives = EmptyDirectives();
            return false;
        }

        foreach (var line in lines)
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || separator == line.Length - 1) continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (key.Length > 0 && value.Length > 0) values[key] = value;
        }
        values.TryGetValue("DocumentType", out var documentType);
        values.TryGetValue("Profile", out var profile);
        directives = new(documentType, profile, values);
        return true;
    }

    private static CaptureSeparatorDirectives EmptyDirectives() =>
        new(null, null, new Dictionary<string, string>());
}
