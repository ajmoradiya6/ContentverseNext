using System.Text.Json;

namespace Contentverse.Modules.Forms;

public enum FormSubmissionStatus { Draft, Submitted, Processing, Completed, NeedsAttention, Expired }
public enum FormUploadStatus { Uploading, Ready, Rejected, Quarantined, Expired }

public sealed record PublicFormBootstrap(
    Guid PublicationId, Guid FormVersionId, string Name, string? Description,
    FormAccessMode AccessMode, JsonElement Definition, DateTimeOffset? AvailableUntil,
    long? SubmissionLimit, string ConfirmationTitle, string ConfirmationMessage,
    bool ReceiptEmailEnabled, bool CaptchaRequired, string? CaptchaProvider,
    string? CaptchaSiteKey, PublicFormBrand? Brand);

public sealed record PublicFormBrand(string OrganizationName, string PrimaryColor,
    string PrimaryForeground, string? SupportText, string? SupportUrl, string? LogoPath);

public sealed record PublicFormPublication(
    Guid PublicationId, string TenantId, Guid FormId, Guid FormVersionId,
    string Name, string? Description, FormAccessMode AccessMode,
    FormPublicationStatus Status, DateTimeOffset? AvailableFrom,
    DateTimeOffset? AvailableUntil, long? SubmissionLimit,
    long SubmissionCount, JsonElement Definition, JsonElement AccessPolicy,
    IReadOnlyList<string> EmbedOrigins);

public sealed record FormSubmissionDraft(
    Guid SubmissionId, Guid PublicationId, Guid FormVersionId,
    FormSubmissionStatus Status, JsonElement Answers, DateTimeOffset ExpiresAt,
    DateTimeOffset UpdatedAt);

public sealed record FormSubmissionUpload(
    Guid UploadId, Guid SubmissionId, string FieldKey, string FileName,
    string MediaType, long DeclaredSizeBytes, long ReceivedSizeBytes,
    string? Sha256, FormUploadStatus Status, DateTimeOffset ExpiresAt);

public sealed record FormVerificationChallenge(
    Guid ChallengeId, string TenantId, Guid PublicationId, string Email,
    string CodeHash, int Attempts, DateTimeOffset ExpiresAt, DateTimeOffset? ConsumedAt);

public sealed record FormUploadChunk(
    Guid ChunkId, Guid UploadId, int Ordinal, long ByteOffset, int LengthBytes,
    string StorageId, string ObjectKey, string EncryptionKeyId,
    long CiphertextSizeBytes, string Sha256);

public sealed record AppendFormUploadChunkCommand(
    string TenantId, Guid SubmissionId, Guid UploadId, Guid ChunkId,
    long ByteOffset, int LengthBytes, string StorageId, string ObjectKey,
    string EncryptionKeyId, long CiphertextSizeBytes, string Sha256);

public sealed record AppendFormUploadChunkResult(FormSubmissionUpload Upload, bool AlreadyExisted);

public sealed record FormUploadScanLease(
    Guid UploadId, string TenantId, Guid SubmissionId, string FileName,
    string MediaType, string StorageId, string ObjectKey, string EncryptionKeyId,
    long SizeBytes, string Sha256, Guid LeaseId, int Attempt);

public sealed record FormExpiredUploadPackage(Guid UploadId, string TenantId, IReadOnlyList<string> ObjectKeys);

public sealed record FormFinalizationUpload(
    Guid UploadId, string FieldKey, string FileName, string MediaType,
    long SizeBytes, string Sha256, string StorageId, string ObjectKey,
    string EncryptionKeyId, DateTimeOffset CreatedAt);

public sealed record FormFinalizationLease(
    Guid SubmissionId, string TenantId, Guid PublicationId, Guid FormId,
    Guid FormVersionId, int FormVersionNumber, string FormName,
    JsonElement Definition, string DefinitionHash, JsonElement Mapping,
    JsonElement Answers, DateTimeOffset SubmittedAt, string? VerifiedEmail,
    bool ReceiptRequested, Guid RoomId, Guid? BaseFolderId,
    Guid DocumentTypeId, long DocumentTypeRowVersion, Guid? WorkflowId,
    int? WorkflowVersion, string? DestinationPattern, int Attempt, Guid LeaseId,
    FormPdfTemplateStorageLocator? PdfTemplate,
    IReadOnlyList<FormFinalizationUpload> Uploads);

public sealed record CompleteFormFinalizationCommand(
    string TenantId, Guid SubmissionId, Guid LeaseId, Guid DocumentId,
    Guid DocumentVersionId, Guid? DestinationFolderId, string ChangedBy);

public sealed record FailFormFinalizationCommand(
    string TenantId, Guid SubmissionId, Guid LeaseId, string ErrorCode,
    DateTimeOffset? RetryAt, bool Terminal, string ChangedBy);

public sealed record FormSubmissionReceipt(
    Guid SubmissionId, FormSubmissionStatus Status, string SubmissionReference,
    Guid? DocumentId, DateTimeOffset? CompletedAt);

public enum FormMalwareScanVerdict { Clean, Infected, Unavailable }
public sealed record FormMalwareScanResult(FormMalwareScanVerdict Verdict, string? Code, string? Detail);

public interface IFormMalwareScanner
{
    ValueTask<FormMalwareScanResult> ScanAsync(FormUploadScanLease upload, Stream content, CancellationToken cancellationToken = default);
}

