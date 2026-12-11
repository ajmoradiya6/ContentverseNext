using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.Capture;
using Contentverse.Modules.DocumentTypes;

namespace Contentverse.Worker.BatchScanning;

public sealed record CaptureFieldProposal(
    string FieldKey,
    string? ValueJson,
    decimal Confidence,
    int? PageOrdinal,
    string Source,
    string? Evidence,
    string? Error);

public sealed record CaptureFieldExtractionOutcome(
    IReadOnlyDictionary<string, string?> Metadata,
    IReadOnlyList<CaptureFieldProposal> Proposals,
    decimal Confidence,
    bool HasValidationErrors,
    string? ValidationError,
    string ResultJson);

public interface ICaptureFieldExtractionProcessor
{
    ValueTask<CaptureFieldExtractionOutcome> ExtractAsync(
        DocumentTypeDefinition documentType,
        IReadOnlyList<CaptureOcrPageResult> pages,
        IReadOnlyDictionary<string, string?> profileDefaults,
        IReadOnlyDictionary<string, string?> reviewerOverrides,
        CancellationToken cancellationToken = default);
}

public sealed class SchemaGuidedOcrFieldExtractionProcessor : ICaptureFieldExtractionProcessor
{
    public ValueTask<CaptureFieldExtractionOutcome> ExtractAsync(
        DocumentTypeDefinition documentType,
        IReadOnlyList<CaptureOcrPageResult> pages,
        IReadOnlyDictionary<string, string?> profileDefaults,
        IReadOnlyDictionary<string, string?> reviewerOverrides,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var proposals = new List<CaptureFieldProposal>();
        var activeFields = documentType.Fields.Where(field => !field.IsRetired)
            .OrderBy(field => field.Ordinal).ToArray();

        foreach (var field in activeFields)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (field.FieldType == DocumentMetadataFieldType.AutoSequence) continue;
            if (reviewerOverrides.TryGetValue(field.FieldKey, out var reviewed))
            {
                metadata[field.FieldKey] = reviewed;
                proposals.Add(new(field.FieldKey, reviewed, 1m, null, "Reviewer", null, null));
                continue;
            }
            if (profileDefaults.TryGetValue(field.FieldKey, out var configured) && !string.IsNullOrWhiteSpace(configured))
            {
                metadata[field.FieldKey] = configured;
                proposals.Add(new(field.FieldKey, configured, 1m, null, "CaptureProfile", null, null));
                continue;
            }

            var match = FindValue(field, pages);
            if (match is null) continue;
            if (!TryCanonicalize(documentType, field, match.RawValue, out var valueJson, out var error))
            {
                proposals.Add(new(field.FieldKey, null, match.Confidence, match.PageOrdinal,
                    "OcrLabelValue", Evidence(field, match.Evidence), error));
                continue;
            }
            metadata[field.FieldKey] = valueJson;
            proposals.Add(new(field.FieldKey, valueJson, match.Confidence, match.PageOrdinal,
                "OcrLabelValue", Evidence(field, match.Evidence), null));
        }

        string? validationError = null;
        try
        {
            _ = DocumentMetadataValueValidator.Validate(documentType,
                metadata.Select(value => new DocumentMetadataInput(value.Key, value.Value)).ToArray());
        }
        catch (DocumentMetadataValidationException exception)
        {
            validationError = exception.Message;
        }

