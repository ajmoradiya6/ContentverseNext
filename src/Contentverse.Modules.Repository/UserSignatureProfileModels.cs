namespace Contentverse.Modules.Repository;

public enum UserSignatureAssetKind
{
    Signature,
    Initials
}

public sealed record UserSignatureAsset(
    UserSignatureAssetKind Kind,
    string MediaType,
    long SizeBytes,
    string Sha256,
    DateTimeOffset UpdatedAt);

public sealed record UserSignatureProfile(
    Guid UserId,
    UserSignatureAsset? Signature,
    UserSignatureAsset? Initials,
    long RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record SignatureProfileStorageLocator(
    Guid ObjectId,
    string TenantId,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    string MediaType,
    long PlaintextSizeBytes,
    string PlaintextSha256);

public sealed record SaveUserSignatureAssetCommand(
    string TenantId,
    Guid UserId,
    UserSignatureAssetKind Kind,
    StoredObjectDescriptor StoredObject,
    string MediaType,
    string ActorUserId,
    long? ExpectedRowVersion,
    string StorageProviderType,
    string StorageDisplayName);

public sealed record UserSignatureProfileChange(
    UserSignatureProfile Profile,
    SignatureProfileStorageLocator? ReplacedObject);

public interface IUserSignatureProfileRepository
{
    ValueTask<UserSignatureProfile?> FindAsync(
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken = default);

    ValueTask<SignatureProfileStorageLocator?> FindAssetAsync(
        string tenantId,
        Guid userId,
        UserSignatureAssetKind kind,
        CancellationToken cancellationToken = default);

    ValueTask<UserSignatureProfileChange> SaveAssetAsync(
        SaveUserSignatureAssetCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<UserSignatureProfileChange> DeleteAssetAsync(
        string tenantId,
        Guid userId,
        UserSignatureAssetKind kind,
        string actorUserId,
        long expectedRowVersion,
        CancellationToken cancellationToken = default);

    ValueTask MarkObjectDeletedAsync(
        string tenantId,
        Guid objectId,
        CancellationToken cancellationToken = default);
}

public sealed class UserSignatureProfileConcurrencyException(string message) : Exception(message);

public static class UserSignatureObjectKey
{
    public static string Create(string tenantId, Guid userId, UserSignatureAssetKind kind, Guid objectId)
    {
        var tenantSegment = string.Concat(tenantId.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')).Trim('-');
        if (string.IsNullOrWhiteSpace(tenantSegment))
            throw new ArgumentException("Tenant ID cannot produce an empty storage key.", nameof(tenantId));
        return $"tenants/{tenantSegment}/users/{userId:N}/signature-profiles/{kind.ToString().ToLowerInvariant()}/{objectId:N}.cvobj";
    }
}
