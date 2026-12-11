namespace Contentverse.Modules.Capture;

public sealed record CloudImportConnector(
    Guid ConnectorId, string TenantId, string Name, string ProviderType, string CatalogUri,
    string RootPrefix, string AuthenticationMode, string? AuthenticationHeader,
    string? SecretReference, Guid? DefaultCaptureProfileId, bool IsEnabled,
    DateTimeOffset? LastTestedAt, DateTimeOffset? LastSucceededAt, string? LastError,
    long RowVersion, string CreatedBy, string UpdatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SaveCloudImportConnectorCommand(
    Guid ConnectorId, string TenantId, string Name, string ProviderType, string CatalogUri,
    string RootPrefix, string AuthenticationMode, string? AuthenticationHeader,
    string? SecretReference, Guid? DefaultCaptureProfileId, bool IsEnabled,
    long? ExpectedRowVersion, string UserId);

public sealed record CloudImportWatch(
    Guid WatchId, string TenantId, Guid ConnectorId, string Name, string Prefix,
    Guid CaptureProfileId, int IntervalMinutes, bool IsEnabled, DateTimeOffset NextRunAt,
    DateTimeOffset? LastRunAt, string? LastError, int FailureCount,
    DateTimeOffset? LastSucceededAt, string? ContinuationCursor, DateTimeOffset? LeaseExpiresAt,
    Guid? LastExecutionId, long RowVersion, string CreatedBy, string UpdatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SaveCloudImportWatchCommand(
    Guid WatchId, string TenantId, Guid ConnectorId, string Name, string Prefix,
    Guid CaptureProfileId, int IntervalMinutes, bool IsEnabled, long? ExpectedRowVersion, string UserId);

public interface ICloudImportRepository
{
    ValueTask<IReadOnlyList<CloudImportConnector>> ListConnectorsAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<CloudImportConnector?> FindConnectorAsync(string tenantId, Guid connectorId, CancellationToken cancellationToken = default);
    ValueTask<CloudImportConnector> SaveConnectorAsync(SaveCloudImportConnectorCommand command, CancellationToken cancellationToken = default);
    ValueTask RecordConnectorTestAsync(
        string tenantId, Guid connectorId, bool succeeded, string? error,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CloudImportWatch>> ListWatchesAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<CloudImportWatch?> FindWatchAsync(string tenantId, Guid watchId, CancellationToken cancellationToken = default);
    ValueTask<CloudImportWatch> SaveWatchAsync(SaveCloudImportWatchCommand command, CancellationToken cancellationToken = default);
    ValueTask<CloudImportWatch?> ClaimDueWatchAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    ValueTask CompleteWatchRunAsync(
        string tenantId, Guid watchId, string workerId, Guid executionId, bool succeeded, bool hasMore,
        string? continuationCursor, string? error, DateTimeOffset nextRunAt,
        CancellationToken cancellationToken = default);
    ValueTask<bool> RequestWatchRunAsync(string tenantId, Guid watchId, CancellationToken cancellationToken = default);
}

public static class CloudImportSourceFingerprint
{
    public static string Create(Guid connectorId, string key, long sizeBytes, DateTimeOffset? updatedAt, string? sha256)
    {
        var identity = string.Join('|', "cloud-import:v1", connectorId.ToString("N"),
            key.Trim().Replace('\\', '/'), sizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            updatedAt?.ToUniversalTime().ToString("O") ?? string.Empty, sha256?.Trim().ToLowerInvariant() ?? string.Empty);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(identity)));
    }
}