        var extracted = proposals.Where(item => item.Source == "OcrLabelValue" && item.Error is null).ToArray();
        var confidence = extracted.Length == 0 ? 1m : extracted.Min(item => item.Confidence);
        var resultJson = JsonSerializer.Serialize(new
        {
            provider = "SchemaGuidedOcr",
            documentType = documentType.TypeCode,
            confidence,
            validationError,
            fields = proposals.Select(item => new
            {
                item.FieldKey,
                item.ValueJson,
                item.Confidence,
                item.PageOrdinal,
                item.Source,
                item.Evidence,
                item.Error
            })
        });
        return ValueTask.FromResult(new CaptureFieldExtractionOutcome(
            metadata, proposals, confidence, validationError is not null, validationError, resultJson));
    }

    private static ExtractionMatch? FindValue(
        DocumentMetadataFieldDefinition field,
        IReadOnlyList<CaptureOcrPageResult> pages)
    {
        var labels = new[] { field.Label, field.FieldKey }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(NormalizeLabel).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var page in pages.OrderBy(page => page.Ordinal))
        {
            foreach (var line in page.Text.Replace("\r", string.Empty, StringComparison.Ordinal)
                         .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var separator = line.IndexOfAny([':', '=']);
                if (separator <= 0 || separator >= line.Length - 1) continue;
                var left = NormalizeLabel(line[..separator]);
                if (!labels.Contains(left, StringComparer.Ordinal)) continue;
                var rawValue = line[(separator + 1)..].Trim();
                if (rawValue.Length == 0) continue;
                return new(rawValue, decimal.Round(page.Confidence * 0.98m, 4), page.Ordinal, line);
            }
        }
        return null;
    }

    private static bool TryCanonicalize(
        DocumentTypeDefinition documentType,
        DocumentMetadataFieldDefinition field,
        string rawValue,
        out string? valueJson,
        out string? error)
    {
        valueJson = ToCandidateJson(field, rawValue);
        if (valueJson is null)
        {
            error = $"'{field.Label}' could not be converted to {field.FieldType}.";
            return false;
        }
        try
        {
            var isolatedField = field with { IsRequired = false, DefaultValue = null };
            var isolatedType = documentType with { Fields = [isolatedField] };
            var validated = DocumentMetadataValueValidator.Validate(isolatedType,
                [new DocumentMetadataInput(field.FieldKey, valueJson)]);
            valueJson = validated.Single().ValueJson;
            error = null;
            return true;
        }
        catch (DocumentMetadataValidationException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private static string? ToCandidateJson(DocumentMetadataFieldDefinition field, string rawValue)
    {
        var value = rawValue.Trim();
        return field.FieldType switch
        {
            DocumentMetadataFieldType.Text or DocumentMetadataFieldType.MultilineText or
                DocumentMetadataFieldType.Email or DocumentMetadataFieldType.User => JsonSerializer.Serialize(value),
            DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency => DecimalJson(value),
            DocumentMetadataFieldType.Date => DateJson(value),
            DocumentMetadataFieldType.DateTime => DateTimeJson(value),
            DocumentMetadataFieldType.Checkbox => BooleanJson(value),
            DocumentMetadataFieldType.Select => SelectJson(field, value),
            DocumentMetadataFieldType.MultiSelect => MultiSelectJson(field, value),
            _ => null
        };
    }

    private static string? DecimalJson(string value)
    {
        var cleaned = Regex.Replace(value, @"[^0-9.,+\-]", string.Empty).Replace(",", string.Empty, StringComparison.Ordinal);
        return decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var number)
            ? number.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    private static string? DateJson(string value)
    {
        var formats = new[] { "yyyy-MM-dd", "MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy", "M-d-yyyy", "dd-MMM-yyyy" };
        return DateOnly.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? JsonSerializer.Serialize(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : null;
    }

    private static string? DateTimeJson(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? JsonSerializer.Serialize(date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            : null;

    private static string? BooleanJson(string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "y" or "1" or "checked" => "true",
        "false" or "no" or "n" or "0" or "unchecked" => "false",
        _ => null
    };

    private static string? SelectJson(DocumentMetadataFieldDefinition field, string value)
    {
        var option = field.Options.FirstOrDefault(item => item.Equals(value, StringComparison.OrdinalIgnoreCase));
        return option is null ? null : JsonSerializer.Serialize(option);
    }

    private static string? MultiSelectJson(DocumentMetadataFieldDefinition field, string value)
    {
        var requested = value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var selected = requested.Select(item =>
            field.Options.FirstOrDefault(option => option.Equals(item, StringComparison.OrdinalIgnoreCase))).ToArray();
        return selected.Length == 0 || selected.Any(item => item is null)
            ? null
            : JsonSerializer.Serialize(selected!);
    }

    private static string NormalizeLabel(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string? Evidence(DocumentMetadataFieldDefinition field, string evidence) =>
        field.IsSensitive ? "[REDACTED]" : evidence.Length <= 500 ? evidence : evidence[..500];

    private sealed record ExtractionMatch(
        string RawValue,
        decimal Confidence,
        int PageOrdinal,
        string Evidence);
}
