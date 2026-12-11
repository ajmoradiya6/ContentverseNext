namespace Contentverse.Modules.Workflows;

public enum WorkflowLifecycleStatus { DraftOnly, Active, Archived }
public enum WorkflowVersionStatus { Draft, Active, Superseded }
public enum WorkflowRoomScope { OrganizationTemplate, AllRooms, SelectedRooms }
public enum WorkflowNodeType
{
    Start,
    HumanTask,
    Approval,
    Decision,
    InsuranceClaimDecision,
    ParallelSplit,
    ParallelJoin,
    SetMetadata,
    ChangeDocumentStatus,
    MoveDocument,
    AssignOwner,
    Notification,
    Timer,
    Escalation,
    ResolveParticipant,
    UpdateParticipant,
    ExternalRequest,
    EvidenceRequirement,
    WaitForEvidence,
    ValidateEvidence,
    RequestCorrection,
    SendEmail,
    SendSms,
    GenerateDocument,
    OcrClassificationExtraction,
    RequestSignature,
    IntegrationAction,
    WebhookApiCall,
    SlaGate,
    AddSupportingFile,
    End,
    RepeatUntil
}

public sealed record WorkflowStageFieldPolicy(
    string FieldKey,
    bool Visible,
    bool Required,
    bool Editable,
    string? DefaultValue,
    IReadOnlyList<string> AllowedRoles,
    string? ValidationPattern,
    string? ValidationMessage);

public sealed record WorkflowStageBehavior(
    Guid WorkflowInstanceId,
    Guid NodeId,
    string StageKey,
    string StageName,
    IReadOnlyList<WorkflowStageFieldPolicy> FieldPolicies);

public enum WorkflowInstanceStatus { Running, Completed, Failed, Cancelled }
public enum WorkflowWorkItemStatus { Waiting, Open, Completed, Cancelled }
public enum WorkflowTaskQueueState { New, Opened, Review }
public enum WorkflowScheduledActionStatus { Pending, Processing, Completed, Failed }

public sealed record WorkflowNodeDefinition(
    Guid NodeId,
    string NodeKey,
    string Name,
    WorkflowNodeType NodeType,
    decimal PositionX,
    decimal PositionY,
    IReadOnlyDictionary<string, string> Configuration);

public sealed record WorkflowEdgeWaypoint(decimal X, decimal Y);

public sealed record WorkflowEdgeDefinition(
    Guid EdgeId,
    Guid SourceNodeId,
    Guid TargetNodeId,
    string? Label,
    string? Condition)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorkflowEdgeWaypoint>? Waypoints { get; init; }
}

public sealed record WorkflowGraphDefinition(
    IReadOnlyList<WorkflowNodeDefinition> Nodes,
    IReadOnlyList<WorkflowEdgeDefinition> Edges)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowAuthoringMetadata? Authoring { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowRequirementsDefinition? Requirements { get; init; }
}

