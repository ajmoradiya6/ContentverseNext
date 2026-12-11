namespace Contentverse.Modules.Workflows;

public enum WorkflowTriggerMode { Automatic, Conditional, Manual }
public enum WorkflowStartSource { DocumentCreated, Manual }
public enum WorkflowManualStartPermission { RoomMembers, DocumentManagers, TenantAdministrators }

public sealed record WorkflowTriggerPolicy(
    WorkflowTriggerMode Mode,
    string Event,
    string? Condition,
    WorkflowManualStartPermission ManualStartPermission)
{
    public string Summary => Mode switch
    {
        WorkflowTriggerMode.Automatic => "Starts automatically when the document is created",
        WorkflowTriggerMode.Conditional => string.IsNullOrWhiteSpace(Condition)
            ? "Starts when document conditions match"
            : $"Starts when {WorkflowDecisionEvaluator.Describe(Condition)}",
        _ => "Started manually by an authorized user"
    };

    public static WorkflowTriggerPolicy FromGraph(WorkflowGraphDefinition graph)
    {
        var start = graph.Nodes.SingleOrDefault(node => node.NodeType == WorkflowNodeType.Start);
        if (start is null) return AutomaticDefault;
        var mode = Enum.TryParse<WorkflowTriggerMode>(start.Configuration.GetValueOrDefault("triggerMode"), true, out var parsedMode)
            ? parsedMode : WorkflowTriggerMode.Automatic;
        var permission = Enum.TryParse<WorkflowManualStartPermission>(start.Configuration.GetValueOrDefault("manualStartPermission"), true, out var parsedPermission)
            ? parsedPermission : WorkflowManualStartPermission.RoomMembers;
        return new(mode, start.Configuration.GetValueOrDefault("triggerEvent")?.Trim() ?? "DocumentCreated",
            start.Configuration.GetValueOrDefault("triggerCondition")?.Trim(), permission);
    }

    public static WorkflowTriggerPolicy AutomaticDefault { get; } = new(
        WorkflowTriggerMode.Automatic, "DocumentCreated", null, WorkflowManualStartPermission.RoomMembers);
}
