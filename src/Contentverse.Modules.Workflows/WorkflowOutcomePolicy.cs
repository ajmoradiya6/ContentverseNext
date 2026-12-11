namespace Contentverse.Modules.Workflows;

public static class WorkflowOutcomePolicy
{
    public static bool IsApprovalOutcome(string? outcome)
        => string.Equals(outcome?.Trim(), "Approved", StringComparison.OrdinalIgnoreCase)
           || string.Equals(outcome?.Trim(), "Rejected", StringComparison.OrdinalIgnoreCase)
           || string.Equals(outcome?.Trim(), "ChangesRequested", StringComparison.OrdinalIgnoreCase);

    public static bool RequiresSignature(WorkflowWorkItem task, string outcome)
    {
        if (!task.SignatureRequired) return false;
        var configured = task.SignatureRequiredOutcomes is { Count: > 0 }
            ? task.SignatureRequiredOutcomes
            : task.NodeType == WorkflowNodeType.Approval ? ["Approved"] : ["Completed"];
        return configured.Any(value => string.Equals(value, outcome.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static void EnsureCompletionAllowed(WorkflowWorkItem task, string outcome, string? comment)
    {
        var normalized = outcome.Trim();
        if (normalized.Length is < 1 or > 100)
            throw new WorkflowRuntimeException(
                "WorkflowOutcomeInvalid", "Choose an outcome of 100 characters or fewer.");
        if (comment?.Trim().Length > 4000)
            throw new WorkflowRuntimeException(
                "WorkflowCommentInvalid", "Enter a comment of 4,000 characters or fewer.");
        if (task.WorkItemPurpose == "Resubmission")
        {
            if (!string.Equals(normalized, "Resubmitted", StringComparison.OrdinalIgnoreCase))
                throw new WorkflowRuntimeException("WorkflowResubmissionOutcomeInvalid", "A requested-change task must be resubmitted.");
            return;
        }
        if (task.NodeType == WorkflowNodeType.Approval && !IsApprovalOutcome(normalized))
            throw new WorkflowRuntimeException("ApprovalOutcomeInvalid", "Approval tasks accept Approved, Rejected, or Changes requested when configured.");
        var allowedActions = task.AllowedActions is { Count: > 0 }
            ? task.AllowedActions
            : task.NodeType == WorkflowNodeType.Approval
                ? ["Approved", "Rejected", "ChangesRequested", "Comment"]
                : ["Completed", "Comment"];
        if (!allowedActions.Any(value => string.Equals(value, normalized, StringComparison.OrdinalIgnoreCase)))
            throw new WorkflowRuntimeException(
                "WorkflowActionNotAllowed",
                $"The {normalized} action is not enabled for this workflow step.");
        if (task.NodeType == WorkflowNodeType.Approval
            && string.Equals(normalized, "ChangesRequested", StringComparison.OrdinalIgnoreCase))
        {
            if (!task.RequestChangesEnabled)
                throw new WorkflowRuntimeException("WorkflowRequestChangesUnavailable", "Request changes is not enabled for this approval step.");
            if (string.IsNullOrWhiteSpace(comment))
                throw new WorkflowRuntimeException("WorkflowRequestChangesInstructionsRequired", "Add instructions describing the required changes.");
        }
        if (task.SignatureSatisfied && !string.IsNullOrWhiteSpace(task.SignedOutcome)
            && !string.Equals(task.SignedOutcome, normalized, StringComparison.OrdinalIgnoreCase))
            throw new WorkflowRuntimeException(
                "WorkflowSignedOutcomeMismatch",
                $"The governed signature was recorded for {task.SignedOutcome}. Complete that decision or restart the task signature.");
        if (task.NodeType == WorkflowNodeType.Approval
            && string.Equals(normalized, "Rejected", StringComparison.OrdinalIgnoreCase)
            && task.RejectionReasonRequired
            && string.IsNullOrWhiteSpace(comment))
            throw new WorkflowRuntimeException("WorkflowRejectionReasonRequired", "Explain why this approval is being rejected.");
        if (RequiresSignature(task, normalized) && !task.SignatureSatisfied)
            throw new WorkflowRuntimeException(
                "WorkflowTaskSignatureRequired",
                $"Complete the governed signature required for the {normalized.ToLowerInvariant()} outcome.");
    }
}
