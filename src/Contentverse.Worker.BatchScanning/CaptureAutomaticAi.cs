using System.Text.Json;
using Contentverse.Modules.Capture;
using Contentverse.Modules.DocumentTypes;

namespace Contentverse.Worker.BatchScanning;

public interface ICaptureAutomaticAiProcessor
{
    ValueTask<string> InferAutomaticAsync(CaptureSession session, CaptureDocumentCandidate candidate,
        CaptureAiCapability capability, IReadOnlyList<CaptureAutomationPage> pages,
        IReadOnlyList<DocumentTypeDefinition> eligibleTypes, CancellationToken cancellationToken);
}

public static class CaptureAutomaticAi
{
    public static CaptureDocumentTypeClassification Classify(string json,
        IReadOnlyList<DocumentTypeDefinition> eligibleTypes, string? directedType)
    {
        var suggestion = CaptureAiResultParser.ParseClassification(json);
        var type = eligibleTypes.SingleOrDefault(type =>
            suggestion.DocumentTypeId is Guid id ? type.DocumentTypeId == id :
            string.Equals(type.TypeCode, suggestion.DocumentTypeCode, StringComparison.OrdinalIgnoreCase));
        if (type is null || (suggestion.DocumentTypeCode is not null &&
            !type.TypeCode.Equals(suggestion.DocumentTypeCode, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("AI did not select a Document Type from the frozen capture schema.");
        if (!string.IsNullOrWhiteSpace(directedType) &&
            !type.TypeCode.Equals(directedType, StringComparison.OrdinalIgnoreCase) &&
            !type.Name.Equals(directedType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AI classification conflicts with the separator Document Type.");
        return new(type.DocumentTypeId, type.RowVersion, suggestion.Confidence, "AutomaticAI",
            JsonSerializer.Serialize(new { provider = "AutomaticAI", documentTypeId = type.DocumentTypeId,
                documentTypeCode = type.TypeCode, confidence = suggestion.Confidence }));
    }

    public static CaptureFieldExtractionOutcome Extract(string json, DocumentTypeDefinition type,
        IReadOnlyDictionary<string, string?> defaults, IReadOnlyDictionary<string, string?> overrides)
    {
        var suggestion = CaptureAiDateNormalization.Normalize(type, json);
        var fields = type.Fields.Where(field => !field.IsRetired).ToDictionary(field => field.FieldKey,
            StringComparer.OrdinalIgnoreCase);
        if (suggestion.Values.Keys.Any(key => !fields.TryGetValue(key, out var field) ||
            field.FieldType == DocumentMetadataFieldType.AutoSequence))
            throw new InvalidDataException("AI proposed an unknown, retired, or auto-sequence field.");
        var values = suggestion.Values.Where(item => item.Value is not null)
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var item in defaults.Where(item => !string.IsNullOrWhiteSpace(item.Value))) values[item.Key] = item.Value;
        foreach (var item in overrides) values[item.Key] = item.Value;
        string? error = null;
        try
        {
            _ = DocumentMetadataValueValidator.Validate(type,
                values.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray());
        }
        catch (DocumentMetadataValidationException exception) { error = exception.Message; }
        bool HasDefault(string key) => defaults.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);
        var unresolved = (suggestion.UnresolvedFields ?? []).Where(key => !HasDefault(key) &&
            !(overrides.TryGetValue(key, out var corrected) && !string.IsNullOrWhiteSpace(corrected))).ToArray();
        if (unresolved.Length > 0) error = "Confirm the unresolved field(s): " + string.Join(", ", unresolved);
        var proposals = values.Select(item => new CaptureFieldProposal(item.Key, item.Value,
            overrides.ContainsKey(item.Key) || HasDefault(item.Key) ? 1m : suggestion.Confidence,
            null, overrides.ContainsKey(item.Key) ? "Reviewer" : HasDefault(item.Key) ? "CaptureProfile" : "AutomaticAI",
            null, null)).ToArray();
        var confidence = unresolved.Length > 0 ? 0m : proposals.Any(item => item.Source == "AutomaticAI") ? suggestion.Confidence : 1m;
        // Keep evidence free of raw model text; metadata remains in governed candidate storage.
        var result = JsonSerializer.Serialize(new { provider = "AutomaticAI", confidence,
            fields = proposals.Select(item => new { item.FieldKey, item.Confidence, item.Source }), validationError = error });
        return new(values, proposals, confidence, error is not null, error, result);
    }
}