public sealed class FailClosedFormMalwareScanner(bool developmentAllowClean) : IFormMalwareScanner
{
    public ValueTask<FormMalwareScanResult> ScanAsync(FormUploadScanLease upload, Stream content, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(developmentAllowClean
            ? new FormMalwareScanResult(FormMalwareScanVerdict.Clean, "DevelopmentBypass", "Explicit development-only scanner bypass.")
            : new FormMalwareScanResult(FormMalwareScanVerdict.Unavailable, "ScannerUnavailable", "No approved local malware scanner adapter is registered."));
}

public sealed record FormCaptchaVerification(bool Accepted, string? ErrorCode);
public interface IFormCaptchaVerifier
{
    ValueTask<FormCaptchaVerification> VerifyAsync(string token, string? remoteAddress, CancellationToken cancellationToken = default);
}
public sealed class FailClosedFormCaptchaVerifier : IFormCaptchaVerifier
{
    public ValueTask<FormCaptchaVerification> VerifyAsync(string token, string? remoteAddress, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new FormCaptchaVerification(false, "CaptchaProviderUnavailable"));
}

public sealed record CreateFormSubmissionCommand(
    string TenantId, Guid PublicationId, Guid FormVersionId, string MutationKeyHash,
    string? VerificationCapabilityHash, DateTimeOffset ExpiresAt);

public sealed record CreateFormUploadCommand(
    string TenantId, Guid SubmissionId, string FieldKey, string FileName,
    string MediaType, long SizeBytes, int MaximumFiles);

public sealed record CommitFormUploadCommand(
    string TenantId, Guid SubmissionId, Guid UploadId, Guid ObjectId,
    string StorageId, string ObjectKey, string EncryptionKeyId,
    long SizeBytes, string Sha256, string MediaType);

public enum FormVerificationDeliveryKind { Invitation, VerifiedEmail }

public sealed record CreateFormVerificationChallengeCommand(
    FormVerificationChallenge Challenge, string VerificationCode,
    string FormName, FormVerificationDeliveryKind DeliveryKind);

public sealed record CompleteFormVerificationCommand(
    string TenantId, Guid PublicationId, Guid ChallengeId, string CapabilityHash,
    string? ExpectedEmail, DateTimeOffset CapabilityExpiresAt,
    FormVerificationDeliveryKind DeliveryKind);

public sealed record RecordFormVerificationFailureCommand(
    string TenantId, Guid PublicationId, Guid ChallengeId,
    FormVerificationDeliveryKind DeliveryKind);

public interface IPublicFormRepository
{
    ValueTask<PublicFormPublication?> FindPublicationAsync(string publicationKeyHash, CancellationToken cancellationToken = default);
    ValueTask<bool> TryAcquireRateLimitAsync(string rateKeyHash, int maximumRequests, TimeSpan window, CancellationToken cancellationToken = default);
    ValueTask CreateVerificationChallengeAsync(CreateFormVerificationChallengeCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormVerificationChallenge?> FindVerificationChallengeAsync(string tenantId, Guid publicationId, Guid challengeId, CancellationToken cancellationToken = default);
    ValueTask RecordVerificationFailureAsync(RecordFormVerificationFailureCommand command, CancellationToken cancellationToken = default);
    ValueTask CompleteVerificationAsync(CompleteFormVerificationCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionDraft> CreateSubmissionAsync(CreateFormSubmissionCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionDraft?> FindSubmissionAsync(string tenantId, Guid publicationId, Guid submissionId, string mutationKeyHash, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionDraft> SaveAnswersAsync(string tenantId, Guid publicationId, Guid submissionId, string mutationKeyHash, JsonElement answers, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionUpload> CreateUploadAsync(CreateFormUploadCommand command, CancellationToken cancellationToken = default);
    ValueTask<int> CountUploadsAsync(string tenantId, Guid submissionId, string fieldKey, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionUpload?> FindUploadAsync(string tenantId, Guid submissionId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask<AppendFormUploadChunkResult> AppendUploadChunkAsync(AppendFormUploadChunkCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<FormUploadChunk>> ListUploadChunksAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask DeleteUploadChunksAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<FormUploadScanLease>> ClaimUploadsForScanAsync(int limit, TimeSpan lease, CancellationToken cancellationToken = default);
    ValueTask CompleteUploadScanAsync(string tenantId, Guid uploadId, Guid leaseId, FormMalwareScanResult result, DateTimeOffset? retryAt, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<FormExpiredUploadPackage>> ListExpiredUploadPackagesAsync(int limit, CancellationToken cancellationToken = default);
    ValueTask DeleteExpiredUploadAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask<FormExpiredUploadPackage?> CancelUploadAsync(string tenantId, Guid submissionId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask ExpirePublicFormStateAsync(CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionUpload> CommitUploadAsync(CommitFormUploadCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionDraft> SubmitAsync(string tenantId, Guid publicationId, Guid submissionId, string mutationKeyHash, string idempotencyKey, bool receiptRequested, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<FormFinalizationLease>> ClaimFinalizationsAsync(
        int limit, TimeSpan lease, int maximumAttempts, string workerId,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyDictionary<Guid, long>> ReserveAutoSequencesAsync(string tenantId, Guid documentTypeId, IReadOnlyCollection<Guid> fieldIds, CancellationToken cancellationToken = default);
    ValueTask CompleteFinalizationAsync(CompleteFormFinalizationCommand command, CancellationToken cancellationToken = default);
    ValueTask FailFinalizationAsync(FailFormFinalizationCommand command, CancellationToken cancellationToken = default);
    ValueTask<FormSubmissionReceipt?> FindReceiptAsync(string publicationKeyHash, Guid submissionId, string mutationKeyHash, CancellationToken cancellationToken = default);
}
