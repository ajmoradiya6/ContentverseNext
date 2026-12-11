namespace Contentverse.Modules.Capture;

public sealed record CaptureResumableUpload(
    Guid UploadId,
    string TenantId,
    Guid SessionId,
    int Ordinal,
    string FileName,
    string MediaType,
    long TotalBytes,
    long ReceivedBytes,
    string Status,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CaptureUploadChunk(
    Guid UploadId,
    int ChunkOrdinal,
    long ByteOffset,
    int LengthBytes,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    long CiphertextSizeBytes,
    string PlaintextSha256);

public sealed record AppendCaptureUploadChunkCommand(
    Guid UploadId,
    string TenantId,
    long ByteOffset,
    int LengthBytes,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    long CiphertextSizeBytes,
    string PlaintextSha256);

public sealed record CaptureUploadChunkAppendResult(CaptureResumableUpload Upload, bool AlreadyExisted);

public interface ICaptureResumableUploadRepository
{
    ValueTask<CaptureResumableUpload> BeginAsync(CaptureResumableUpload upload, CancellationToken cancellationToken = default);
    ValueTask<CaptureResumableUpload?> FindAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask<CaptureUploadChunkAppendResult> AppendChunkAsync(AppendCaptureUploadChunkCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureUploadChunk>> ListChunksAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask<bool> TryBeginCompletionAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask ResetCompletionAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
    ValueTask CompleteAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default);
}
