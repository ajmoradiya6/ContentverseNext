namespace Contentverse.Modules.Workflows;

public interface IWorkflowRepository
{
    ValueTask<IReadOnlyList<WorkflowSummary>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<WorkflowDefinition?> FindAsync(string tenantId, Guid workflowId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowVersionSummary>> ListVersionsAsync(string tenantId, Guid workflowId, CancellationToken cancellationToken = default);
    ValueTask<WorkflowDefinition> SaveDraftAsync(SaveWorkflowCommand command, CancellationToken cancellationToken = default);
    ValueTask<WorkflowDefinition> ActivateAsync(string tenantId, Guid workflowId, long expectedRowVersion, string changedBy, CancellationToken cancellationToken = default);
    ValueTask<WorkflowDefinition> ArchiveAsync(string tenantId, Guid workflowId, long expectedRowVersion, string changedBy, CancellationToken cancellationToken = default);
    ValueTask<DocumentTypeWorkflowAssignment> AssignToDocumentTypeAsync(
        string tenantId,
        Guid documentTypeId,
        Guid workflowId,
        int workflowVersionNumber,
        string changedBy,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DocumentTypeWorkflowAssignment>> ListDocumentTypeAssignmentsAsync(
        string tenantId,
        Guid documentTypeId,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowBlockTemplate>> ListBlockTemplatesAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowBlockTemplate> CreateBlockTemplateAsync(
        SaveWorkflowBlockTemplateCommand command,
        CancellationToken cancellationToken = default);
}

public interface IWorkflowRuntimeRepository
{
    ValueTask<IReadOnlyList<WorkflowRequirementProgress>> ListRequirementProgressAsync(
        string tenantId, Guid instanceId, Guid? activeTaskNodeId, CancellationToken cancellationToken = default);
    ValueTask UpdateRequirementAsync(UpdateWorkflowRequirementCommand command, CancellationToken cancellationToken = default);
    ValueTask<WorkflowInstance?> StartForDocumentAsync(
        StartDocumentWorkflowCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<bool> QueueDocumentCreatedStartAsync(
        StartDocumentWorkflowCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowStartEligibility?> FindStartEligibilityAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowWorkItem>> ListMyTasksAsync(
        string tenantId,
        string actorUserId,
        Guid? actorCanonicalUserId,
        IReadOnlySet<string> actorRoles,
        WorkflowWorkItemStatus? status = WorkflowWorkItemStatus.Open,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowWorkItem?> FindMyOpenTaskAsync(
        string tenantId,
        Guid workItemId,
        string actorUserId,
        Guid? actorCanonicalUserId,
        IReadOnlySet<string> actorRoles,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowTaskScheduleItem>> ListTaskScheduleAsync(
        string tenantId,
        Guid workItemId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowWaitingState?> FindWaitingStateAsync(
        string tenantId,
        Guid workflowInstanceId,
        CancellationToken cancellationToken = default);
    ValueTask<string?> FindBackgroundStopNoticeAsync(string tenantId, Guid workflowInstanceId,
        CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
    ValueTask<IReadOnlyList<WorkflowBackgroundResult>> ListBackgroundResultsAsync(string tenantId, Guid instanceId,
        CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<WorkflowBackgroundResult>>([]);
    ValueTask ConfirmBackgroundResultAsync(ConfirmWorkflowBackgroundResult command,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    ValueTask<bool> IsBackgroundResolutionTaskAsync(string tenantId,Guid instanceId,Guid nodeId,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    ValueTask<WorkflowWorkItem> UpdateTaskQueueStateAsync(
        UpdateWorkflowTaskQueueStateCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<BulkWorkflowTaskCompletionResult> CompleteWorkItemsAsync(
        BulkCompleteWorkflowTasksCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowTaskSignatureEvidence> RecordTaskSignatureAsync(
        RecordWorkflowTaskSignatureCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowWorkItem> CompleteWorkItemAsync(
        CompleteWorkflowWorkItemCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowCommentActivity> AddCommentAsync(
        AddWorkflowCommentCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowInstanceDetails?> FindForDocumentAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowStageBehavior?> FindStageBehaviorAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowRuntimeSummary>> ListInstancesAsync(
        string tenantId,
        WorkflowInstanceStatus? status = null,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowRuntimeHealth> GetRuntimeHealthAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowInstanceDetails?> FindInstanceAsync(
        string tenantId,
        Guid workflowInstanceId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowInstance> CancelInstanceAsync(
        OperateWorkflowInstanceCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowInstance> TerminateInstanceAsync(
        TerminateWorkflowInstanceCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowInstance> RetryInstanceAsync(
        OperateWorkflowInstanceCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowWorkItem> ReassignWorkItemAsync(
        ReassignWorkflowWorkItemCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowNotificationTemplate>> ListNotificationTemplatesAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowNotificationTemplate> SaveNotificationTemplateAsync(
        SaveWorkflowNotificationTemplateCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowRuntimeProcessingResult> ProcessDueActionsAsync(
        string workerId,
        int take,
        CancellationToken cancellationToken = default);
}

public interface IUnifiedDocumentWorkflowRepository
{
    ValueTask<UnifiedDocumentWorkflowWork?> FindForDocumentAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowDocumentParticipant> SaveParticipantAsync(
        SaveWorkflowParticipantCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowEvidenceRequirement> CreateEvidenceRequirementAsync(
        CreateWorkflowEvidenceRequirementCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowEvidenceRequirement> TransitionEvidenceAsync(
        TransitionWorkflowEvidenceCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowEvidenceRequirement> LinkEvidenceFileAsync(
        LinkWorkflowEvidenceFileCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowEvidenceRequirement> RecordEvidenceProcessingAsync(
        RecordWorkflowEvidenceProcessingCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowEvidenceProcessingLease>> ClaimEvidenceProcessingAsync(
        string workerId,
        int take,
        TimeSpan lease,
        CancellationToken cancellationToken = default);
    ValueTask<bool> RenewEvidenceProcessingLeaseAsync(
        Guid evidenceProcessingJobId,
        string tenantId,
        string workerId,
        int attempt,
        TimeSpan lease,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowEvidenceRequirement> ReviewEvidenceFileAsync(
        ReviewWorkflowEvidenceFileCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<CreatedWorkflowExternalRequest> CreateExternalRequestAsync(
        CreateWorkflowExternalRequestCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowExternalRequestPublicView?> FindExternalRequestAsync(
        string capabilityToken,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowExternalRequestPublicView?> VerifyExternalRequestRecipientAsync(string capabilityToken, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<WorkflowExternalRequestPublicView?>(null);
    ValueTask<WorkflowExternalRequestPublicView?> MarkExternalRequestViewedAsync(
        string capabilityToken,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowExternalEvidenceUploadContext?> FindExternalEvidenceUploadContextAsync(
        string capabilityToken,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowExternalEvidenceUploadContext?> FindConfiguredExternalEvidenceUploadContextAsync(
        string capabilityToken, Guid requirementId, CancellationToken cancellationToken = default)
        => ValueTask.FromResult<WorkflowExternalEvidenceUploadContext?>(null);
    ValueTask<WorkflowExternalRequestPublicView?> CompleteExternalRequestAsync(
        CompleteWorkflowExternalRequestCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowExternalRequest> RevokeExternalRequestAsync(
        RevokeWorkflowExternalRequestCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowExternalRequestProcessingResult> ProcessExternalRequestsAsync(
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowCommunicationProcessingResult> ProcessCommunicationDeliveriesAsync(
        string workerId,
        string publicBaseUrl,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowSearchProjectionProcessingResult> ProcessProjectionEventsAsync(
        string workerId,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentWorkflowProjection?> RebuildProjectionAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowSearchProjectionHealth> GetProjectionHealthAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowAutomationHealth> GetAutomationHealthAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowPilotMetrics> GetPilotMetricsAsync(
        string tenantId,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowAutomationJobSummary>> ListAutomationJobsAsync(
        string tenantId,
        bool attentionOnly,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowAutomationRepairResult?> RepairAutomationJobAsync(
        RepairWorkflowAutomationJobCommand command,
        CancellationToken cancellationToken = default);
}
