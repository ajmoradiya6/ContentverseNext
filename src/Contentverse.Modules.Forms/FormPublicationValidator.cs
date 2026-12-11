using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Forms;

public static partial class FormPublicationValidator
{
    public static FormPublishReview Review(
        FormDefinition form,
        DocumentTypeDefinition? documentType,
        RepositoryFolderRecord? baseFolder,
        IReadOnlyList<DocumentTypeWorkflowAssignment> workflowAssignments,
        JsonElement sampleValues,
        string? roomName = null,
        string? baseFolderPath = null)
    {
        var issues = new List<FormPublishDiagnostic>();
        string? documentNamePreview = null;
        IReadOnlyList<string> destinationPreview = [];
        string? workflowName = null;
        var draft = form.Draft;
        if (draft is null)
        {
            Error("Publication", "DraftUnavailable", "This form does not have an editable draft.");
            return Result();
        }

        foreach (var issue in FormSchemaRegistry.Validate(draft.Definition).Issues)
            issues.Add(new(issue.Severity.ToString(), "Design", issue.Code, issue.Message, issue.Path));
        if (draft.Definition.TryGetProperty("pdfLayout", out var pdfLayout) && pdfLayout.ValueKind == JsonValueKind.Object)
        {
            var pdfStatus = pdfLayout.TryGetProperty("status", out var status) ? status.GetString() : null;
            if (pdfStatus != "Ready") Error("PDF", "PdfLayoutNotReady", pdfStatus == "NeedsReview"
                ? "Review and save every PDF placement after replacing the template."
                : "Upload and configure the PDF template before publishing.", "pdfLayout.status");
        }

        if (draft.RoomId is null) Error("Destination", "RoomRequired", "Choose the Contentverse room that will receive submissions.", "roomId");
        if (documentType is null) Error("Mapping", "DocumentTypeRequired", "Choose an active Document Type available in the destination room.", "documentTypeId");
        else
        {
            if (documentType.LifecycleStatus != DocumentTypeLifecycleStatus.Active)
                Error("Mapping", "DocumentTypeInactive", "The selected Document Type is no longer active.");
            if (draft.DocumentTypeRowVersion != documentType.RowVersion)
                Error("Mapping", "DocumentTypeChanged", "The selected Document Type changed. Review mappings and save again.");
            if (draft.RoomId is Guid roomId && !AvailableInRoom(documentType, roomId))
                Error("Destination", "DocumentTypeRoomMismatch", "The selected Document Type is not available in this room.");
        }

        if (draft.BaseFolderId is not null && (baseFolder is null || baseFolder.Status != "Active" || baseFolder.RoomId != draft.RoomId))
            Error("Destination", "BaseFolderUnavailable", "The selected base folder is unavailable or belongs to another room.", "baseFolderId");

        var elements = ReadElements(draft.Definition);
        if (documentType is not null)
        {
            var mappings = ReadMappings(draft.Mapping, issues);
            var fields = documentType.Fields.Where(field => !field.IsRetired).ToArray();
            foreach (var mapping in mappings.Where(mapping => fields.All(field => !field.FieldKey.Equals(mapping.FieldKey, StringComparison.OrdinalIgnoreCase))))
                Error("Mapping", "MappingFieldUnknown", $"Mapped index field '{mapping.FieldKey}' is not part of the selected Document Type.");

            foreach (var field in fields)
            {
                var mapping = mappings.FirstOrDefault(item => item.FieldKey.Equals(field.FieldKey, StringComparison.OrdinalIgnoreCase));
                var canUseDefault = !string.IsNullOrWhiteSpace(field.DefaultValue);
                var canAutoSequence = field.FieldType == DocumentMetadataFieldType.AutoSequence;
                if (mapping is null && field.IsRequired && !canUseDefault && !canAutoSequence)
                {
                    Error("Mapping", "RequiredFieldUnmapped", $"Map required index field '{field.Label}'.", $"mapping.{field.FieldKey}");
                    continue;
                }
                if (mapping is null) continue;
                ValidateMapping(mapping, field, elements, issues);
            }

            if (elements.Values.Any(kind => kind == "fileUpload") && !documentType.AllowMultipleFiles)
                Error("Content", "MultipleFilesNotAllowed", "This form accepts supporting files, but the selected Document Type does not allow multiple content items.");
            var configuredUploadBytes = MaximumUploadBytes(draft.Definition);
            if (documentType.MaximumDocumentSizeBytes is long maximum && configuredUploadBytes >= maximum)
                Error("Content", "UploadCapacityExceedsDocumentLimit", "Configured supporting-file limits leave no capacity for the completed form PDF under this Document Type's maximum size.");

            ValidatePatternSafety(draft, documentType, issues);
            var previewInputs = PreviewInputs(documentType, mappings, elements, sampleValues, issues);
            IReadOnlyList<ValidatedDocumentMetadataValue> validated = [];
            try { validated = DocumentMetadataValueValidator.Validate(documentType, previewInputs); }
            catch (DocumentMetadataValidationException error) { Error("Mapping", "SampleValueInvalid", error.Message); }
            var canonical = validated.ToDictionary(item => item.FieldKey, item => item.ValueJson, StringComparer.OrdinalIgnoreCase);
            var namingValues = validated.ToDictionary(item => item.FieldKey, item => (object?)ParseValue(item.ValueJson), StringComparer.OrdinalIgnoreCase);
            foreach (var field in fields.Where(field => field.FieldType == DocumentMetadataFieldType.AutoSequence))
            {
                canonical[field.FieldKey] = JsonSerializer.Serialize("AUTO-000001");
                namingValues[field.FieldKey] = "AUTO-000001";
            }
            namingValues["submissionReference"] = "FRM-2026-000001";
            namingValues["submittedDate"] = DateTimeOffset.Parse("2026-01-15T12:00:00Z");
            namingValues["documentTypeCode"] = documentType.TypeCode;
            var name = DocumentNamingPolicy.Resolve(documentType.NamingPattern, namingValues, fields.Select(field => field.FieldKey).ToArray(), true);
            foreach (var issue in name.Issues) Error("Naming", issue.Code, issue.Message, issue.Token);
            documentNamePreview = name.Name;
            try
            {
                var segments = RepositoryFilingPath.Resolve(draft.DestinationPattern, canonical);
                IEnumerable<string> prefix = baseFolderPath is { Length: > 0 }
                    ? new[] { baseFolderPath }
                    : roomName is { Length: > 0 } ? new[] { roomName } : Array.Empty<string>();
                destinationPreview = prefix.Concat(segments).ToArray();
            }
            catch (ArgumentException error) { Error("Destination", "DestinationPreviewInvalid", error.Message, "destinationPattern"); }
        }

        if (draft.WorkflowId is not null)
        {
            var selected = workflowAssignments.FirstOrDefault(item => item.WorkflowId == draft.WorkflowId && item.WorkflowVersionNumber == draft.WorkflowVersion);
            if (selected is null) Error("Workflow", "WorkflowIncompatible", "The selected workflow version is no longer assigned to this Document Type.");
            else workflowName = selected.WorkflowName;
        }
        else workflowName = "No workflow";

        ValidateAccess(draft.AccessPolicy, issues);
        return Result();

        void Error(string category, string code, string message, string? path = null) => issues.Add(new("Error", category, code, message, path));
        FormPublishReview Result() => new(!issues.Any(issue => issue.Severity == "Error"), issues,
            documentNamePreview, destinationPreview, documentType?.Name, workflowName);
    }

