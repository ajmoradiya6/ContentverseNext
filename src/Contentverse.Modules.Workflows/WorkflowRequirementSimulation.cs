namespace Contentverse.Modules.Workflows;

public enum WorkflowRequirementSimulationScenario { AcceptAll, CorrectOnce, LimitReached, TimedOut, NeedsAttention }

// Hypothetical task outcomes only. Never submits data or invokes external operations.
public sealed class WorkflowRequirementSimulation(WorkflowGraphDefinition graph, WorkflowRequirementSimulationScenario scenario)
{
    private readonly Dictionary<Guid, WorkflowRequirementStatus> states = [];
    private readonly HashSet<Guid> reviewed = [];
    public IReadOnlyDictionary<Guid, WorkflowRequirementStatus> States => states;
    // Explicit what-if preview only; affects no persisted requirement progress.
    public void AssumeCheckedRequirementsComplete(Guid nodeId)
    {
        foreach (var id in WorkflowRequirementPolicy.Selected(graph,nodeId,WorkflowRequirementBindingPurpose.Check))
            states[id] = WorkflowRequirementStatus.Accepted;
    }
    public bool IsComplete(Guid nodeId) => WorkflowRequirementPolicy.Selected(graph, nodeId, WorkflowRequirementBindingPurpose.Check)
        .All(id => WorkflowRequirementPolicy.IsSatisfied(states.GetValueOrDefault(id)));
    public void Visit(WorkflowNodeDefinition node, string? taskOutcome)
    {
        WorkflowRequirementPolicy.EnsureCheckpoint(graph, node.NodeId, states);
        foreach (var item in graph.Requirements?.Lists.SelectMany(list => list.Items) ?? [])
        {
            if (WorkflowRequirementPolicy.IsSatisfied(states.GetValueOrDefault(item.RequirementId))) continue;
            if (WorkflowRequirementPolicy.HasBinding(graph, node.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Fulfil)
                && (node.NodeType != WorkflowNodeType.ExternalRequest || taskOutcome == "Completed"))
                states[item.RequirementId] = item.Kind == WorkflowRequirementKind.Approval && taskOutcome is "Rejected" or "ChangesRequested"
                    ? WorkflowRequirementStatus.ChangesRequested : WorkflowRequirementPolicy.Submitted(item);
            if (WorkflowRequirementPolicy.HasBinding(graph, node.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Review)
                && states.GetValueOrDefault(item.RequirementId) == WorkflowRequirementStatus.AwaitingReview)
                states[item.RequirementId] = scenario == WorkflowRequirementSimulationScenario.LimitReached
                    || scenario == WorkflowRequirementSimulationScenario.CorrectOnce && reviewed.Add(item.RequirementId)
                    ? WorkflowRequirementStatus.ChangesRequested : WorkflowRequirementStatus.Accepted;
        }
        var finalOutcome = node.Configuration.GetValueOrDefault("finalOutcome") ?? taskOutcome;
        if (node.NodeType == WorkflowNodeType.End && finalOutcome is not ("Rejected" or "ChangesRequested"))
            WorkflowRequirementPolicy.EnsureCheckpoint(graph, node.NodeId, states, successfulEnd: true);
    }
}
