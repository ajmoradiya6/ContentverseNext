namespace Contentverse.Modules.Workflows;

public static class WorkflowBulkTaskValidator
{
    public static string EnsureCompatible(
        IReadOnlyList<WorkflowWorkItem> tasks,
        string outcome,
        string? comment = null)
    {
        if (tasks.Count is < 1 or > 100)
            throw new WorkflowRuntimeException("BulkTaskCountInvalid", "Select between 1 and 100 tasks.");
        if (tasks.Select(task => task.WorkItemId).Distinct().Count() != tasks.Count)
            throw new WorkflowRuntimeException("BulkTaskDuplicate", "Each selected task may appear only once.");
        if (tasks.Any(task => task.Status != WorkflowWorkItemStatus.Open))
            throw new WorkflowRuntimeException("BulkTaskOpenRequired", "Every selected task must still be open.");
        if (tasks.Any(task => task.QueueState != WorkflowTaskQueueState.Review))
            throw new WorkflowRuntimeException("BulkTaskReviewRequired", "Bulk completion is available only from the Review queue.");
        if (string.IsNullOrWhiteSpace(outcome))
            throw new WorkflowRuntimeException("OutcomeRequired", "Choose an outcome.");

        var key = CompatibilityKey(tasks[0]);
        if (tasks.Any(task => !string.Equals(CompatibilityKey(task), key, StringComparison.Ordinal)))
            throw new WorkflowRuntimeException(
                "BulkTaskIncompatible",
                "Selected tasks must use the same workflow revision, step, task type, and iteration purpose.");
        foreach (var task in tasks)
            WorkflowOutcomePolicy.EnsureCompletionAllowed(task, outcome, comment);
        return key;
    }

    public static string CompatibilityKey(WorkflowWorkItem task)
        => $"{task.WorkflowId:N}:{task.WorkflowVersionNumber}:{task.NodeId:N}:{task.NodeType}:{task.WorkItemPurpose}";
}
