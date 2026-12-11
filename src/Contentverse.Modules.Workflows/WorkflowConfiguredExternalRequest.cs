using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows;

// Server-owned snapshot on the existing request row, not a second Workflow definition.
public sealed record WorkflowConfiguredExternalPayload(
    int SetupVersion, int Iteration, string TemplateKey, string? Instructions,
    IReadOnlyList<WorkflowRequirementDefinition> RequestedItems,
    WorkflowExternalRequestPermissions Permissions,
    IReadOnlyDictionary<Guid, Guid> EvidenceRequirements,
    IReadOnlyList<WorkflowExternalInformationFieldDefinition> InformationFields)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowExternalInvitationBinding? Invitation { get; init; }
}

public sealed record WorkflowExternalInvitationBinding(int Version, Guid ContactPointId, string ValueHash, WorkflowRequirementField? RecipientField);

public sealed record WorkflowExternalRequestedItem(Guid RequirementId, string Name,
    WorkflowRequirementKind Kind, bool Required, string? Instructions, bool Supplied);

public static class WorkflowConfiguredExternalRequest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static WorkflowConfiguredExternalPayload? Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("setupVersion", out var version)) return null;
        if (!version.TryGetInt32(out var number) || number != 1)
            throw new UnifiedDocumentWorkflowValidationException("This request version is not supported.");
        var value = JsonSerializer.Deserialize<WorkflowConfiguredExternalPayload>(json, Json);
        if (value is null || value.Iteration < 1 || value.RequestedItems is null || value.Permissions is null
            || value.EvidenceRequirements is null || value.InformationFields is null
            || value.RequestedItems.Count is < 1 or > 25)
            throw new UnifiedDocumentWorkflowValidationException("This request configuration is unavailable.");
        return value;
    }

    public static string NormalizeOutcome(string outcome) => outcome switch
    {
        "Expired" => "NoResponse",
        "Revoked" or "NeedsResolution" => "DeliveryFailed",
        _ => outcome
    };

    public static IReadOnlyDictionary<string, object?> ValidateValues(WorkflowConfiguredExternalPayload payload, IReadOnlyDictionary<string, string?>? supplied)
    {
        supplied ??= new Dictionary<string, string?>();
        var items = payload.RequestedItems.Where(item => item.Kind != WorkflowRequirementKind.Document)
            .ToDictionary(item => item.RequirementId.ToString("N"), StringComparer.Ordinal);
        if (supplied.Count > items.Count || supplied.Keys.Any(key => !items.ContainsKey(key)))
            throw new UnifiedDocumentWorkflowValidationException("This request does not allow one of the submitted fields.");
        var result = new Dictionary<string, object?>();
        foreach (var (key, item) in items)
        {
            if (!WorkflowExternalRequestSetupPolicy.Allows(payload.Permissions, item.Kind))
                throw new UnifiedDocumentWorkflowValidationException("This action is not permitted by the request.");
            var text = supplied.GetValueOrDefault(key)?.Trim();
            if (text?.Length > 4000 || item.Required && string.IsNullOrWhiteSpace(text))
                throw new UnifiedDocumentWorkflowValidationException($"Supply '{item.Name}' within 4,000 characters.");
            if (item.Kind == WorkflowRequirementKind.Confirmation && !string.IsNullOrEmpty(text) && text != "true")
                throw new UnifiedDocumentWorkflowValidationException($"Confirm '{item.Name}' before completing this request.");
            result[key] = string.IsNullOrEmpty(text) ? null : text;
        }
        var mapped = supplied.Where(pair => payload.InformationFields.Any(field => field.Key == pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var pair in WorkflowExternalInformationSchema.ValidateSubmission(payload.InformationFields, mapped)) result[pair.Key] = pair.Value;
        foreach (var field in payload.InformationFields.Where(field => field.FieldType == "Email"))
            if (result[field.Key] is string email && !WorkflowExternalRequestSetupPolicy.IsEmail(email))
                throw new UnifiedDocumentWorkflowValidationException($"Enter a valid email address for '{field.Label}'.");
        return result;
    }
}
