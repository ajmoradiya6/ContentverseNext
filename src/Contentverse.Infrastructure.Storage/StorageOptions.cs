namespace Contentverse.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "Filesystem";
    public string StorageId { get; set; } = "primary";
    public string DisplayName { get; set; } = "Primary encrypted storage";
    public string RootPath { get; set; } = "../../data/objects";
    public int EncryptionChunkSizeBytes { get; set; } = 4 * 1024 * 1024;
    public string CurrentKeyId { get; set; } = string.Empty;
    public Dictionary<string, string> EncryptionKeys { get; set; } = new(StringComparer.Ordinal);
}

public sealed record ObjectEncryptionKey(string KeyId, byte[] KeyBytes);

public interface IObjectEncryptionKeyProvider
{
    ValueTask<ObjectEncryptionKey> GetCurrentAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<ObjectEncryptionKey> GetByIdAsync(string tenantId, string keyId, CancellationToken cancellationToken = default);
}

public sealed class ConfigurationObjectEncryptionKeyProvider(StorageOptions options) : IObjectEncryptionKeyProvider
{
    public ValueTask<ObjectEncryptionKey> GetCurrentAsync(string tenantId, CancellationToken cancellationToken = default)
        => GetByIdAsync(tenantId, options.CurrentKeyId, cancellationToken);

    public ValueTask<ObjectEncryptionKey> GetByIdAsync(string tenantId, string keyId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(tenantId)) throw new InvalidOperationException("Tenant context is required for object encryption.");
        if (string.IsNullOrWhiteSpace(keyId) || !options.EncryptionKeys.TryGetValue(keyId, out var encoded))
            throw new InvalidOperationException($"Object encryption key '{keyId}' is not configured.");

        byte[] masterKey;
        try { masterKey = Convert.FromBase64String(encoded); }
        catch (FormatException exception) { throw new InvalidOperationException($"Object encryption key '{keyId}' is not valid Base64.", exception); }
        if (masterKey.Length != 32) throw new InvalidOperationException($"Object encryption key '{keyId}' must contain exactly 32 bytes.");

        using var hmac = new System.Security.Cryptography.HMACSHA256(masterKey);
        var tenantKey = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"contentverse-object-key\n{tenantId}"));
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(masterKey);
        return ValueTask.FromResult(new ObjectEncryptionKey(keyId, tenantKey));
    }
}