public sealed record WorkflowSummary(
    Guid WorkflowId,
    string WorkflowCode,
    string Name,
    string? Description,
    WorkflowLifecycleStatus LifecycleStatus,
    WorkflowRoomScope RoomScope,
    int? ActiveVersion,
    int? DraftVersion,
    long RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowDefinition(
    Guid WorkflowId,
    string TenantId,
    string WorkflowCode,
    string Name,
    string? Description,
    WorkflowLifecycleStatus LifecycleStatus,
    int? ActiveVersion,
    int? DraftVersion,
    long RowVersion,
    int VersionNumber,
    WorkflowVersionStatus VersionStatus,
    WorkflowRoomScope RoomScope,
    IReadOnlyList<Guid> RoomIds,
    WorkflowGraphDefinition Graph,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowVersionSummary(
    int VersionNumber,
    WorkflowVersionStatus VersionStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveWorkflowCommand(
    Guid? WorkflowId,
    string TenantId,
    string WorkflowCode,
    string Name,
    string? Description,
    WorkflowRoomScope RoomScope,
    IReadOnlyList<Guid> RoomIds,
    WorkflowGraphDefinition Graph,
    long? ExpectedRowVersion,
    string ChangedBy);

public sealed record WorkflowValidationError(string Code, string Path, string Message);

public sealed record WorkflowSafetyWarning(string Code, string Path, string Message);

public sealed record DocumentTypeWorkflowAssignment(
    Guid DocumentTypeId,
    Guid WorkflowId,
    int WorkflowVersionNumber,
    string WorkflowName,
    WorkflowTriggerMode TriggerMode,
    string TriggerSummary,
    WorkflowManualStartPermission ManualStartPermission,
    DateTimeOffset AssignedAt);

public sealed record WorkflowStartEligibility(
    Guid DocumentId,
    Guid WorkflowId,
    int WorkflowVersionNumber,
    string WorkflowName,
    WorkflowTriggerMode TriggerMode,
    string TriggerSummary,
    WorkflowManualStartPermission ManualStartPermission,
    bool HasStarted,
    Guid? WorkflowInstanceId);

public sealed record WorkflowInstance(
    Guid WorkflowInstanceId,
    string TenantId,
    Guid RoomId,
    Guid DocumentId,
    string DocumentName,
    Guid DocumentTypeId,
    Guid WorkflowId,
    int WorkflowVersionNumber,
    string WorkflowName,
    WorkflowInstanceStatus Status,
    Guid? CurrentNodeId,
    string? CurrentNodeName,
    long RowVersion,
    string StartedBy,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    string? FinalOutcome = null,
    int CurrentIteration = 1);

public sealed record WorkflowWorkItem(
    Guid WorkItemId,
    Guid WorkflowInstanceId,
    Guid DocumentId,
    string DocumentName,
    Guid RoomId,
    string WorkflowName,
    Guid NodeId,
    string NodeName,
    WorkflowNodeType NodeType,
    string? AssignedUserId,
    string? AssignedRole,
    WorkflowWorkItemStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DueAt,
    DateTimeOffset? CompletedAt,
    string? Outcome,
    string? Comment,
    long RowVersion,
    Guid WorkflowId,
    int WorkflowVersionNumber,
    WorkflowTaskQueueState QueueState,
    DateTimeOffset? OpenedAt,
    DateTimeOffset? ReviewMarkedAt,
    bool SignatureRequired,
    IReadOnlyList<string> RequiredSignatureFields,
    bool SignatureSatisfied,
    DateTimeOffset? SignedAt,
    IReadOnlyList<string>? SignatureRequiredOutcomes = null,
    bool RejectionReasonRequired = false,
    string? SignedOutcome = null,
    int IterationNumber = 1,
    string WorkItemPurpose = "Normal",
    Guid? ResumeNodeId = null,
    bool RequestChangesEnabled = false,
    string? RequestChangesTarget = null,
    Guid? RequestChangesTargetNodeId = null,
    IReadOnlyList<string>? AllowedActions = null,
    IReadOnlyDictionary<string, string>? ActionLabels = null,
    string CommentVisibility = "ParticipantsAndAdministrators",
    string PreviousParticipantNotifications = "OnResubmission",
    Guid? InputDocumentVersionId = null,
    Guid? CompletedDocumentVersionId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Instructions { get; init; }
}

public sealed record WorkflowTaskSignatureEvidence(
    Guid SignatureEvidenceId,
    Guid WorkItemId,
    Guid DocumentVersionId,
    Guid ArtifactId,
    string ArtifactSha256,
    string SignedBy,
    string Intent,
    string SignedOutcome,
    IReadOnlyList<string> FieldNames,
    IReadOnlyList<WorkflowSignatureFieldSnapshot> FieldSnapshot,
    DateTimeOffset SignedAt);

public sealed record WorkflowSignatureFieldSnapshot(
    string Name,
    string FieldType,
    int PageNumber,
    bool Completed);

public sealed record WorkflowTaskScheduleItem(
    string ActionType,
    DateTimeOffset DueAt,
    string Status);

public sealed record WorkflowWaitingState(
    string ActionType,
    string NodeName,
    DateTimeOffset ResumeAt,
    int IterationNumber);

public sealed record WorkflowTransition(
    Guid TransitionId,
    Guid WorkflowInstanceId,
    Guid? SourceNodeId,
    string? SourceNodeName,
    Guid TargetNodeId,
    string TargetNodeName,
    string TransitionKind,
    string? Outcome,
    string? Condition,
    string? ActorUserId,
    DateTimeOffset OccurredAt,
    int IterationNumber = 1);

public sealed record WorkflowSlaActionHistory(
    Guid HistoryId,
    Guid WorkflowInstanceId,
    Guid TaskGroupId,
    Guid SlaActionId,
    Guid NodeId,
    string NodeName,
    string ActionType,
    int IterationNumber,
    string? Outcome,
    string? Reason,
    string ConfiguredBy,
    string ExecutedBy,
    DateTimeOffset OccurredAt);

public sealed record WorkflowCommentActivity(
    Guid CommentId,
    Guid WorkflowInstanceId,
    Guid WorkItemId,
    Guid NodeId,
    string NodeName,
    int IterationNumber,
    string CommentText,
    string Visibility,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record WorkflowInstanceDetails(
    WorkflowInstance Instance,
    IReadOnlyList<WorkflowWorkItem> WorkItems,
    IReadOnlyList<WorkflowTransition> Transitions,
    IReadOnlyList<WorkflowSlaActionHistory>? SlaActions = null,
    IReadOnlyList<WorkflowCommentActivity>? Comments = null,
    string TerminationPolicy = "TenantAdministrators",
    bool TerminationReasonRequired = true);

public sealed record WorkflowRuntimeSummary(
    WorkflowInstance Instance,
    int OpenTaskCount,
    int FailedActionCount,
    int PendingActionCount,
    int FailedNotificationCount,
    int QueuedNotificationCount,
    int DeliveredNotificationCount,
    int DeadLetteredNotificationCount,
    string? FailureCode,
    string? FailureMessage);

public sealed record WorkflowRuntimeHealth(
    int PendingStartCount,
    int PendingActionCount,
    int PendingSlaCount,
    int PendingWorkflowNotificationCount,
    int QueuedEmailCount,
    int FailedCount,
    int DeadLetteredEmailCount,
    int ActiveLeaseCount,
    int StaleLeaseCount,
    DateTimeOffset? OldestPendingAt,
    DateTimeOffset SampledAt);

public sealed record WorkflowNotificationTemplate(
    string TemplateKey,
    string Name,
    string SubjectTemplate,
    string BodyTemplate,
    string BodyFormat,
    long RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record SaveWorkflowNotificationTemplateCommand(
    string TenantId,
    string TemplateKey,
    string Name,
    string SubjectTemplate,
    string BodyTemplate,
    string BodyFormat,
    long? ExpectedRowVersion,
    string ChangedBy);

public sealed record StartDocumentWorkflowCommand(
    string TenantId,
    Guid RoomId,
    Guid DocumentId,
    string DocumentName,
    Guid DocumentTypeId,
    string StartedBy,
    WorkflowStartSource Source = WorkflowStartSource.DocumentCreated);

public sealed record CompleteWorkflowWorkItemCommand(
    string TenantId,
    Guid WorkItemId,
    string ActorUserId,
    Guid? ActorCanonicalUserId,
    IReadOnlySet<string> ActorRoles,
    string Outcome,
    string? Comment,
    long ExpectedRowVersion);

public sealed record AddWorkflowCommentCommand(
    string TenantId,
    Guid WorkItemId,
    string ActorUserId,
    Guid? ActorCanonicalUserId,
    IReadOnlySet<string> ActorRoles,
    string Comment,
    long ExpectedRowVersion);

public sealed record TerminateWorkflowInstanceCommand(
    string TenantId,
    Guid WorkflowInstanceId,
    long ExpectedRowVersion,
    string ActorUserId,
    Guid? ActorCanonicalUserId,
    IReadOnlySet<string> ActorRoles,
    bool ActorIsTenantAdministrator,
    string? Reason);

public sealed record UpdateWorkflowTaskQueueStateCommand(
    string TenantId,
    Guid WorkItemId,
    string ActorUserId,
    Guid? ActorCanonicalUserId,
    IReadOnlySet<string> ActorRoles,
    WorkflowTaskQueueState QueueState,
    long ExpectedRowVersion);

public sealed record BulkCompleteWorkflowTaskItem(Guid WorkItemId, long ExpectedRowVersion);

public sealed record BulkCompleteWorkflowTasksCommand(
    string TenantId,
    IReadOnlyList<BulkCompleteWorkflowTaskItem> Items,
    string ActorUserId,
    Guid? ActorCanonicalUserId,
    IReadOnlySet<string> ActorRoles,
    string Outcome,
    string? Comment);

public sealed record BulkWorkflowTaskCompletionResult(
    IReadOnlyList<WorkflowWorkItem> Completed,
    string CompatibilityKey);

public sealed record RecordWorkflowTaskSignatureCommand(
    string TenantId,
    Guid WorkItemId,
    string ActorUserId,
    Guid? ActorCanonicalUserId,
    IReadOnlySet<string> ActorRoles,
    Guid DocumentVersionId,
    Guid ArtifactId,
    IReadOnlyList<string> FieldNames,
    IReadOnlyList<WorkflowSignatureFieldSnapshot> FieldSnapshot,
    string Intent,
    string Outcome,
    long ExpectedRowVersion);

public sealed record ReassignWorkflowWorkItemCommand(
    string TenantId,
    Guid WorkItemId,
    string? AssignedUserId,
    string? AssignedRole,
    long ExpectedRowVersion,
    string ChangedBy);

public sealed record OperateWorkflowInstanceCommand(
    string TenantId,
    Guid WorkflowInstanceId,
    long ExpectedRowVersion,
    string ChangedBy,
    string? Reason);

public sealed record WorkflowRuntimeProcessingResult(
    int Claimed,
    int Completed,
    int Failed);

public sealed record WorkflowSimulationRequest(
    WorkflowGraphDefinition Graph,
    IReadOnlyDictionary<string, string?> Context,
    WorkflowRequirementSimulationScenario RequirementScenario = WorkflowRequirementSimulationScenario.AcceptAll);

public sealed record WorkflowSimulationStep(
    int Sequence,
    Guid NodeId,
    string NodeName,
    WorkflowNodeType NodeType,
    string Detail);

public sealed record WorkflowSimulationResult(
    bool Completed,
    IReadOnlyList<WorkflowSimulationStep> Steps,
    IReadOnlyList<string> Problems);

public sealed class WorkflowConcurrencyException(string message) : InvalidOperationException(message);
public sealed class WorkflowNotFoundException(string message) : InvalidOperationException(message);
public sealed class WorkflowTaskAccessException(string message) : UnauthorizedAccessException(message);
public sealed class WorkflowRuntimeException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
public sealed class WorkflowValidationException(IReadOnlyList<WorkflowValidationError> errors)
    : ArgumentException("The workflow graph is invalid.")
{
    public IReadOnlyList<WorkflowValidationError> Errors { get; } = errors;
}
