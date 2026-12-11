using System.Security.Cryptography;
using System.Text;

namespace Contentverse.Modules.Workflows;

public enum WorkflowParticipantType { Person, Organization }
public enum WorkflowCommunicationChannel { Email, Sms, None }
public enum WorkflowParticipantVerificationStatus { Unverified, Pending, Verified, Failed, Expired }
public enum WorkflowParticipantConsentStatus { Unknown, Granted, Denied, Withdrawn, NotRequired }
public enum WorkflowParticipantSource
{
    DocumentField,
    FormSubmission,
    PortalIdentity,
    EmailIngestion,
    Api,
    Integration,
    Employee
}

public enum WorkflowEvidenceState
{
    NotRequired,
    Required,
    Requested,
    Waiting,
    Received,
    AutomatedChecks,
    NeedsReview,
    Accepted,
    Rejected,
    CorrectionRequested,
    Waived,
    Superseded
}

public enum WorkflowEvidenceArrivalChannel
{
    Repository,
    ExternalRequest,
    Form,
    Email,
    Scanner,
    Api,
    Integration
}

public enum WorkflowExternalRequestKind { Information, Evidence, Correction, Signature }
public enum WorkflowExternalRequestState
{
    Pending,
    Queued,
    Delivered,
    Viewed,
    PartiallyCompleted,
    Completed,
    Expired,
    Revoked,
    DeliveryFailed,
    NoResponse,
    NeedsResolution
}

public enum WorkflowCommunicationDeliveryState
{
    Queued,
    Sending,
    Delivered,
    Failed,
    DeadLettered,
    Suppressed
}

