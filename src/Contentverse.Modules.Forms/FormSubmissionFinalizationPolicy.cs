using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Repository;

namespace Contentverse.Modules.Forms;

public sealed record FormSubmissionFinalizationPlan(
    string SubmissionReference,
    string DocumentName,
    IReadOnlyList<string> DestinationSegments,
    CommitDocumentClassification Classification);

public static class FormSubmissionFinalizationPolicy
{
    public static IReadOnlyList<FormFinalizationUpload> OrderUploads(
        JsonElement definition, IReadOnlyCollection<FormFinalizationUpload> uploads)
    {
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ordinal = 0;
        if (definition.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array)
            foreach (var page in pages.EnumerateArray())
                if (page.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Array)
                    foreach (var element in elements.EnumerateArray())
                        if (element.TryGetProperty("kind", out var kind) && kind.GetString() == "fileUpload" &&
                            element.TryGetProperty("elementKey", out var key) && key.ValueKind == JsonValueKind.String)
                            order.TryAdd(key.GetString()!, ordinal++);
        return uploads.OrderBy(upload => order.TryGetValue(upload.FieldKey, out var index) ? index : int.MaxValue)
            .ThenBy(upload => upload.CreatedAt).ThenBy(upload => upload.UploadId).ToArray();
    }

    public static FormSubmissionFinalizationPlan Resolve(
        FormFinalizationLease submission,
        DocumentTypeDefinition documentType,
        IReadOnlyDictionary<Guid, long> autoSequences)
    {
        if (documentType.DocumentTypeId != submission.DocumentTypeId ||
            documentType.RowVersion != submission.DocumentTypeRowVersion ||
            documentType.LifecycleStatus != DocumentTypeLifecycleStatus.Active)
            throw new FormValidationException("DocumentTypeChanged",
                "The published Document Type changed or is no longer active.");

        var reference = $"FRM-{submission.SubmittedAt:yyyy}-{submission.SubmissionId:N}";
        var inputs = ResolveInputs(submission, documentType, reference);
        var validated = DocumentMetadataValueValidator.Validate(documentType, inputs).ToArray();
        for (var index = 0; index < validated.Length; index++)
        {
            var item = validated[index];
            if (item.FieldType != DocumentMetadataFieldType.AutoSequence) continue;
            if (!autoSequences.TryGetValue(item.FieldId, out var number))
                throw new FormValidationException("AutoSequenceUnavailable",
                    $"An auto-sequence value could not be reserved for '{item.Label}'.");
            var canonical = number.ToString(CultureInfo.InvariantCulture);
            validated[index] = item with { ValueJson = canonical, NormalizedValue = canonical };
        }

        var canonicalValues = validated.ToDictionary(
            item => item.FieldKey, item => item.ValueJson, StringComparer.OrdinalIgnoreCase);
        var namingValues = validated.ToDictionary(
            item => item.FieldKey, item => ParseValue(item.ValueJson), StringComparer.OrdinalIgnoreCase);
        namingValues["submissionReference"] = reference;
        namingValues["submittedDate"] = submission.SubmittedAt;
        namingValues["documentTypeCode"] = documentType.TypeCode;
        var name = DocumentNamingPolicy.Resolve(documentType.NamingPattern, namingValues,
            documentType.Fields.Where(field => !field.IsRetired).Select(field => field.FieldKey).ToArray(), true);
        if (!name.IsValid || string.IsNullOrWhiteSpace(name.Name))
            throw new FormValidationException(name.Issues.FirstOrDefault()?.Code ?? "DocumentNameInvalid",
                name.Issues.FirstOrDefault()?.Message ?? "The document name could not be resolved.");

        IReadOnlyList<string> destination;
        try { destination = RepositoryFilingPath.Resolve(submission.DestinationPattern, canonicalValues); }
        catch (ArgumentException error) { throw new FormValidationException("DestinationInvalid", error.Message); }

        var classification = new CommitDocumentClassification(
            documentType.DocumentTypeId, documentType.TypeCode, documentType.Name,
            documentType.RowVersion, validated.Select(item => new CommitDocumentMetadataValue(
                item.FieldId, item.FieldKey, item.Label, item.FieldType.ToString(), item.ValueJson,
                item.IsSearchable, item.IsSensitive, item.UniquenessScope.ToString(),
                item.UniquenessScope == DocumentFieldUniquenessScope.None || item.NormalizedValue is null
                    ? null : Sha256(item.NormalizedValue))).ToArray());
        return new(reference, name.Name, destination, classification);
    }

    private static IReadOnlyList<DocumentMetadataInput> ResolveInputs(
        FormFinalizationLease submission, DocumentTypeDefinition documentType, string reference)
    {
        if (submission.Mapping.ValueKind != JsonValueKind.Object ||
            !submission.Mapping.TryGetProperty("fields", out var fields) ||
            fields.ValueKind != JsonValueKind.Array)
            return [];
        var types = documentType.Fields.ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
        var result = new List<DocumentMetadataInput>();
        foreach (var mapping in fields.EnumerateArray())
        {
            var fieldKey = mapping.TryGetProperty("fieldKey", out var key) ? key.GetString() : null;
            var source = mapping.TryGetProperty("sourceKind", out var kind) ? kind.GetString() : null;
            if (string.IsNullOrWhiteSpace(fieldKey) || !types.TryGetValue(fieldKey, out var field)) continue;
            string? value = source switch
            {
                "FormField" when mapping.TryGetProperty("elementKey", out var element) &&
                    element.ValueKind == JsonValueKind.String &&
                    submission.Answers.TryGetProperty(element.GetString()!, out var answer) => answer.GetRawText(),
                "Fixed" when mapping.TryGetProperty("fixedValue", out var fixedValue) => fixedValue.GetRawText(),
                "System" when mapping.TryGetProperty("systemValue", out var system) =>
                    SystemValue(system.GetString(), field.FieldType, submission, documentType, reference),
                _ => null
            };
            if (source is not ("Default" or "AutoSequence") && value is not null)
                result.Add(new(fieldKey, value));
        }
        return result;
    }

    private static string? SystemValue(string? system, DocumentMetadataFieldType type,
        FormFinalizationLease submission, DocumentTypeDefinition documentType, string reference) => system switch
    {
        "submissionReference" => JsonSerializer.Serialize(reference),
        "documentTypeCode" => JsonSerializer.Serialize(documentType.TypeCode),
        "submittedAt" when type == DocumentMetadataFieldType.Date =>
            JsonSerializer.Serialize(submission.SubmittedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        "submittedAt" => JsonSerializer.Serialize(submission.SubmittedAt.ToString("O", CultureInfo.InvariantCulture)),
        _ => null
    };

    private static object? ParseValue(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
