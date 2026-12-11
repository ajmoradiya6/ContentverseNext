using System.Text.Json;

namespace Contentverse.Modules.Capture;

public enum CaptureAiCapability
{
    ClassifyDocument,
    ExtractMetadata,
    QuestionAnswer
}

public enum CaptureAiReviewDecision
{
    Accept,
    Reject
}

public sealed record CaptureAiJob(
    Guid JobId,
    string TenantId,
    Guid SessionId,
    int CandidateOrdinal,
    CaptureAiCapability Capability,
    string Status,
    IReadOnlyList<int> PageOrdinals,
    string ModelId,
    string? ResultJson,
    string? ErrorCode,
    string? ErrorMessage,
    string ReviewStatus,
    string? ReviewedBy,
    string? ReviewJson,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

public sealed record SaveCaptureAiResultCommand(
    Guid JobId,
    string TenantId,
    Guid SessionId,
    int CandidateOrdinal,
    CaptureAiCapability Capability,
    IReadOnlyList<int> PageOrdinals,
    string ModelId,
    string ResultJson,
    DateTimeOffset CompletedAt,
    Guid LeaseId,
    int Attempt);

public sealed record ReviewCaptureAiResultCommand(
    Guid JobId,
    string TenantId,
    string ReviewStatus,
    string ReviewedBy,
    string ReviewJson,
    DateTimeOffset ReviewedAt);

public interface ICaptureAiJobRepository
{
    ValueTask<Guid?> FindLatestJobIdAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, CancellationToken cancellationToken = default);

    ValueTask<CaptureAiJob?> FindAsync(
        string tenantId, Guid jobId, CancellationToken cancellationToken = default);

    ValueTask SaveResultAsync(
        SaveCaptureAiResultCommand command, CancellationToken cancellationToken = default);

    ValueTask<bool> ReviewAsync(
        ReviewCaptureAiResultCommand command, CancellationToken cancellationToken = default);

    ValueTask<bool> CancelQueuedAsync(
        string tenantId, Guid jobId, CancellationToken cancellationToken = default);
}

public static class CaptureAiJobMetadata
{
    public const string SessionId = "captureSessionId";
    public const string Capability = "aiCapability";
    public const string CandidateOrdinal = "candidateOrdinal";
    public const string PageOrdinals = "pageOrdinals";
    public const string Question = "question";

    public static IReadOnlyList<int> ParsePageOrdinals(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        var ordinals = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => int.TryParse(item, out var ordinal) ? ordinal : 0).ToArray();
        if (ordinals.Length == 0 || ordinals.Any(ordinal => ordinal < 1) || ordinals.Distinct().Count() != ordinals.Length)
            throw new ArgumentException("AI job contains invalid page ordinals.");
        return ordinals;
    }
}

public sealed record CaptureAiClassificationSuggestion(
    Guid? DocumentTypeId, string? DocumentTypeCode, decimal Confidence, string? Reasoning);

public sealed record CaptureAiMetadataSuggestion(
    IReadOnlyDictionary<string, string?> Values, decimal Confidence, IReadOnlyList<string> Evidence,
    IReadOnlyList<string>? UnresolvedFields = null);

public static class CaptureAiResultParser
{
    public static CaptureAiClassificationSuggestion ParseClassification(string resultJson)
    {
        using var document = ParseObject(resultJson);
        var root = document.RootElement;
        Guid? documentTypeId = null;
        if (root.TryGetProperty("documentTypeId", out var id) && id.ValueKind != JsonValueKind.Null)
        {
            if (id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var parsed))
                throw new InvalidDataException("AI classification contains an invalid Document Type identifier.");
            documentTypeId = parsed;
        }
        return new(documentTypeId,
            StringOrNull(root, "documentTypeCode"), Confidence(root), StringOrNull(root, "reasoning"));
    }

    public static CaptureAiMetadataSuggestion ParseMetadata(string resultJson)
    {
        using var document = ParseObject(resultJson);
        var root = document.RootElement;
        if (!root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("AI extraction does not contain a values object.");
        var parsed = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in values.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(property.Name) || property.Name.Length > 80 || !parsed.TryAdd(
                    property.Name, property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetRawText()))
                throw new InvalidDataException("AI extraction contains an invalid or duplicate field key.");
        }
        var evidence = root.TryGetProperty("evidence", out var evidenceJson) &&
                       evidenceJson.ValueKind == JsonValueKind.Array
            ? evidenceJson.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!).Where(item => !string.IsNullOrWhiteSpace(item))
                .Take(20).Select(item => item.Length <= 500 ? item : item[..500]).ToArray()
            : [];
        var unresolved = new List<string>();
        if (root.TryGetProperty("unresolvedFields", out var unresolvedJson))
        {
            if (unresolvedJson.ValueKind != JsonValueKind.Array) throw new InvalidDataException("AI unresolved fields must be an array.");
            foreach (var key in unresolvedJson.EnumerateArray())
            {
                if (key.ValueKind != JsonValueKind.String || !parsed.ContainsKey(key.GetString()!))
                    throw new InvalidDataException("AI unresolved field is not present in the values object.");
                unresolved.Add(key.GetString()!);
            }
        }
        return new(parsed, Confidence(root), evidence, unresolved.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static JsonDocument ParseObject(string value)
    {
        try
        {
            var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
            throw new InvalidDataException("AI result must be a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("AI result is not valid JSON.", exception);
        }
    }

    private static decimal Confidence(JsonElement root)
    {
        if (!root.TryGetProperty("confidence", out var value) || !value.TryGetDecimal(out var confidence) ||
            confidence is < 0m or > 1m)
            throw new InvalidDataException("AI result confidence must be between 0 and 1.");
        return confidence;
    }

    private static string? StringOrNull(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
