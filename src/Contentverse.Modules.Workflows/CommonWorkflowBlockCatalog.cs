namespace Contentverse.Modules.Workflows;

public static class CommonWorkflowBlockCatalog
{
    public static IReadOnlyList<WorkflowBlockDefinition> All { get; } =
    [
        Block("internal-work", "Internal work", "Complete a task, request approval, or do both in sequence with separate assignments and decisions.", "assignment", "group-completion", "review", "decision"),
        Block("collect-information", "Collect and validate information", "Collect required information and confirm that it is usable.", "collection", "validation"),
        Block("collect-documents", "Collect and validate documents", "Collect required documents and validate their completeness.", "collection", "documents", "validation"),
        Block("review-correct", "Review and correct", "Review submitted work and request bounded corrections.", "review", "correction", "repeat"),
        Block("approval", "Approval", "Ask an assigned user or group to approve or reject.", "assignment", "decision"),
        Block("multi-person-approval", "Multi-person approval", "Collect governed decisions from several people.", "assignment", "group-completion", "decision"),
        Block("send-wait-response", "Send and wait for response", "Send a governed request and wait until its deadline.", "communication", "deadline"),
        Block("retry-integration", "Retry an integration", "Run an allowlisted integration with bounded retry and idempotency.", "integration", "repeat", "idempotency"),
        Block("remind-until-completed", "Remind until completed", "Send a bounded number of reminders until work is complete.", "reminders", "deadline"),
        Block("generate-sign-document", "Generate and sign a document", "Generate governed content and request a provider-neutral signature.", "generation", "signature"),
        Block("reconcile-external-status", "Reconcile external status", "Check an external status until a terminal state is reached.", "integration", "repeat"),
        Block("repeat-until", "Repeat until a condition is satisfied", "Repeat a bounded set of actions with visible exit routes.", "repeat", "condition", "recovery"),
        Block("escalate-limit", "Escalate when a deadline or repeat limit is reached", "Assign unresolved work to a selected user or group.", "deadline", "escalation", "assignment")
    ];

    private static WorkflowBlockDefinition Block(
        string type, string name, string description, params string[] capabilities) =>
        new(type, 1, name, description, capabilities);
}
