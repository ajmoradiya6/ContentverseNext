using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.Capture;
using Contentverse.Modules.DocumentTypes;

namespace Contentverse.Worker.BatchScanning;

public sealed record CaptureDocumentTypeClassification(
    Guid DocumentTypeId,
    long RowVersion,
    decimal Confidence,
    string Source,
    string ResultJson);

public static partial class CaptureDocumentTypeClassifier
{
    public static CaptureDocumentTypeClassification Classify(
        IReadOnlyList<DocumentTypeDefinition> eligibleTypes,
        IReadOnlyList<CaptureOcrPageResult> pages,
        string? separatorDocumentType,
        Guid primaryDocumentTypeId)
    {
        if (eligibleTypes.Count == 0)
            throw new CaptureStateException("No Document Types are eligible for mixed capture classification.");
        var directed = !string.IsNullOrWhiteSpace(separatorDocumentType)
            ? eligibleTypes.SingleOrDefault(type =>
                type.TypeCode.Equals(separatorDocumentType, StringComparison.OrdinalIgnoreCase) ||
                type.Name.Equals(separatorDocumentType, StringComparison.OrdinalIgnoreCase))
            : null;
        if (directed is not null)
            return Result(directed, 1m, "SeparatorDirective", pages, Array.Empty<object>(), separatorDocumentType);

        var text = Normalize(string.Join('\n', pages.Select(page => page.Text)));
        var scored = eligibleTypes.Select(type => new
            {
                Type = type,
                Score = Score(type, text),
                MatchedFields = type.Fields.Count(field => !field.IsRetired &&
                    ContainsPhrase(text, Normalize(field.Label)))
            })
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Type.DocumentTypeId == primaryDocumentTypeId ? 0 : 1)
            .ThenBy(item => item.Type.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var selected = scored[0];
        var secondScore = scored.Length > 1 ? scored[1].Score : 0m;
        var ambiguous = selected.Score > 0m && selected.Score - secondScore < 0.12m;
        var confidence = ambiguous ? Math.Max(0m, selected.Score - 0.25m) : selected.Score;
        var source = selected.Score == 0m ? "PrimaryFallback" : ambiguous ? "OcrSchemaAmbiguous" : "OcrSchema";
        return Result(selected.Type, confidence, source, pages,
            scored.Select(item => new
            {
                documentTypeId = item.Type.DocumentTypeId,
                item.Type.TypeCode,
                item.Type.Name,
                score = item.Score,
                item.MatchedFields
            }).ToArray(), separatorDocumentType);
    }

    private static CaptureDocumentTypeClassification Result(
        DocumentTypeDefinition selected,
        decimal confidence,
        string source,
        IReadOnlyList<CaptureOcrPageResult> pages,
        object alternatives,
        string? directive)
    {
        var rounded = decimal.Round(confidence, 4, MidpointRounding.AwayFromZero);
        return new(selected.DocumentTypeId, selected.RowVersion, rounded, source,
            JsonSerializer.Serialize(new
            {
                provider = "ContentverseOcrSchemaClassifier",
                source,
                selectedDocumentTypeId = selected.DocumentTypeId,
                selected.TypeCode,
                selected.Name,
                confidence = rounded,
                separatorDirective = directive,
                pageOrdinals = pages.Select(page => page.Ordinal),
                alternatives
            }));
    }

    private static decimal Score(DocumentTypeDefinition type, string normalizedText)
    {
        var score = 0m;
        if (ContainsPhrase(normalizedText, Normalize(type.TypeCode))) score += 0.55m;
        if (ContainsPhrase(normalizedText, Normalize(type.Name))) score += 0.55m;
        var activeFields = type.Fields.Where(field => !field.IsRetired).ToArray();
        var fieldMatches = activeFields.Count(field => ContainsPhrase(normalizedText, Normalize(field.Label)) ||
            ContainsPhrase(normalizedText, Normalize(field.FieldKey)));
        score += Math.Min(0.45m, fieldMatches * 0.12m);
        var descriptionWords = Words(type.Description).ToArray();
        if (descriptionWords.Length > 0)
            score += decimal.Round(descriptionWords.Count(word => ContainsPhrase(normalizedText, word)) * 0.15m /
                descriptionWords.Length, 4, MidpointRounding.AwayFromZero);
        return Math.Min(0.99m, score);
    }

    private static IEnumerable<string> Words(string? value) => Normalize(value ?? string.Empty)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(word => word.Length >= 4)
        .Distinct(StringComparer.Ordinal);

    private static bool ContainsPhrase(string normalizedText, string normalizedPhrase) =>
        normalizedPhrase.Length > 0 && $" {normalizedText} ".Contains($" {normalizedPhrase} ", StringComparison.Ordinal);

    private static string Normalize(string value) => Whitespace().Replace(NonWord().Replace(value.ToLowerInvariant(), " "), " ").Trim();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonWord();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
