using System.Text.Json;
using Contentverse.Modules.Capture;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCaptureManifestRepository(NpgsqlDataSource dataSource) : ICaptureManifestRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string BatchProjection = """
        SELECT b.manifest_batch_id, b.tenant_id, b.external_batch_id, b.schema_version,
               b.room_id, b.document_type_id, b.initiated_by,
               count(i.manifest_item_id)::integer AS document_count,
               COALESCE(sum(i.file_count), 0)::integer AS file_count,
               count(*) FILTER (WHERE i.session_id IS NULL)::integer AS ready_count,
               count(*) FILTER (WHERE s.status IN ('Open','Queued','Processing'))::integer AS active_count,
               count(*) FILTER (WHERE s.status = 'NeedsReview')::integer AS needs_review_count,
               count(*) FILTER (WHERE s.status IN ('Completed','Duplicate'))::integer AS completed_count,
               count(*) FILTER (WHERE s.status IN ('Failed','Expired'))::integer AS failed_count,
               b.created_at, GREATEST(b.updated_at, COALESCE(max(s.updated_at), b.updated_at)) AS effective_updated_at
        FROM capture_manifest_batches b
        LEFT JOIN capture_manifest_items i
          ON i.tenant_id = b.tenant_id AND i.manifest_batch_id = b.manifest_batch_id
        LEFT JOIN capture_sessions s
          ON s.tenant_id = i.tenant_id AND s.session_id = i.session_id
        """;

    public async ValueTask<CaptureManifestBatchCreated> CreateManifestBatchAsync(
        CreateCaptureManifestBatchCommand command, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string insertBatch = """
            INSERT INTO capture_manifest_batches (
                manifest_batch_id, tenant_id, external_batch_id, schema_version, room_id,
                document_type_id, initiated_by)
            VALUES (@id, @tenant, @external, @schema, @room, @type, @user)
            ON CONFLICT (tenant_id, external_batch_id) DO NOTHING
            """;
        await using var batchCommand = new NpgsqlCommand(insertBatch, connection, transaction);
        batchCommand.Parameters.AddWithValue("id", command.ManifestBatchId);
        batchCommand.Parameters.AddWithValue("tenant", command.TenantId);
        batchCommand.Parameters.AddWithValue("external", command.ExternalBatchId);
        batchCommand.Parameters.AddWithValue("schema", command.SchemaVersion);
        batchCommand.Parameters.AddWithValue("room", command.RoomId);
        batchCommand.Parameters.AddWithValue("type", NpgsqlDbType.Uuid,
            command.DocumentTypeId is Guid documentTypeId ? documentTypeId : DBNull.Value);
        batchCommand.Parameters.AddWithValue("user", command.InitiatedBy);
        var inserted = await batchCommand.ExecuteNonQueryAsync(cancellationToken) == 1;
        if (!inserted)
        {
            await transaction.RollbackAsync(cancellationToken);
            var existing = await FindByExternalIdAsync(command.TenantId, command.ExternalBatchId, cancellationToken)
                ?? throw new CaptureStateException("The existing manifest batch could not be loaded.");
            return new(existing, true);
        }

        const string insertItem = """
            INSERT INTO capture_manifest_items (
                manifest_item_id, tenant_id, manifest_batch_id, ordinal, external_document_id,
                document_name, document_type_id, index_fields_json, file_references_json, file_count)
            VALUES (@item, @tenant, @batch, @ordinal, @external, @name, @type,
                    @metadata::jsonb, @files::jsonb, @file_count)
            """;
        foreach (var item in command.Documents)
        {
            await using var itemCommand = new NpgsqlCommand(insertItem, connection, transaction);
            itemCommand.Parameters.AddWithValue("item", Guid.NewGuid());
            itemCommand.Parameters.AddWithValue("tenant", command.TenantId);
            itemCommand.Parameters.AddWithValue("batch", command.ManifestBatchId);
            itemCommand.Parameters.AddWithValue("ordinal", item.Ordinal);
            itemCommand.Parameters.AddWithValue("external", item.ExternalDocumentId);
            itemCommand.Parameters.AddWithValue("name", item.DocumentName);
            itemCommand.Parameters.AddWithValue("type", item.DocumentTypeId);
            itemCommand.Parameters.AddWithValue("metadata", JsonSerializer.Serialize(item.IndexFields, JsonOptions));
            itemCommand.Parameters.AddWithValue("files", JsonSerializer.Serialize(item.FileReferences, JsonOptions));
            itemCommand.Parameters.AddWithValue("file_count", item.FileReferences.Count);
            await itemCommand.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new((await FindManifestBatchAsync(command.TenantId, command.ManifestBatchId, cancellationToken))!, false);
    }

    public async ValueTask<IReadOnlyList<CaptureManifestBatch>> ListManifestBatchesAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        var sql = BatchProjection + "\n" + """
            WHERE b.tenant_id = @tenant
            GROUP BY b.manifest_batch_id
            ORDER BY effective_updated_at DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<CaptureManifestBatch>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadBatch(reader));
        return result;
    }

    public async ValueTask<CaptureManifestBatch?> FindManifestBatchAsync(
        string tenantId, Guid manifestBatchId, CancellationToken cancellationToken = default)
    {
        var sql = BatchProjection + "\n" + """
            WHERE b.tenant_id = @tenant AND b.manifest_batch_id = @id
            GROUP BY b.manifest_batch_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", manifestBatchId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadBatch(reader) : null;
    }

    public async ValueTask<IReadOnlyList<CaptureManifestItem>> ListManifestItemsAsync(
        string tenantId, Guid manifestBatchId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT i.manifest_item_id, i.manifest_batch_id, i.external_document_id, i.ordinal,
                   i.document_name, i.document_type_id, i.file_count, i.session_id, s.document_id,
                   COALESCE(s.status, 'Ready'), s.failure_code, s.failure_message,
                   i.created_at, GREATEST(i.updated_at, COALESCE(s.updated_at, i.updated_at))
            FROM capture_manifest_items i
            LEFT JOIN capture_sessions s ON s.tenant_id = i.tenant_id AND s.session_id = i.session_id
            WHERE i.tenant_id = @tenant AND i.manifest_batch_id = @batch
            ORDER BY i.ordinal
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("batch", manifestBatchId);
        var result = new List<CaptureManifestItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new CaptureManifestItem(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3),
                reader.GetString(4), reader.GetGuid(5), reader.GetInt32(6), NullableGuid(reader, 7),
                NullableGuid(reader, 8), reader.GetString(9), NullableString(reader, 10),
                NullableString(reader, 11), reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetFieldValue<DateTimeOffset>(13)));
        return result;
    }

    public async ValueTask<CaptureManifestItem?> FindManifestItemAsync(
        string tenantId, Guid manifestBatchId, string externalDocumentId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT i.manifest_item_id, i.manifest_batch_id, i.external_document_id, i.ordinal,
                   i.document_name, i.document_type_id, i.file_count, i.session_id, s.document_id,
                   COALESCE(s.status, 'Ready'), s.failure_code, s.failure_message,
                   i.created_at, GREATEST(i.updated_at, COALESCE(s.updated_at, i.updated_at))
            FROM capture_manifest_items i
            LEFT JOIN capture_sessions s ON s.tenant_id = i.tenant_id AND s.session_id = i.session_id
            WHERE i.tenant_id = @tenant AND i.manifest_batch_id = @batch
              AND i.external_document_id = @external
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("batch", manifestBatchId);
        command.Parameters.AddWithValue("external", externalDocumentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new CaptureManifestItem(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3),
            reader.GetString(4), reader.GetGuid(5), reader.GetInt32(6), NullableGuid(reader, 7),
            NullableGuid(reader, 8), reader.GetString(9), NullableString(reader, 10),
            NullableString(reader, 11), reader.GetFieldValue<DateTimeOffset>(12),
            reader.GetFieldValue<DateTimeOffset>(13));
    }

    public async ValueTask<bool> LinkManifestItemAsync(
        string tenantId, Guid manifestBatchId, string externalDocumentId, Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH linked AS (
                UPDATE capture_manifest_items
                SET session_id = @session, updated_at = now()
                WHERE tenant_id = @tenant AND manifest_batch_id = @batch
                  AND external_document_id = @external AND session_id IS NULL
                RETURNING manifest_batch_id
            )
            UPDATE capture_manifest_batches b SET updated_at = now()
            WHERE b.tenant_id = @tenant AND b.manifest_batch_id IN (SELECT manifest_batch_id FROM linked)
            RETURNING b.manifest_batch_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("batch", manifestBatchId);
        command.Parameters.AddWithValue("external", externalDocumentId);
        command.Parameters.AddWithValue("session", sessionId);
        return await command.ExecuteScalarAsync(cancellationToken) is Guid;
    }

    private async ValueTask<CaptureManifestBatch?> FindByExternalIdAsync(
        string tenantId, string externalBatchId, CancellationToken cancellationToken)
    {
        var sql = BatchProjection + "\n" + """
            WHERE b.tenant_id = @tenant AND b.external_batch_id = @external
            GROUP BY b.manifest_batch_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("external", externalBatchId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadBatch(reader) : null;
    }

    private static CaptureManifestBatch ReadBatch(NpgsqlDataReader reader)
    {
        var documentCount = reader.GetInt32(7);
        var ready = reader.GetInt32(9);
        var active = reader.GetInt32(10);
        var review = reader.GetInt32(11);
        var completed = reader.GetInt32(12);
        var failed = reader.GetInt32(13);
        var status = active > 0 ? "Processing" : review > 0 ? "NeedsReview" : ready > 0 ? "Ready"
            : failed > 0 ? (completed > 0 ? "CompletedWithErrors" : "Failed")
            : documentCount > 0 && completed == documentCount ? "Completed" : "Ready";
        return new CaptureManifestBatch(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetGuid(4), NullableGuid(reader, 5), reader.GetString(6), status, documentCount,
            reader.GetInt32(8), ready, active, review, completed, failed,
            reader.GetFieldValue<DateTimeOffset>(14), reader.GetFieldValue<DateTimeOffset>(15));
    }

    private static Guid? NullableGuid(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);
    private static string? NullableString(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