public sealed record DocumentWorkflowProjection(
    Guid DocumentId,
    Guid RoomId,
    Guid? WorkflowInstanceId,
    Guid? WorkflowId,
    int? WorkflowVersionNumber,
    string? WorkflowStatus,
    string? WorkflowStageKey,
    string? WorkflowStageName,
    string? OwnerUserId,
    string? CurrentAssignee,
    DateTimeOffset? DueAt,
    string? SlaState,
    int EvidenceTotal,
    int EvidenceAccepted,
    int MissingEvidenceCount,
    string? ExternalResponseStatus,
    DateTimeOffset? LastExternalContactAt,
    DateTimeOffset? WorkflowStartedAt,
    DateTimeOffset? WorkflowCompletedAt,
    long ProjectionVersion,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowParticipantContactPoint(
    Guid ContactPointId,
    WorkflowCommunicationChannel Channel,
    string Label,
    string NormalizedValue,
    bool IsPrimary,
    WorkflowParticipantVerificationStatus VerificationStatus,
    DateTimeOffset? VerifiedAt,
    bool IsActive,
    long RowVersion);

public sealed record WorkflowDocumentParticipant(
    Guid ParticipantId,
    Guid DocumentId,
    Guid? WorkflowInstanceId,
    string RoleCode,
    string RoleName,
    WorkflowParticipantType ParticipantType,
    string DisplayName,
    string? OrganizationName,
    WorkflowCommunicationChannel PreferredChannel,
    string? LanguageCode,
    string? TimeZoneId,
    WorkflowParticipantVerificationStatus VerificationStatus,
    WorkflowParticipantConsentStatus ConsentStatus,
    IReadOnlyDictionary<string, string> CommunicationRestrictions,
    WorkflowParticipantSource Source,
    string? SourceReference,
    bool IsActive,
    long RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<WorkflowParticipantContactPoint> ContactPoints);

public sealed record WorkflowEvidenceFile(
    Guid EvidenceFileId,
    Guid EvidenceRequirementId,
    Guid DocumentId,
    Guid ContentItemId,
    Guid ItemVersionId,
    Guid? SuppliedByParticipantId,
    WorkflowEvidenceArrivalChannel ArrivalChannel,
    string PlaintextSha256,
    string MalwareScanState,
    IReadOnlyDictionary<string, string> ProcessingResults,
    string ReviewState,
    string? ReviewReason,
    string? ReviewedBy,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset CreatedAt);

public sealed record WorkflowEvidenceRequirement(
    Guid EvidenceRequirementId,
    Guid DocumentId,
    Guid? WorkflowInstanceId,
    Guid? DefinitionNodeId,
    string RequirementCode,
    string Label,
    string? ResponsibleRoleCode,
    Guid? ResponsibleParticipantId,
    string RequirementRuleJson,
    int MinimumFileCount,
    int MaximumFileCount,
    IReadOnlyList<string> AcceptedMediaTypes,
    long? MaximumFileSizeBytes,
    string DestinationJson,
    string VerificationPolicyJson,
    string ReminderPolicyJson,
    string CorrectionPolicyJson,
    WorkflowEvidenceState State,
    DateTimeOffset? DueAt,
    string? DecisionReason,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    long RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<WorkflowEvidenceFile> Files);

public sealed record LinkWorkflowEvidenceFileCommand(
    string TenantId,
    Guid DocumentId,
    Guid EvidenceRequirementId,
    Guid ContentItemId,
    Guid ItemVersionId,
    Guid? SuppliedByParticipantId,
    WorkflowEvidenceArrivalChannel ArrivalChannel,
    long ExpectedRequirementRowVersion,
    string ChangedBy,
    Guid? NodeId = null);

public enum WorkflowEvidenceMalwareScanState
{
    Pending,
    Passed,
    Failed,
    Unavailable
}

public enum WorkflowEvidenceReviewState
{
    Pending,
    Accepted,
    Rejected,
    Superseded
}

public sealed record RecordWorkflowEvidenceProcessingCommand(
    string TenantId,
    Guid DocumentId,
    Guid EvidenceRequirementId,
    Guid EvidenceFileId,
    WorkflowEvidenceMalwareScanState MalwareScanState,
    IReadOnlyDictionary<string, string> ProcessingResults,
    IReadOnlyDictionary<string, string> ProposedFields,
    long ExpectedRequirementRowVersion,
    string ChangedBy,
    Guid? NodeId = null,
    string? LeaseOwner = null,
    int? LeaseAttempt = null);

public sealed record WorkflowEvidenceProcessingLease(
    Guid EvidenceProcessingJobId,
    string TenantId,
    Guid DocumentId,
    Guid EvidenceRequirementId,
    Guid EvidenceFileId,
    Guid ArtifactId,
    string FileName,
    string MediaType,
    long SizeBytes,
    string PlaintextSha256,
    int Attempt,
    int MaximumAttempts,
    long EvidenceRowVersion);

public sealed record WorkflowEvidenceAnalysisResult(
    bool Available,
    bool RequiresReview,
    IReadOnlyDictionary<string, string> Results,
    IReadOnlyDictionary<string, string> ProposedFields);

public interface IWorkflowEvidenceAnalyzer
{
    ValueTask<WorkflowEvidenceAnalysisResult> AnalyzeAsync(
        WorkflowEvidenceProcessingLease evidence,
        Stream content,
        CancellationToken cancellationToken = default);
}

public sealed record WorkflowIntegrationJobLease(
    Guid WorkflowIntegrationJobId,
    string TenantId,
    Guid DocumentId,
    Guid WorkflowInstanceId,
    Guid NodeId,
    Guid ConnectionId,
    long ConnectionVersion,
    string JobKind,
    string OperationKey,
    string RequestJson,
    int Attempt,
    int MaximumAttempts,
    DateTimeOffset LeaseExpiresAt,
    int IterationNumber = 0);

public sealed record WorkflowIntegrationCallbackRegistration(
    string CapabilityToken,
    DateTimeOffset ExpiresAt);

public interface IWorkflowIntegrationJobQueue
{
    ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimAsync(
        string workerId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimForTenantAsync(
        string tenantId, string workerId, string actorUserId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimForTenantProviderAsync(
        string tenantId, string providerCode, string workerId, string actorUserId,
        int take, TimeSpan lease, CancellationToken cancellationToken = default);
    ValueTask CompleteAsync(string tenantId, Guid jobId, string workerId, int expectedAttempt, bool succeeded,
        string? responseJson, string? errorCode, string? errorMessage,
        CancellationToken cancellationToken = default);
    ValueTask CompleteForTenantAsync(string tenantId, Guid jobId, string workerId,
        string actorUserId, int expectedAttempt, bool succeeded, string? responseJson, string? errorCode, string? errorMessage,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowIntegrationCallbackRegistration> AwaitCallbackAsync(
        string tenantId, Guid jobId, string workerId, int expectedAttempt, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);
    ValueTask<WorkflowIntegrationCallbackRegistration> AwaitCallbackForTenantAsync(
        string tenantId, Guid jobId, string workerId, string actorUserId, int expectedAttempt, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default);
    ValueTask<bool> CompleteCallbackAsync(
        string capabilityToken, bool succeeded, string? responseJson,
        string? errorCode, string? errorMessage,
        CancellationToken cancellationToken = default);
}

public sealed record WorkflowGenerationJobLease(
    Guid WorkflowGenerationJobId,
    string TenantId,
    Guid DocumentId,
    Guid RoomId,
    string DocumentName,
    Guid TemplateId,
    string OutputName,
    string DefinitionJson,
    string DefinitionHash,
    string AnswersJson,
    Guid? TemplateObjectId,
    string? StorageId,
    string? ObjectKey,
    string? EncryptionKeyId,
    string? TemplateFileName,
    long? TemplateSizeBytes,
    string? TemplateSha256,
    DateTimeOffset CreatedAt,
    int Attempt,
    int MaximumAttempts,
    DateTimeOffset LeaseExpiresAt);

public interface IWorkflowGenerationJobQueue
{
    ValueTask<IReadOnlyList<WorkflowGenerationJobLease>> ClaimAsync(
        string workerId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default);
    ValueTask CompleteAsync(string tenantId, Guid jobId, string workerId, int expectedAttempt, Guid generatedContentItemId,
        Guid generatedItemVersionId,
        CancellationToken cancellationToken = default);
    ValueTask FailAsync(string tenantId, Guid jobId, string workerId, int expectedAttempt, string errorCode,
        CancellationToken cancellationToken = default);
}

public sealed record ReviewWorkflowEvidenceFileCommand(
    string TenantId,
    Guid DocumentId,
    Guid EvidenceRequirementId,
    Guid EvidenceFileId,
    WorkflowEvidenceReviewState ReviewState,
    string Reason,
    long ExpectedRequirementRowVersion,
    string ChangedBy,
    Guid? NodeId = null);

public sealed record WorkflowExternalRequest(
    Guid ExternalRequestId,
    Guid DocumentId,
    Guid WorkflowInstanceId,
    Guid NodeId,
    Guid ParticipantId,
    Guid? EvidenceRequirementId,
    WorkflowExternalRequestKind RequestKind,
    WorkflowCommunicationChannel Channel,
    WorkflowExternalRequestState State,
    string AllowedAction,
    int MaximumReminders,
    int ReminderCount,
    int MaximumCorrectionRounds,
    int CorrectionRound,
    DateTimeOffset? DueAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? NextReminderAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? ViewedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? RevokedAt,
    long RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowCommunicationDelivery(
    Guid CommunicationDeliveryId,
    Guid DocumentId,
    Guid WorkflowInstanceId,
    Guid? ExternalRequestId,
    Guid ParticipantId,
    WorkflowCommunicationChannel Channel,
    string ProviderKey,
    string TemplateKey,
    WorkflowCommunicationDeliveryState State,
    int AttemptCount,
    string? LastErrorCode,
    DateTimeOffset AvailableAt,
    DateTimeOffset? SentAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record WorkflowSupportingFileLink(
    Guid SupportingFileLinkId,
    Guid DocumentId,
    Guid WorkflowInstanceId,
    Guid NodeId,
    Guid ContentItemId,
    Guid ItemVersionId,
    string SourceKind,
    string Destination,
    string Name,
    string MediaType,
    DateTimeOffset CreatedAt);

public sealed record UnifiedDocumentWorkflowWork(
    DocumentWorkflowProjection? Projection,
    IReadOnlyList<WorkflowDocumentParticipant> Participants,
    IReadOnlyList<WorkflowEvidenceRequirement> EvidenceRequirements,
    IReadOnlyList<WorkflowExternalRequest> ExternalRequests,
    IReadOnlyList<WorkflowCommunicationDelivery> Communications,
    IReadOnlyList<WorkflowSupportingFileLink> SupportingFiles);

public sealed record WorkflowSearchProjectionProcessingResult(
    int Claimed,
    int Completed,
    int Failed,
    int DeadLettered);

public sealed record WorkflowSearchProjectionHealth(
    int PendingCount,
    int ProcessingCount,
    int FailedCount,
    int DeadLetteredCount,
    int StaleLeaseCount,
    DateTimeOffset? OldestPendingAt,
    DateTimeOffset SampledAt);

public enum WorkflowAutomationJobKind
{
    EvidenceProcessing,
    Integration,
    Generation,
    Signature,
    Communication,
    SearchProjection
}

public sealed record WorkflowAutomationHealth(
    int EvidencePendingCount,
    int EvidenceDeadLetteredCount,
    int IntegrationPendingCount,
    int IntegrationAwaitingCallbackCount,
    int IntegrationExpiredCallbackCount,
    int IntegrationNeedsResolutionCount,
    int InsuranceContractFailureCount,
    int InsuranceActiveAdapterCount,
    int InsuranceAdapterAttentionCount,
    int InsuranceCertificationExpiringCount,
    int InsuranceCertificationExpiredCount,
    int InsuranceConfigurationChangedCount,
    int InsuranceContractOutdatedCount,
    DateTimeOffset? NextInsuranceCertificationExpiryAt,
    int GenerationPendingCount,
    int GenerationNeedsResolutionCount,
    int SignaturePendingCount,
    int SignatureNeedsAttentionCount,
    int CommunicationPendingCount,
    int CommunicationDeadLetteredCount,
    int ProjectionPendingCount,
    int ProjectionDeadLetteredCount,
    int ActiveLeaseCount,
    int StaleLeaseCount,
    DateTimeOffset? OldestPendingAt,
    DateTimeOffset SampledAt);

public sealed record WorkflowPilotMetrics(
    DateTimeOffset WindowFrom,
    DateTimeOffset WindowTo,
    int WorkflowActivationCount,
    double? MedianConfigurationSeconds,
    int WorkflowInstanceCount,
    int CompletedWorkflowCount,
    int CompletedWithoutRepairCount,
    double? CompletionWithoutRepairRate,
    double? AverageManualTouchesPerDocument,
    int ExternalRequestCount,
    int ExternalRequestDeliveredCount,
    int ExternalRequestCompletedCount,
    double? ExternalDeliveryRate,
    double? ExternalCompletionRate,
    int AutomatedReminderCount,
    int EvidenceRequirementWithSubmissionCount,
    int FirstSubmissionCompleteEvidenceCount,
    double? FirstSubmissionEvidenceCompletenessRate,
    int RejectedEvidenceRequirementCount,
    int CorrectedEvidenceRequirementCount,
    double? EvidenceRejectionRate,
    double? EvidenceCorrectionRate,
    double? MedianExternalWaitSeconds,
    double? MedianWorkflowDurationSeconds,
    int SlaMeasuredWorkItemCount,
    int SlaBreachedWorkItemCount,
    double? SlaBreachRate,
    int ProjectionProcessedCount,
    double? MedianProjectionLatencySeconds,
    int ProjectionDeadLetterCount,
    int IntegrationJobCount,
    int IntegrationRetriedCount,
    int IntegrationNeedsResolutionCount,
    double? IntegrationRetryRate,
    double? IntegrationNeedsResolutionRate,
    IReadOnlyList<string> ExternalMeasurementsRequired,
    DateTimeOffset SampledAt);

public sealed record RepairWorkflowAutomationJobCommand(
    string TenantId,
    WorkflowAutomationJobKind JobKind,
    Guid JobId,
    string Reason,
    string ChangedBy);

public sealed record WorkflowAutomationRepairResult(
    WorkflowAutomationJobKind JobKind,
    Guid JobId,
    string Status,
    DateTimeOffset RequeuedAt);

public sealed record WorkflowAutomationJobSummary(
    WorkflowAutomationJobKind JobKind,
    Guid JobId,
    Guid DocumentId,
    Guid? WorkflowInstanceId,
    string Status,
    int AttemptCount,
    int? MaximumAttempts,
    string? LastErrorCode,
    DateTimeOffset AvailableAt,
    DateTimeOffset? LockedAt,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? CallbackExpiresAt,
    DateTimeOffset CreatedAt);

public sealed record SaveWorkflowParticipantCommand(
    Guid? ParticipantId,
    string TenantId,
    Guid DocumentId,
    Guid? WorkflowInstanceId,
    string RoleCode,
    string RoleName,
    WorkflowParticipantType ParticipantType,
    string DisplayName,
    string? OrganizationName,
    WorkflowCommunicationChannel PreferredChannel,
    string? LanguageCode,
    string? TimeZoneId,
    WorkflowParticipantVerificationStatus VerificationStatus,
    WorkflowParticipantConsentStatus ConsentStatus,
    IReadOnlyDictionary<string, string> CommunicationRestrictions,
    WorkflowParticipantSource Source,
    string? SourceReference,
    IReadOnlyList<SaveWorkflowParticipantContactPoint> ContactPoints,
    long? ExpectedRowVersion,
    string ChangedBy,
    Guid? NodeId = null);

public sealed record SaveWorkflowParticipantContactPoint(
    Guid? ContactPointId,
    WorkflowCommunicationChannel Channel,
    string Label,
    string Value,
    bool IsPrimary,
    WorkflowParticipantVerificationStatus VerificationStatus,
    long? ExpectedRowVersion = null);

public sealed record CreateWorkflowEvidenceRequirementCommand(
    string TenantId,
    Guid DocumentId,
    Guid? WorkflowInstanceId,
    Guid? DefinitionNodeId,
    string RequirementCode,
    string Label,
    string? ResponsibleRoleCode,
    Guid? ResponsibleParticipantId,
    string RequirementRuleJson,
    int MinimumFileCount,
    int MaximumFileCount,
    IReadOnlyList<string> AcceptedMediaTypes,
    long? MaximumFileSizeBytes,
    string DestinationJson,
    string VerificationPolicyJson,
    string ReminderPolicyJson,
    string CorrectionPolicyJson,
    DateTimeOffset? DueAt,
    string ChangedBy);

public sealed record TransitionWorkflowEvidenceCommand(
    string TenantId,
    Guid DocumentId,
    Guid EvidenceRequirementId,
    WorkflowEvidenceState State,
    string? Reason,
    long ExpectedRowVersion,
    string ChangedBy,
    Guid? NodeId = null);

public sealed record CreateWorkflowExternalRequestCommand(
    string TenantId,
    Guid DocumentId,
    Guid WorkflowInstanceId,
    Guid NodeId,
    Guid ParticipantId,
    Guid? EvidenceRequirementId,
    WorkflowExternalRequestKind RequestKind,
    WorkflowCommunicationChannel Channel,
    string AllowedAction,
    string RequestPayloadJson,
    int MaximumReminders,
    int MaximumCorrectionRounds,
    DateTimeOffset? DueAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? NextReminderAt,
    string IdempotencyKey,
    string ChangedBy);

public sealed record CreatedWorkflowExternalRequest(
    WorkflowExternalRequest Request,
    string CapabilityToken);

public sealed record WorkflowExternalRequestPublicView(
    Guid ExternalRequestId,
    WorkflowExternalRequestKind RequestKind,
    WorkflowExternalRequestState State,
    string AllowedAction,
    string? EvidenceLabel,
    int CorrectionRound,
    int MaximumCorrectionRounds,
    DateTimeOffset? DueAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<WorkflowExternalInformationField> InformationFields)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Instructions { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorkflowExternalRequestedItem>? RequestedItems { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool VerificationRequired { get; init; }
}

public sealed record WorkflowExternalEvidenceUploadContext(
    string TenantId,
    Guid ExternalRequestId,
    Guid DocumentId,
    Guid RoomId,
    string DocumentName,
    Guid ParticipantId,
    Guid EvidenceRequirementId,
    long EvidenceRowVersion,
    int MinimumFileCount,
    int MaximumFileCount,
    int CurrentFileCount,
    IReadOnlyList<string> AcceptedMediaTypes,
    long? MaximumFileSizeBytes,
    Guid? FolderId);

public sealed record CompleteWorkflowExternalRequestCommand(
    string CapabilityToken,
    string IdempotencyKey,
    IReadOnlyDictionary<string, string?>? Values = null);

public sealed record RevokeWorkflowExternalRequestCommand(
    string TenantId,
    Guid DocumentId,
    Guid ExternalRequestId,
    long ExpectedRowVersion,
    string Reason,
    string ChangedBy);

public sealed record WorkflowExternalRequestProcessingResult(
    int Expired,
    int NoResponse,
    int RemindersQueued,
    int DeliveryFailed);

public sealed record WorkflowCommunicationProcessingResult(
    int Reconciled,
    int Queued,
    int Failed);

public static class WorkflowExternalCapability
{
    public static (string Token, string Hash) Create()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (token, Hash(token));
    }

    public static string Hash(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length is < 40 or > 100)
            throw new UnifiedDocumentWorkflowValidationException("External request capability is invalid.");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    }
}

public interface IWorkflowCapabilityProtector
{
    string Protect(string tenantId, Guid externalRequestId, string capabilityToken);
    string Unprotect(string tenantId, Guid externalRequestId, string protectedCapability);
}

public sealed class UnifiedDocumentWorkflowConcurrencyException(string message)
    : InvalidOperationException(message);
public sealed class UnifiedDocumentWorkflowValidationException(string message)
    : ArgumentException(message);
public sealed class UnifiedDocumentWorkflowNotFoundException(string message)
    : InvalidOperationException(message);
