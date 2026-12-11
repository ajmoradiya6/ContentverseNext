namespace Contentverse.Modules.Workflows;

public static class WorkflowRequirementPolicy
{
    public static bool IsSatisfied(WorkflowRequirementStatus state) => state is WorkflowRequirementStatus.Accepted or WorkflowRequirementStatus.Completed;
    public static WorkflowRequirementStatus Submitted(WorkflowRequirementDefinition item) =>
        item.Completion == WorkflowRequirementCompletion.Accepted ? WorkflowRequirementStatus.AwaitingReview : WorkflowRequirementStatus.Completed;
    public static bool HasBinding(WorkflowGraphDefinition graph, Guid nodeId, Guid requirementId, WorkflowRequirementBindingPurpose purpose) =>
        graph.Requirements?.Bindings.Any(binding => binding.NodeId == nodeId && binding.Purpose == purpose && binding.RequirementIds.Contains(requirementId)) == true;
    public static IReadOnlyList<Guid> Selected(WorkflowGraphDefinition graph, Guid nodeId, WorkflowRequirementBindingPurpose purpose) =>
        graph.Requirements?.Bindings.Where(binding => binding.NodeId == nodeId && binding.Purpose == purpose)
            .SelectMany(binding => binding.RequirementIds).Distinct()
            .Where(id => purpose != WorkflowRequirementBindingPurpose.Check || graph.Requirements.Lists.SelectMany(list => list.Items).Any(item => item.RequirementId == id && item.Required))
            .ToArray() ?? [];

    public static WorkflowRequirementStatus Apply(WorkflowRequirementDefinition item, WorkflowRequirementStatus current,
        WorkflowRequirementAction action, bool canSubmit, bool canReview, bool hasSource, string? reason)
    {
        if (!Enum.IsDefined(action)) throw new WorkflowRuntimeException("RequirementActionInvalid", "Choose a supported requirement action.");
        if (action == WorkflowRequirementAction.Submit)
        {
            if (!canSubmit || item.Kind is WorkflowRequirementKind.InternalTask or WorkflowRequirementKind.Approval or WorkflowRequirementKind.Signature or WorkflowRequirementKind.IntegrationResult)
                throw new WorkflowTaskAccessException("This step does not allow you to submit this requirement.");
            if (IsSatisfied(current)) throw new WorkflowRuntimeException("RequirementAlreadySatisfied", "This item is already complete; only outstanding items need resubmission.");
            if (!hasSource) throw new WorkflowRuntimeException("RequirementSubmissionMissing", "Supply the requested answer, information or document before submitting.");
            return Submitted(item);
        }
        if (!canReview) throw new WorkflowTaskAccessException("This step does not allow you to review this requirement.");
        if (current != WorkflowRequirementStatus.AwaitingReview)
            throw new WorkflowConcurrencyException("This item is no longer awaiting review. Refresh its current status.");
        if (action == WorkflowRequirementAction.RequestChanges)
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new WorkflowRuntimeException("RequirementCorrectionReasonRequired", "Explain what needs to be corrected.");
            return WorkflowRequirementStatus.ChangesRequested;
        }
        return WorkflowRequirementStatus.Accepted;
    }

    public static void EnsureCheckpoint(WorkflowGraphDefinition graph, Guid nodeId,
        IReadOnlyDictionary<Guid, WorkflowRequirementStatus> states, bool successfulEnd = false)
    {
        var missing = (graph.Requirements?.Lists ?? []).Where(list => successfulEnd || list.BeforeNodeId == nodeId)
            .SelectMany(list => list.Items).FirstOrDefault(item => item.Required && !IsSatisfied(states.GetValueOrDefault(item.RequirementId)));
        if (missing is not null)
            throw new WorkflowRuntimeException("WorkflowRequirementIncomplete", $"Complete '{missing.Name}' before continuing to this step.");
    }
}
