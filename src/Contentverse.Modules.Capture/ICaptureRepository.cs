using Contentverse.Contracts.Jobs;

namespace Contentverse.Modules.Capture;

public interface ICaptureRepository
{
    ValueTask<IReadOnlyList<CaptureProfile>> ListProfilesAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<CaptureProfile?> FindProfileAsync(string tenantId, Guid profileId, CancellationToken cancellationToken = default);
    ValueTask<CaptureProfile> SaveProfileAsync(SaveCaptureProfileCommand command, CancellationToken cancellationToken = default);
    ValueTask<bool> DeleteProfileAsync(string tenantId, Guid profileId, long expectedRowVersion, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureWatchEnrollment>> ListWatchEnrollmentsAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<CaptureWatchEnrollment> EnrollWatchAsync(Guid watchId, string tenantId, Guid profileId, string tokenHash, string createdBy, CancellationToken cancellationToken = default);
    ValueTask<CaptureWatchEnrollment?> AuthenticateWatchAsync(Guid watchId, string tokenHash, CancellationToken cancellationToken = default);
    ValueTask HeartbeatWatchAsync(Guid watchId, string tenantId, string? error, CancellationToken cancellationToken = default);
    ValueTask<bool> DisableWatchAsync(Guid watchId, string tenantId, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession> CreateSessionAsync(CreateCaptureSessionCommand command, CancellationToken cancellationToken = default);
    ValueTask<CaptureSourceSessionResult> CreateSourceSessionAsync(
        CreateCaptureSessionCommand command, CaptureSourceIdentity source,
        CancellationToken cancellationToken = default);
    ValueTask<CaptureSourceFinalizationResult> FinalizeSourceIdentityAsync(
        string tenantId, Guid sessionId, string fingerprint, string sourceName, string sourceRelativePath,
        CancellationToken cancellationToken = default);
    ValueTask<CaptureSession?> FindSessionAsync(string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureSession>> ListResumableSessionsAsync(
        string tenantId, string initiatedBy, int limit, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureSession>> ListActiveSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureSession>> ListWorkbenchSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureInboxSession>> ListInboxSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession?> HoldSessionForIndexingAsync(
        string tenantId, Guid sessionId, DateTimeOffset retainUntil, string? pagePlanJson = null,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureProcessingProgress>> ListProcessingProgressAsync(
        string tenantId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default);
    ValueTask UpdateProcessingProgressAsync(
        string tenantId, Guid sessionId, string stage, string? currentItem,
        int completedItems, int totalItems, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureSession>> ListReviewSessionsAsync(string tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession?> AuthenticateAgentAsync(Guid sessionId, string agentTokenHash, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession?> RotateAgentTokenAsync(string tenantId, Guid sessionId, string agentTokenHash,
        DateTimeOffset expiresAt, CancellationToken cancellationToken = default);
    ValueTask<bool> FailAgentSessionAsync(string tenantId, Guid sessionId, string failureCode, string failureMessage, CancellationToken cancellationToken = default);
    ValueTask<bool> SetAgentAcquisitionStateAsync(string tenantId, Guid sessionId, bool complete, CancellationToken cancellationToken = default);
    ValueTask<CapturePageCommitResult> CommitPageAsync(CommitCapturePageCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CapturePage>> ListPagesAsync(string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession> QueueSessionAsync(string tenantId, Guid sessionId, int? expectedPageCount, string? pagePlanJson = null, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession?> ClaimSessionAsync(
        string tenantId, Guid sessionId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureDocumentCandidate>> SaveCandidatesAsync(
        string tenantId, Guid sessionId, IReadOnlyList<CaptureCandidateDefinition> candidates,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureDocumentCandidate>> ListCandidatesAsync(string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<CaptureProcessingCheckpoint?> FindProcessingCheckpointAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<CaptureProcessingCheckpoint> SaveProcessingCheckpointAsync(
        SaveCaptureProcessingCheckpointCommand command, CancellationToken cancellationToken = default);
    ValueTask RecordCandidateClassificationAsync(string tenantId, Guid sessionId, int candidateOrdinal,
        Guid documentTypeId, long documentTypeRowVersion, decimal confidence, string resultJson,
        CancellationToken cancellationToken = default);
    ValueTask RecordCandidateClassificationFromJobAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, Guid documentTypeId, long documentTypeRowVersion,
        decimal confidence, string resultJson, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);
    ValueTask<Guid?> FindFinalizedDocumentAsync(string tenantId, Guid sessionId, int candidateOrdinal, CancellationToken cancellationToken = default);
    ValueTask CompleteCandidateAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, Guid documentId,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default);
    ValueTask RecordCandidateExtractionAsync(string tenantId, Guid sessionId, int candidateOrdinal, IReadOnlyDictionary<string, string?> metadata, decimal confidence, string resultJson, CancellationToken cancellationToken = default);
    ValueTask RecordCandidateExtractionFromJobAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, IReadOnlyDictionary<string, string?> metadata,
        decimal confidence, string resultJson, Guid documentTypeId, string documentTypeCode,
        DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);
    ValueTask SaveCandidateMetadataOverridesAsync(string tenantId, Guid sessionId, int candidateOrdinal, IReadOnlyDictionary<string, string?> metadata, CancellationToken cancellationToken = default);
    ValueTask ReleaseSessionAsync(
        string tenantId, Guid sessionId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);
    ValueTask MarkSessionForReviewAsync(
        string tenantId, Guid sessionId, decimal confidence, string reasonCode, string resultJson,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default);
    ValueTask RecordAutomationResultAsync(
        string tenantId, Guid sessionId, decimal confidence, string resultJson,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default);
    ValueTask<CaptureSession> ApproveReviewAsync(string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask CompleteSessionAsync(
        string tenantId, Guid sessionId, Guid documentId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);
    ValueTask FailSessionAsync(
        string tenantId, Guid sessionId, string failureCode, string failureMessage,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default);
    ValueTask<CaptureOperationsHealth> GetHealthAsync(string tenantId, CancellationToken cancellationToken = default);
}

public interface ICaptureStagingCleanupRepository
{
    ValueTask<CaptureStagingCleanupSweep> ClaimStagingCleanupAsync(
        DateTimeOffset at, TimeSpan completedRetention, TimeSpan failedRetention,
        TimeSpan leaseDuration, int limit, CancellationToken cancellationToken = default);
    ValueTask<bool> CompleteStagingCleanupAsync(
        string tenantId, Guid sessionId, Guid claimId, DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);
    ValueTask<bool> FailStagingCleanupAsync(
        string tenantId, Guid sessionId, Guid claimId, string error,
        CancellationToken cancellationToken = default);
}
