using System.Text.Json;

namespace Contentverse.Modules.Workflows;

public sealed record WorkflowBusinessResultMapping(int Version, string Field, string AcceptedValue, string RejectedValue);

/// <summary>Explicit, bounded scalar mapping. Never infers a business decision from HTTP success.</summary>
public static class WorkflowBusinessResultPolicy
{
    public const string Key = "businessResultMappingJson";
    public static readonly string[] Fields = ["status", "outcome", "decision"];
    public static readonly string[] Values = ["accepted", "approved", "completed", "succeeded", "rejected", "declined", "failed", "cancelled"];
    public static bool TryRead(string? json, out WorkflowBusinessResultMapping? mapping)
    {
        mapping = null;
        try { mapping = JsonSerializer.Deserialize<WorkflowBusinessResultMapping>(json ?? "null", WorkflowRepeatConditionPolicy.Json); }
        catch (JsonException) { return false; }
        return mapping is { Version: 1 } && Fields.Contains(mapping.Field)
            && Values.Contains(mapping.AcceptedValue) && Values.Contains(mapping.RejectedValue)
            && mapping.AcceptedValue != mapping.RejectedValue;
    }
    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph) => graph.Nodes
        .Where(n => n.Configuration.ContainsKey(Key) && (n.NodeType is not (WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall)
            || !TryRead(n.Configuration[Key], out _)))
        .Select(n => new WorkflowValidationError("BusinessResultMappingInvalid", $"graph.nodes[{n.NodeKey}].configuration.{Key}",
            "Choose a supported response field and two different answers for the integration's business result.")).ToArray();

    public static string Map(WorkflowBusinessResultMapping mapping, string? response)
    {
        try {
            using var json = JsonDocument.Parse(response ?? "null");
            if (json.RootElement.ValueKind != JsonValueKind.Object) return "Unknown";
            // Duplicate properties are ambiguous and must not select a convenient last value.
            var fields = json.RootElement.EnumerateObject().Where(p => p.Name == mapping.Field).ToArray();
            if (fields.Length != 1 || fields[0].Value.ValueKind != JsonValueKind.String) return "Unknown";
            var value = fields[0].Value.GetString();
            return value == mapping.AcceptedValue ? "BusinessAccepted" : value == mapping.RejectedValue ? "BusinessRejected" : "Unknown";
        } catch (JsonException) { return "Unknown"; }
    }

    // Persist only a governed category, never the raw provider payload or its sensitive fields.
    public static string Snapshot(WorkflowBusinessResultMapping mapping, string? response) =>
        JsonSerializer.Serialize(new { version = 1, businessOutcome = Map(mapping, response) });

    public static string ReadSnapshot(string? status, string? snapshot)
    {
        if (status is null) return "NotStarted";
        if (status != "Succeeded") return "Unknown";
        try {
            using var json = JsonDocument.Parse(snapshot ?? "null");
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var v) && v == 1
                && json.RootElement.TryGetProperty("businessOutcome", out var outcome) && outcome.ValueKind == JsonValueKind.String
                && outcome.GetString() is "BusinessAccepted" or "BusinessRejected") return outcome.GetString()!;
        } catch (JsonException) { }
        return "Unknown";
    }
}