    private static bool AvailableInRoom(DocumentTypeDefinition type, Guid roomId) => type.RoomScope switch
    {
        DocumentTypeRoomScope.AllRooms => true,
        DocumentTypeRoomScope.SelectedRooms => type.RoomIds.Contains(roomId),
        _ => false
    };

    private static Dictionary<string, string> ReadElements(JsonElement definition)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!definition.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return result;
        foreach (var page in pages.EnumerateArray())
            if (page.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Array)
                foreach (var element in elements.EnumerateArray())
                    if (element.TryGetProperty("elementKey", out var key) && element.TryGetProperty("kind", out var kind))
                        result[key.GetString() ?? ""] = kind.GetString() ?? "";
        return result;
    }

    private sealed record Mapping(string FieldKey, string SourceKind, string? ElementKey, JsonElement? FixedValue, string? SystemValue);

    private static IReadOnlyList<Mapping> ReadMappings(JsonElement value, ICollection<FormPublishDiagnostic> issues)
    {
        var result = new List<Mapping>();
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in fields.EnumerateArray())
        {
            if (!item.TryGetProperty("fieldKey", out var fieldKey) || !item.TryGetProperty("sourceKind", out var sourceKind))
            { issues.Add(new("Error", "Mapping", "MappingInvalid", "Every mapping needs a field and source.")); continue; }
            result.Add(new(fieldKey.GetString() ?? "", sourceKind.GetString() ?? "",
                item.TryGetProperty("elementKey", out var element) ? element.GetString() : null,
                item.TryGetProperty("fixedValue", out var fixedValue) ? fixedValue.Clone() : null,
                item.TryGetProperty("systemValue", out var system) ? system.GetString() : null));
        }
        if (result.Select(item => item.FieldKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            issues.Add(new("Error", "Mapping", "MappingDuplicate", "Each Document Type field can be mapped only once."));
        return result;
    }

    private static void ValidateMapping(Mapping mapping, DocumentMetadataFieldDefinition field,
        IReadOnlyDictionary<string, string> elements, ICollection<FormPublishDiagnostic> issues)
    {
        void Error(string code, string message) => issues.Add(new("Error", "Mapping", code, message, $"mapping.{field.FieldKey}"));
        switch (mapping.SourceKind)
        {
            case "FormField":
                if (mapping.ElementKey is null || !elements.TryGetValue(mapping.ElementKey, out var kind)) Error("FormFieldMissing", $"Choose a form field for '{field.Label}'.");
                else if (kind == "fileUpload") Error("UploadFieldCannotMap", "Supporting-file controls cannot be used as scalar index values.");
                else if (!Compatible(kind, field.FieldType)) Error("MappingTypeMismatch", $"The selected form field is not compatible with {field.FieldType}.");
                break;
            case "Fixed":
                if (mapping.FixedValue is null) Error("FixedValueRequired", $"Enter a fixed value for '{field.Label}'.");
                else try { _ = DocumentMetadataValueValidator.Validate(Isolated(field), [new(field.FieldKey, mapping.FixedValue.Value.GetRawText())]); }
                catch (DocumentMetadataValidationException error) { Error("FixedValueInvalid", error.Message); }
                break;
            case "Default": if (string.IsNullOrWhiteSpace(field.DefaultValue)) Error("DefaultUnavailable", $"'{field.Label}' has no Document Type default."); break;
            case "AutoSequence": if (field.FieldType != DocumentMetadataFieldType.AutoSequence) Error("AutoSequenceInvalid", $"'{field.Label}' is not an auto-sequence field."); break;
            case "System": if (mapping.SystemValue is not ("submissionReference" or "submittedAt" or "documentTypeCode")) Error("SystemValueInvalid", "Choose an approved system value."); break;
            default: Error("MappingSourceInvalid", $"Choose a valid source for '{field.Label}'."); break;
        }
    }

    private static bool Compatible(string kind, DocumentMetadataFieldType type) => type switch
    {
        DocumentMetadataFieldType.Text or DocumentMetadataFieldType.MultilineText or DocumentMetadataFieldType.User => kind is "shortText" or "longText" or "phone" or "dropdown" or "radioGroup",
        DocumentMetadataFieldType.Email => kind == "email",
        DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency => kind is "number" or "currency",
        DocumentMetadataFieldType.Date => kind == "date",
        DocumentMetadataFieldType.DateTime => kind is "date" or "dateTime",
        DocumentMetadataFieldType.Select => kind is "dropdown" or "radioGroup",
        DocumentMetadataFieldType.MultiSelect => kind == "checkboxGroup",
        DocumentMetadataFieldType.Checkbox => kind is "yesNo" or "consent",
        DocumentMetadataFieldType.AutoSequence => false,
        _ => false
    };

    private static IReadOnlyList<DocumentMetadataInput> PreviewInputs(DocumentTypeDefinition type, IReadOnlyList<Mapping> mappings,
        IReadOnlyDictionary<string, string> elements, JsonElement samples, ICollection<FormPublishDiagnostic> issues)
    {
        var result = new List<DocumentMetadataInput>();
        foreach (var field in type.Fields.Where(field => !field.IsRetired))
        {
            var mapping = mappings.FirstOrDefault(item => item.FieldKey.Equals(field.FieldKey, StringComparison.OrdinalIgnoreCase));
            if (mapping is null || mapping.SourceKind is "Default" or "AutoSequence") continue;
            JsonElement? value = mapping.SourceKind switch
            {
                "Fixed" => mapping.FixedValue,
                "System" => SystemSample(mapping.SystemValue, field.FieldType),
                "FormField" when mapping.ElementKey is not null && samples.ValueKind == JsonValueKind.Object && samples.TryGetProperty(mapping.ElementKey, out var sample) => sample.Clone(),
                "FormField" when mapping.ElementKey is not null && elements.TryGetValue(mapping.ElementKey, out var kind) => ElementSample(kind, field),
                _ => null
            };
            if (value is not null) result.Add(new(field.FieldKey, value.Value.GetRawText()));
        }
        return result;
    }

    private static JsonElement SystemSample(string? value, DocumentMetadataFieldType type) => Json(value switch
    {
        "submittedAt" when type == DocumentMetadataFieldType.Date => "2026-01-15",
        "submittedAt" => "2026-01-15T12:00:00Z",
        "documentTypeCode" => "FORM",
        _ => "FRM-2026-000001"
    });

    private static JsonElement ElementSample(string kind, DocumentMetadataFieldDefinition field) => kind switch
    {
        "number" or "currency" => Json(1250),
        "date" => Json("2026-01-15"),
        "dateTime" => Json("2026-01-15T12:00:00Z"),
        "email" => Json("customer@example.com"),
        "yesNo" or "consent" => Json(true),
        "checkboxGroup" => Json(field.Options.Take(1).DefaultIfEmpty("Sample").ToArray()),
        "dropdown" or "radioGroup" when field.Options.Count > 0 => Json(field.Options[0]),
        _ => Json($"Sample {field.Label}")
    };

    private static void ValidatePatternSafety(FormVersionDefinition draft, DocumentTypeDefinition type, ICollection<FormPublishDiagnostic> issues)
    {
        var keys = type.Fields.Where(field => !field.IsRetired).Select(field => field.FieldKey).ToArray();
        try { RepositoryFilingPath.ValidatePattern(draft.DestinationPattern, keys); }
        catch (ArgumentException error) { issues.Add(new("Error", "Destination", "DestinationPatternInvalid", error.Message, "destinationPattern")); }
        var sensitive = type.Fields.Where(field => field.IsSensitive).Select(field => field.FieldKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match token in TokenRegex().Matches(draft.DestinationPattern ?? ""))
            if (sensitive.Contains(token.Groups[1].Value)) issues.Add(new("Error", "Destination", "SensitivePathField", "Sensitive index fields cannot be used in destination paths.", "destinationPattern"));
        foreach (Match token in TokenRegex().Matches(type.NamingPattern ?? ""))
            if (sensitive.Contains(token.Groups[1].Value)) issues.Add(new("Error", "Naming", "SensitiveNamingField", "Sensitive index fields cannot be used in document names.", "namingPattern"));
    }

    private static void ValidateAccess(JsonElement access, ICollection<FormPublishDiagnostic> issues)
    {
        if (access.ValueKind != JsonValueKind.Object) { issues.Add(new("Error", "Access", "AccessPolicyRequired", "Configure how customers can access this form.")); return; }
        var mode = access.TryGetProperty("accessMode", out var value) ? value.GetString() : null;
        if (mode is not ("Public" or "VerifiedEmail" or "InvitationOnly")) issues.Add(new("Error", "Access", "AccessModeInvalid", "Choose Public link, Verified email, or Invitation only access."));
        DateTimeOffset? from = ReadDate(access, "availableFrom"); DateTimeOffset? until = ReadDate(access, "availableUntil");
        if (from is not null && until is not null && until <= from) issues.Add(new("Error", "Access", "AvailabilityWindowInvalid", "The end of the availability window must be after its start."));
        if (access.TryGetProperty("submissionLimit", out var limit) &&
            (limit.ValueKind != JsonValueKind.Number || !limit.TryGetInt64(out var number) || number <= 0))
            issues.Add(new("Error", "Access", "SubmissionLimitInvalid", "Maximum submissions must be a positive whole number."));
    }

    private static long MaximumUploadBytes(JsonElement definition)
    {
        long total = 0;
        if (!definition.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return total;
        foreach (var page in pages.EnumerateArray())
            if (page.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Array)
                foreach (var element in elements.EnumerateArray())
                    if (element.TryGetProperty("kind", out var kind) && kind.GetString() == "fileUpload" &&
                        element.TryGetProperty("upload", out var upload) &&
                        upload.TryGetProperty("maximumFiles", out var count) && count.TryGetInt64(out var files) &&
                        upload.TryGetProperty("maximumBytesPerFile", out var size) && size.TryGetInt64(out var bytes))
                        total = checked(total + checked(files * bytes));
        return total;
    }

    private static DateTimeOffset? ReadDate(JsonElement value, string property) =>
        value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(item.GetString(), out var date) ? date : null;
    private static DocumentTypeDefinition Isolated(DocumentMetadataFieldDefinition field) => new(Guid.Empty, "tenant", "TYPE", DocumentTypeLifecycleStatus.Active, 1, "Type", null, null, DocumentTypeRoomScope.AllRooms, "{documentTypeCode}", true, null, null, [], [field], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    private static object? ParseValue(string? json) { if (json is null) return null; using var value = JsonDocument.Parse(json); return value.RootElement.Clone(); }
    private static JsonElement Json<T>(T value) { using var json = JsonDocument.Parse(JsonSerializer.Serialize(value)); return json.RootElement.Clone(); }

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_.-]{0,127})(?::[^{}]+)?\}")]
    private static partial Regex TokenRegex();
}
