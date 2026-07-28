using System.Security.Cryptography;
using Contentverse.Modules.Repository;

namespace Contentverse.Infrastructure.Storage;

public sealed class EncryptedFilesystemObjectStore(StorageOptions options, IObjectEncryptionKeyProvider keyProvider) : IEncryptedObjectStore
{
    private readonly string rootPath = Path.GetFullPath(options.RootPath);
    public string StorageId => options.StorageId;
    public string ProviderType => "Filesystem";
    public string DisplayName => options.DisplayName;

    public async ValueTask<StoredObjectDescriptor> PutAsync(string tenantId, string objectKey, Stream plaintext, CancellationToken cancellationToken = default)
    {
        var path = ResolvePath(objectKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        var key = await keyProvider.GetCurrentAsync(tenantId, cancellationToken);
        try
        {
            EncryptionWriteResult result;
            await using (var target = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                result = await ChunkedAesGcmCodec.EncryptAsync(plaintext, target, key.KeyBytes, tenantId, objectKey, options.EncryptionChunkSizeBytes, cancellationToken);
                target.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: false);
            return new StoredObjectDescriptor(
                ExtractObjectId(objectKey), StorageId, objectKey, result.PlaintextLength, result.CiphertextLength,
                result.PlaintextSha256, "AES-256-GCM-CHUNKED", key.KeyId, result.ChunkSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key.KeyBytes);
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public async ValueTask CopyToAsync(string tenantId, ArtifactStorageLocator artifact, Stream destination, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(artifact.StorageId, StorageId, StringComparison.Ordinal)) throw new InvalidOperationException("Artifact belongs to a different storage location.");
        var key = await keyProvider.GetByIdAsync(tenantId, artifact.EncryptionKeyId, cancellationToken);
        try
        {
            await using var source = new FileStream(ResolvePath(artifact.ObjectKey), FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var result = await ChunkedAesGcmCodec.DecryptAsync(source, destination, key.KeyBytes, tenantId, artifact.ObjectKey, cancellationToken);
            if (result.Length != artifact.PlaintextSizeBytes || !string.Equals(result.Sha256, artifact.PlaintextSha256, StringComparison.Ordinal))
                throw new InvalidDataException("Decrypted object does not match its database integrity metadata.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key.KeyBytes);
        }
    }

    public ValueTask DeleteAsync(string tenantId, string objectKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ResolvePath(objectKey);
        if (File.Exists(path)) File.Delete(path);
        return ValueTask.CompletedTask;
    }

    private string ResolvePath(string objectKey)
    {
        if (string.IsNullOrWhiteSpace(objectKey) || Path.IsPathRooted(objectKey) || objectKey.Contains('\\') || objectKey.Split('/').Any(x => x is "" or "." or ".."))
            throw new ArgumentException("Object key is invalid.", nameof(objectKey));
        var resolved = Path.GetFullPath(Path.Combine(rootPath, objectKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!resolved.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Object key escapes the storage root.", nameof(objectKey));
        return resolved;
    }

    private static Guid ExtractObjectId(string objectKey)
    {
        var value = Path.GetFileNameWithoutExtension(objectKey);
        return Guid.TryParseExact(value, "N", out var objectId) ? objectId : throw new ArgumentException("Object key does not contain a valid object ID.", nameof(objectKey));
    }
}
