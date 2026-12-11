namespace Contentverse.Modules.Workflows;

public sealed record WorkflowBackgroundResult(string JobKind, Guid JobId, string? ConfirmedOutcome, Guid NodeId, string Name);
public sealed record ConfirmWorkflowBackgroundResult(CompleteWorkflowWorkItemCommand Actor,
    string JobKind, Guid JobId, string ConfirmedOutcome, string Evidence);

public static class WorkflowBackgroundResolutionPolicy
{
    public static bool OwnsRecovery(WorkflowGraphDefinition graph,Guid taskNode,Guid? operationNode=null) =>
        graph.Nodes.Where(WorkflowAutomaticDeadlinePolicy.Enabled).Any(loop=>
            graph.Edges.Any(e=>e.SourceNodeId==loop.NodeId && e.Label is "TimedOut" or "NeedsAttention" && e.TargetNodeId==taskNode)
            && (operationNode is null || WorkflowAutomaticDeadlinePolicy.Body(graph,loop).Contains(operationNode.Value)
                || WorkflowRepeatConditionPolicy.TryRead(loop,out var setup) && setup is {Kind:"IntegrationResult"} && setup.IntegrationNodeId==operationNode));
    public static void Validate(string kind, string outcome, string evidence)
    {
        if (kind is not ("Integration" or "Generation" or "Signature")
            || outcome is not ("Succeeded" or "NotPerformed")
            || string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length is < 10 or > 2000)
            throw new WorkflowRuntimeException("WorkflowBackgroundConfirmationInvalid",
                "Choose a confirmed final result and explain how you checked it (10–2,000 characters). Pending or unknown results cannot be cleared.");
    }
}
