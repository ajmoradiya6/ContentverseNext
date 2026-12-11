namespace Contentverse.Modules.Workflows;

public static class WorkflowAuthoringContractVersions
{
    public const int Current = 1;
}

public enum WorkflowAssignmentSubjectKind
{
    Initiator,
    Users,
    Group,
    RoomMembers,
    LegacyRole
}

public enum WorkflowGroupCompletionPolicy
{
    Anyone,
    Everyone,
    MinimumCount,
    Percentage,
    Sequential
}

public sealed record WorkflowAssignmentBinding(
    int Version,
    WorkflowAssignmentSubjectKind SubjectKind,
    IReadOnlyList<Guid> UserIds,
    Guid? GroupId,
    WorkflowGroupCompletionPolicy CompletionPolicy,
    int? MinimumCount,
    decimal? RequiredPercentage,
    IReadOnlyList<Guid> SequentialUserIds,
    string? LegacyRoleCode = null);

public sealed record WorkflowRepeatPolicy(
    int Version,
    string SuccessCondition,
    int MaximumIterations,
    string OverallDeadline,
    string? DelayBetweenIterations,
    string? ReminderInterval,
    int MaximumReminders,
    Guid RepeatTargetNodeId,
    string IdempotencyPolicy);

public sealed record WorkflowBlockInstance(
    Guid BlockInstanceId,
    string BlockType,
    int BlockVersion,
    string Name,
    IReadOnlyList<Guid> NodeIds,
    Guid EntryNodeId,
    IReadOnlyList<Guid> ExitNodeIds,
    IReadOnlyDictionary<string, string> Configuration);

public sealed record GuidedWorkflowAnswer(
    string QuestionKey,
    string AnswerJson);

public sealed record WorkflowAuthoringMetadata(
    int Version,
    IReadOnlyList<GuidedWorkflowAnswer> GuidedAnswers,
    IReadOnlyList<WorkflowBlockInstance> Blocks,
    IReadOnlyDictionary<string, string> GeneratedFingerprints);

public sealed record GuidedWorkflowGenerationRequest(
    int Version,
    string Name,
    string TriggerDescription,
    string CollectionDescription,
    string AssignmentMode,
    IReadOnlyList<Guid> UserIds,
    Guid? GroupId,
    string CompletionRule,
    int? MinimumCompletions,
    decimal? RequiredPercentage,
    bool ApprovalRequired,
    bool RepeatWhenUnsuccessful,
    int MaximumIterations,
    string OverallDeadline,
    string? DelayBetweenIterations,
    string? ReminderInterval,
    int MaximumReminders,
    string? IntegrationDescription,
    string CompletionDescription,
    Guid? ReusableBlockTemplateId = null,
    string IncompleteAction = "RequestCorrection",
    string RejectedAction = "HumanResolution",
    string LimitReachedAction = "HumanResolution",
    Guid? IntegrationConnectionId = null,
    string? IntegrationOperationKey = null);

public sealed record GuidedWorkflowPreviewRequest(
    GuidedWorkflowGenerationRequest Answers,
    WorkflowGraphDefinition? ExistingGraph = null);

public sealed record GuidedWorkflowGenerationResult(
    WorkflowGraphDefinition Graph,
    string PlainLanguageSummary,
    IReadOnlyList<WorkflowValidationError> ValidationErrors);

public sealed record WorkflowBlockDefinition(
    string BlockType,
    int Version,
    string Name,
    string Description,
    IReadOnlyList<string> Capabilities);

public sealed record WorkflowBlockTemplateContent(
    IReadOnlyList<WorkflowNodeDefinition> Nodes,
    IReadOnlyList<WorkflowEdgeDefinition> Edges,
    Guid EntryNodeId,
    IReadOnlyList<Guid> ExitNodeIds);

public sealed record WorkflowBlockTemplate(
    Guid TemplateId,
    string TenantId,
    string TemplateCode,
    string Name,
    string? Description,
    int Version,
    WorkflowBlockTemplateContent Content,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record SaveWorkflowBlockTemplateCommand(
    string TenantId,
    string TemplateCode,
    string Name,
    string? Description,
    WorkflowBlockTemplateContent Content,
    string ChangedBy);
