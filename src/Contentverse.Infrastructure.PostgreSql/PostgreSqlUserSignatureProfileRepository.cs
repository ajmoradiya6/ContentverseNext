using Contentverse.Modules.Repository;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlUserSignatureProfileRepository(NpgsqlDataSource dataSource)
    : IUserSignatureProfileRepository
{
    public async ValueTask<UserSignatureProfile?> FindAsync(
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(ProfileSql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadProfile(reader) : null;
    }

    public async ValueTask<SignatureProfileStorageLocator?> FindAssetAsync(
        string tenantId,
        Guid userId,
        UserSignatureAssetKind kind,
        CancellationToken cancellationToken = default)
    {
        var objectColumn = kind == UserSignatureAssetKind.Signature
            ? "signature_object_id"
            : "initials_object_id";
        await using var command = dataSource.CreateCommand($"""
            SELECT o.object_id, o.tenant_id, o.storage_id, o.object_key,
                   o.encryption_key_id, p.{(kind == UserSignatureAssetKind.Signature ? "signature_media_type" : "initials_media_type")},
                   o.plaintext_size_bytes, o.plaintext_sha256
            FROM user_signature_profiles p
            JOIN storage_objects o
              ON o.tenant_id = p.tenant_id AND o.object_id = p.{objectColumn}
            WHERE p.tenant_id = @tenant AND p.user_id = @user
              AND o.status = 'Available'
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadLocator(reader) : null;
    }

    public async ValueTask<UserSignatureProfileChange> SaveAssetAsync(
        SaveUserSignatureAssetCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockProfileAsync(connection, transaction, value.TenantId, value.UserId, cancellationToken);
        ValidateRowVersion(current?.Profile.RowVersion, value.ExpectedRowVersion);

        await EnsureStorageLocationAsync(connection, transaction, value, cancellationToken);
        await InsertStorageObjectAsync(connection, transaction, value, cancellationToken);

        var isSignature = value.Kind == UserSignatureAssetKind.Signature;
        var objectColumn = isSignature ? "signature_object_id" : "initials_object_id";
        var mediaColumn = isSignature ? "signature_media_type" : "initials_media_type";
        var updatedColumn = isSignature ? "signature_updated_at" : "initials_updated_at";
        await using (var save = new NpgsqlCommand($"""
            INSERT INTO user_signature_profiles (
                tenant_id, user_id, {objectColumn}, {mediaColumn}, {updatedColumn},
                row_version, created_at, updated_at, updated_by)
            VALUES (@tenant, @user, @object, @media, now(), 1, now(), now(), @actor)
            ON CONFLICT (tenant_id, user_id) DO UPDATE SET
                {objectColumn} = EXCLUDED.{objectColumn},
                {mediaColumn} = EXCLUDED.{mediaColumn},
                {updatedColumn} = now(),
                row_version = user_signature_profiles.row_version + 1,
                updated_at = now(), updated_by = EXCLUDED.updated_by
            """, connection, transaction))
        {
            save.Parameters.AddWithValue("tenant", value.TenantId);
            save.Parameters.AddWithValue("user", value.UserId);
            save.Parameters.AddWithValue("object", value.StoredObject.ObjectId);
            save.Parameters.AddWithValue("media", value.MediaType);
            save.Parameters.AddWithValue("actor", value.ActorUserId);
            await save.ExecuteNonQueryAsync(cancellationToken);
        }

        if (current?.Asset(value.Kind) is { } replaced)
            await MarkDeletingAsync(connection, transaction, value.TenantId, replaced.ObjectId, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        var profile = await FindAsync(value.TenantId, value.UserId, cancellationToken)
            ?? throw new InvalidOperationException("Saved signature profile could not be loaded.");
        return new(profile, current?.Asset(value.Kind));
    }

    public async ValueTask<UserSignatureProfileChange> DeleteAssetAsync(
        string tenantId,
        Guid userId,
        UserSignatureAssetKind kind,
        string actorUserId,
        long expectedRowVersion,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockProfileAsync(connection, transaction, tenantId, userId, cancellationToken)
            ?? throw new KeyNotFoundException("The signature profile was not found.");
        ValidateRowVersion(current.Profile.RowVersion, expectedRowVersion);
        var removed = current.Asset(kind)
            ?? throw new KeyNotFoundException($"The {kind.ToString().ToLowerInvariant()} profile was not found.");
        var isSignature = kind == UserSignatureAssetKind.Signature;
        var objectColumn = isSignature ? "signature_object_id" : "initials_object_id";
        var mediaColumn = isSignature ? "signature_media_type" : "initials_media_type";
        var updatedColumn = isSignature ? "signature_updated_at" : "initials_updated_at";
        await using (var update = new NpgsqlCommand($"""
            UPDATE user_signature_profiles SET
                {objectColumn} = NULL, {mediaColumn} = NULL, {updatedColumn} = NULL,
                row_version = row_version + 1, updated_at = now(), updated_by = @actor
            WHERE tenant_id = @tenant AND user_id = @user
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant", tenantId);
            update.Parameters.AddWithValue("user", userId);
            update.Parameters.AddWithValue("actor", actorUserId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await MarkDeletingAsync(connection, transaction, tenantId, removed.ObjectId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var profile = await FindAsync(tenantId, userId, cancellationToken)
            ?? throw new InvalidOperationException("Updated signature profile could not be loaded.");
        return new(profile, removed);
    }

    public async ValueTask MarkObjectDeletedAsync(
        string tenantId,
        Guid objectId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE storage_objects SET status = 'Deleted', deleted_at = now()
            WHERE tenant_id = @tenant AND object_id = @object AND status = 'Deleting'
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("object", objectId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<LockedProfile?> LockProfileAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(ProfileSql + " FOR UPDATE OF p", connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new(ReadProfile(reader),
            reader.IsDBNull(16) ? null : ReadLocator(reader, 16),
            reader.IsDBNull(24) ? null : ReadLocator(reader, 24));
    }

    private static void ValidateRowVersion(long? current, long? expected)
    {
        if (current is null && expected is null) return;
        if (current != expected)
            throw new UserSignatureProfileConcurrencyException(
                "Your signature profile changed after it was loaded. Refresh and try again.");
    }

    private static async ValueTask EnsureStorageLocationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SaveUserSignatureAssetCommand value,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO storage_locations (tenant_id, storage_id, display_name, provider_type)
            VALUES (@tenant, @storage, @display, @provider)
            ON CONFLICT (tenant_id, storage_id) DO UPDATE
            SET display_name = EXCLUDED.display_name, provider_type = EXCLUDED.provider_type,
                status = 'Active', updated_at = now()
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("storage", value.StoredObject.StorageId);
        command.Parameters.AddWithValue("display", value.StorageDisplayName);
        command.Parameters.AddWithValue("provider", value.StorageProviderType);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertStorageObjectAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SaveUserSignatureAssetCommand value,
        CancellationToken cancellationToken)
    {
        var stored = value.StoredObject;
        await using var command = new NpgsqlCommand("""
            INSERT INTO storage_objects (
                object_id, tenant_id, storage_id, object_key, plaintext_size_bytes,
                ciphertext_size_bytes, plaintext_sha256, encryption_algorithm,
                encryption_key_id, encryption_chunk_size, status, created_at)
            VALUES (@object, @tenant, @storage, @key, @plain, @cipher, @sha,
                    @algorithm, @key_id, @chunk, 'Available', now())
            """, connection, transaction);
        command.Parameters.AddWithValue("object", stored.ObjectId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("storage", stored.StorageId);
        command.Parameters.AddWithValue("key", stored.ObjectKey);
        command.Parameters.AddWithValue("plain", stored.PlaintextSizeBytes);
        command.Parameters.AddWithValue("cipher", stored.CiphertextSizeBytes);
        command.Parameters.AddWithValue("sha", stored.PlaintextSha256);
        command.Parameters.AddWithValue("algorithm", stored.EncryptionAlgorithm);
        command.Parameters.AddWithValue("key_id", stored.EncryptionKeyId);
        command.Parameters.AddWithValue("chunk", stored.EncryptionChunkSize);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask MarkDeletingAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid objectId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE storage_objects SET status = 'Deleting'
            WHERE tenant_id = @tenant AND object_id = @object AND status = 'Available'
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("object", objectId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static UserSignatureProfile ReadProfile(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.IsDBNull(1) ? null : new(UserSignatureAssetKind.Signature, reader.GetString(2), reader.GetInt64(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)),
        reader.IsDBNull(6) ? null : new(UserSignatureAssetKind.Initials, reader.GetString(7), reader.GetInt64(8), reader.GetString(9), reader.GetFieldValue<DateTimeOffset>(10)),
        reader.GetInt64(11), reader.GetFieldValue<DateTimeOffset>(12));

    private static SignatureProfileStorageLocator ReadLocator(NpgsqlDataReader reader, int offset = 0) => new(
        reader.GetGuid(offset), reader.GetString(offset + 1), reader.GetString(offset + 2),
        reader.GetString(offset + 3), reader.GetString(offset + 4), reader.GetString(offset + 5),
        reader.GetInt64(offset + 6), reader.GetString(offset + 7));

    private const string ProfileSql = """
        SELECT p.user_id,
               p.signature_object_id, p.signature_media_type,
               so.plaintext_size_bytes, so.plaintext_sha256, p.signature_updated_at,
               p.initials_object_id, p.initials_media_type,
               io.plaintext_size_bytes, io.plaintext_sha256, p.initials_updated_at,
               p.row_version, p.updated_at,
               p.created_at, p.updated_by, p.tenant_id,
               so.object_id, so.tenant_id, so.storage_id, so.object_key,
               so.encryption_key_id, p.signature_media_type,
               so.plaintext_size_bytes, so.plaintext_sha256,
               io.object_id, io.tenant_id, io.storage_id, io.object_key,
               io.encryption_key_id, p.initials_media_type,
               io.plaintext_size_bytes, io.plaintext_sha256
        FROM user_signature_profiles p
        LEFT JOIN storage_objects so
          ON so.tenant_id = p.tenant_id AND so.object_id = p.signature_object_id
        LEFT JOIN storage_objects io
          ON io.tenant_id = p.tenant_id AND io.object_id = p.initials_object_id
        WHERE p.tenant_id = @tenant AND p.user_id = @user
        """;

    private sealed record LockedProfile(
        UserSignatureProfile Profile,
        SignatureProfileStorageLocator? Signature,
        SignatureProfileStorageLocator? Initials)
    {
        public SignatureProfileStorageLocator? Asset(UserSignatureAssetKind kind) =>
            kind == UserSignatureAssetKind.Signature ? Signature : Initials;
    }
}
