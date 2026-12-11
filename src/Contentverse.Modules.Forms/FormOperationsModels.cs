namespace Contentverse.Modules.Forms;

public sealed record FormSubmissionOperationsSummary(
    Guid SubmissionId,
    Guid FormId,
    string FormName,
    int FormVersionNumber,
    FormSubmissionStatus Status,
    string SubmissionReference,
    string? VerifiedEmail,
    int UploadCount,
    long UploadBytes,
    int FinalizationAttempts,
    string? FinalizationErrorCode,
    Guid? DocumentId,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset UpdatedAt,
    long RowVersion);

public sealed record FormSubmissionOperation(
    Guid OperationId,
    string OperationType,
    string PreviousStatus,
    string ResultingStatus,
    string? Note,
    string PerformedBy,
    DateTimeOffset OccurredAt);

public sealed record FormSubmissionTimelineItem(
    string EventType,
    string Title,
    string? Detail,
    string? Actor,
    DateTimeOffset OccurredAt);

public sealed record FormSubmissionOperationsDetail(
    FormSubmissionOperationsSummary Submission,
    Guid PublicationId,
    Guid FormVersionId,
    Guid? DocumentVersionId,
    Guid? DestinationFolderId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? StagingCleanedAt,
    IReadOnlyList<FormSubmissionUpload> Uploads,
    IReadOnlyList<FormSubmissionTimelineItem> Timeline);

public sealed record FormProcessingJob(
    string JobType,
    Guid JobId,
    Guid FormId,
    string FormName,
    string Status,
    string Stage,
    int Attempt,
    string? ErrorCode,
    DateTimeOffset UpdatedAt);

public sealed record FormProcessingHealth(
    int Submitted,
    int Processing,
    int NeedsAttention,
    int QuarantinedUploads,
    DateTimeOffset? OldestPendingAt);

public sealed record FormProcessingSnapshot(
    FormProcessingHealth Health,
    IReadOnlyList<FormProcessingJob> Jobs);

public interface IFormOperationsRepository
{
    ValueTask<IReadOnlyList<FormSubmissionOperationsSummary>> ListSubmissionsAsync(
        string tenantId, Guid? formId, FormSubmissionStatus? status, string? search,
        int limit, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionOperationsDetail?> FindSubmissionAsync(
        string tenantId, Guid submissionId, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionOperationsDetail> RetryAsync(
        string tenantId, Guid submissionId, long expectedRowVersion, string? note,
        string performedBy, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionOperationsDetail> ResolveCommittedAsync(
        string tenantId, Guid submissionId, long expectedRowVersion, string? note,
        string performedBy, CancellationToken cancellationToken = default);
    ValueTask<FormProcessingSnapshot> GetProcessingSnapshotAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default);
}
