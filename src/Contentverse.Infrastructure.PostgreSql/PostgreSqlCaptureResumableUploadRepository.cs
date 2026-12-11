using Contentverse.Modules.Capture;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCaptureResumableUploadRepository(NpgsqlDataSource dataSource)
    : ICaptureResumableUploadRepository
{
    private const string Projection = """
        SELECT upload_id, tenant_id, session_id, ordinal, file_name, media_type, total_bytes,
               received_bytes, status, expires_at, created_at, updated_at
        FROM capture_resumable_uploads
        """;

    public async ValueTask<CaptureResumableUpload> BeginAsync(
        CaptureResumableUpload upload, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO capture_resumable_uploads (
                upload_id, tenant_id, session_id, ordinal, file_name, media_type, total_bytes,
                received_bytes, status, expires_at, created_at, updated_at)
            VALUES (@id, @tenant, @session, @ordinal, @name, @media, @total, 0, 'Open', @expires, now(), now())
            ON CONFLICT (tenant_id, session_id, ordinal) DO NOTHING
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", upload.UploadId);
        command.Parameters.AddWithValue("tenant", upload.TenantId);
        command.Parameters.AddWithValue("session", upload.SessionId);
        command.Parameters.AddWithValue("ordinal", upload.Ordinal);
        command.Parameters.AddWithValue("name", upload.FileName);
        command.Parameters.AddWithValue("media", upload.MediaType);
        command.Parameters.AddWithValue("total", upload.TotalBytes);
        command.Parameters.AddWithValue("expires", upload.ExpiresAt);
        await command.ExecuteNonQueryAsync(cancellationToken);

        var existing = await FindForOrdinalAsync(upload.TenantId, upload.SessionId, upload.Ordinal, cancellationToken)
            ?? throw new CaptureStateException("The resumable upload could not be loaded.");
        if (!string.Equals(existing.FileName, upload.FileName, StringComparison.Ordinal) ||
            !string.Equals(existing.MediaType, upload.MediaType, StringComparison.OrdinalIgnoreCase) ||
            existing.TotalBytes != upload.TotalBytes)
            throw new CaptureConcurrencyException("This page ordinal already has a resumable upload with different file metadata.");
        return existing;
    }

    public async ValueTask<CaptureResumableUpload?> FindAsync(
        string tenantId, Guid uploadId, CancellationToken cancellationToken = default)
    {
        var sql = Projection + " WHERE tenant_id = @tenant AND upload_id = @id";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", uploadId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadUpload(reader) : null;
    }

    public async ValueTask<CaptureUploadChunkAppendResult> AppendChunkAsync(
        AppendCaptureUploadChunkCommand value, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var selectUpload = Projection + " WHERE tenant_id = @tenant AND upload_id = @id FOR UPDATE";
        CaptureResumableUpload upload;
        await using (var command = new NpgsqlCommand(selectUpload, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant", value.TenantId);
            command.Parameters.AddWithValue("id", value.UploadId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new CaptureNotFoundException("Resumable upload was not found.");
            upload = ReadUpload(reader);
        }
        if (upload.Status != "Open" || upload.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new CaptureStateException("Resumable upload is not open.");
        if (value.ByteOffset < upload.ReceivedBytes)
        {
            const string existingSql = """
                SELECT length_bytes, plaintext_sha256 FROM capture_resumable_upload_chunks
                WHERE upload_id = @id AND byte_offset = @offset
                """;
            await using var existingCommand = new NpgsqlCommand(existingSql, connection, transaction);
            existingCommand.Parameters.AddWithValue("id", value.UploadId);
            existingCommand.Parameters.AddWithValue("offset", value.ByteOffset);
            await using var reader = await existingCommand.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken) && reader.GetInt32(0) == value.LengthBytes &&
                reader.GetString(1).Equals(value.PlaintextSha256, StringComparison.OrdinalIgnoreCase))
            {
                await transaction.CommitAsync(cancellationToken);
                return new(upload, true);
            }
            throw new CaptureConcurrencyException($"Upload expects byte offset {upload.ReceivedBytes}.");
        }
        if (value.ByteOffset != upload.ReceivedBytes || value.ByteOffset + value.LengthBytes > upload.TotalBytes)
            throw new CaptureConcurrencyException($"Upload expects byte offset {upload.ReceivedBytes}.");

        const string insertSql = """
            INSERT INTO capture_resumable_upload_chunks (
                upload_id, chunk_ordinal, byte_offset, length_bytes, storage_id, object_key,
                encryption_key_id, ciphertext_size_bytes, plaintext_sha256)
            SELECT @id, COALESCE(max(chunk_ordinal), 0) + 1, @offset, @length, @storage, @key,
                   @encryption, @ciphertext, @sha
            FROM capture_resumable_upload_chunks WHERE upload_id = @id
            """;
        await using (var insert = new NpgsqlCommand(insertSql, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", value.UploadId);
            insert.Parameters.AddWithValue("offset", value.ByteOffset);
            insert.Parameters.AddWithValue("length", value.LengthBytes);
            insert.Parameters.AddWithValue("storage", value.StorageId);
            insert.Parameters.AddWithValue("key", value.ObjectKey);
            insert.Parameters.AddWithValue("encryption", value.EncryptionKeyId);
            insert.Parameters.AddWithValue("ciphertext", value.CiphertextSizeBytes);
            insert.Parameters.AddWithValue("sha", value.PlaintextSha256);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        const string updateSql = """
            UPDATE capture_resumable_uploads SET received_bytes = received_bytes + @length, updated_at = now()
            WHERE tenant_id = @tenant AND upload_id = @id
            """;
        await using (var update = new NpgsqlCommand(updateSql, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("id", value.UploadId);
            update.Parameters.AddWithValue("length", value.LengthBytes);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(upload with { ReceivedBytes = upload.ReceivedBytes + value.LengthBytes, UpdatedAt = DateTimeOffset.UtcNow }, false);
    }

    public async ValueTask<IReadOnlyList<CaptureUploadChunk>> ListChunksAsync(
        string tenantId, Guid uploadId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT c.upload_id, c.chunk_ordinal, c.byte_offset, c.length_bytes, c.storage_id,
                   c.object_key, c.encryption_key_id, c.ciphertext_size_bytes, c.plaintext_sha256
            FROM capture_resumable_upload_chunks c
            JOIN capture_resumable_uploads u ON u.upload_id = c.upload_id
            WHERE u.tenant_id = @tenant AND c.upload_id = @id ORDER BY c.chunk_ordinal
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", uploadId);
        var result = new List<CaptureUploadChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetGuid(0), reader.GetInt32(1), reader.GetInt64(2), reader.GetInt32(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetInt64(7), reader.GetString(8)));
        return result;
    }

    public async ValueTask<bool> TryBeginCompletionAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_resumable_uploads SET status = 'Completing', updated_at = now()
            WHERE tenant_id = @tenant AND upload_id = @id
              AND (status = 'Open' OR (status = 'Completing' AND updated_at < now() - interval '5 minutes'))
              AND received_bytes = total_bytes AND expires_at > now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", uploadId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask CompleteAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_resumable_uploads SET status = 'Completed', updated_at = now()
            WHERE tenant_id = @tenant AND upload_id = @id AND status = 'Completing'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", uploadId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Resumable upload completion state is invalid.");
    }

    public async ValueTask ResetCompletionAsync(string tenantId, Guid uploadId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_resumable_uploads SET status = 'Open', updated_at = now()
            WHERE tenant_id = @tenant AND upload_id = @id AND status = 'Completing'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", uploadId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<CaptureResumableUpload?> FindForOrdinalAsync(
        string tenantId, Guid sessionId, int ordinal, CancellationToken cancellationToken)
    {
        var sql = Projection + " WHERE tenant_id = @tenant AND session_id = @session AND ordinal = @ordinal";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        command.Parameters.AddWithValue("ordinal", ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadUpload(reader) : null;
    }

    private static CaptureResumableUpload ReadUpload(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetInt32(3), reader.GetString(4),
        reader.GetString(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetString(8),
        reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10),
        reader.GetFieldValue<DateTimeOffset>(11));
}
