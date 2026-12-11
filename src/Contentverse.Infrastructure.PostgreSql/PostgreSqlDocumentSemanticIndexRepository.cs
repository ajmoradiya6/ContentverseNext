using Contentverse.Modules.Repository;
using Contentverse.Contracts.Jobs;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentSemanticIndexRepository(NpgsqlDataSource dataSource)
    : IDocumentSemanticIndexRepository
{
    public async ValueTask<DocumentSemanticIndexStatus?> FindStatusAsync(
        string tenantId, Guid documentId, Guid versionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT document_id, version_id, status, embedding_model_id, chunk_count,
                   error_code, error_message, updated_at
            FROM document_semantic_indexes
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new DocumentSemanticIndexStatus(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
            reader.GetString(3), reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7));
    }

    public async ValueTask MarkQueuedAsync(
        string tenantId, Guid roomId, Guid documentId, Guid versionId, string embeddingModelId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO document_semantic_indexes
                (tenant_id, document_id, version_id, room_id, status, embedding_model_id, updated_at)
            VALUES (@tenant, @document, @version, @room, 'Queued', @model, now())
            ON CONFLICT (tenant_id, document_id, version_id) DO UPDATE SET
                status = 'Queued', embedding_model_id = EXCLUDED.embedding_model_id,
                error_code = NULL, error_message = NULL, updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue("model", embeddingModelId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask MarkQueuedFromJobAsync(
        string tenantId, Guid roomId, Guid documentId, Guid versionId, string embeddingModelId,
        Guid processingJobId, Guid leaseId, int attempt, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1
                FROM document_processing_jobs
                WHERE tenant_id = @tenant AND job_id = @job AND status = 'Processing'
                  AND lease_id = @lease AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BuildDocumentSemanticIndex'
                  AND metadata_json ->> 'documentId' = @document::text
                  AND metadata_json ->> 'documentVersionId' = @version::text
                  AND metadata_json ->> 'roomId' = @room::text
                FOR UPDATE
            )
            INSERT INTO document_semantic_indexes
                (tenant_id, document_id, version_id, room_id, status, embedding_model_id, updated_at)
            SELECT @tenant, @document, @version, @room, 'Queued', @model, now()
            FROM owned
            ON CONFLICT (tenant_id, document_id, version_id) DO UPDATE SET
                status = 'Queued', room_id = EXCLUDED.room_id,
                embedding_model_id = EXCLUDED.embedding_model_id,
                error_code = NULL, error_message = NULL, updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddJobScope(command, tenantId, processingJobId, leaseId, attempt);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue("model", embeddingModelId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The document semantic index job lease is no longer owned by this attempt.");
    }

    public async ValueTask MarkQueuedFromCaptureJobAsync(
        string tenantId, Guid roomId, Guid documentId, Guid versionId, string embeddingModelId,
        Guid captureSessionId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default)
    {
        AssertCaptureClaim(captureSessionId, processingClaim);
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1
                FROM document_processing_jobs
                WHERE tenant_id = @tenant AND job_id = @job AND status = 'Processing'
                  AND lease_id = @lease AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session::text
                FOR UPDATE
            )
            INSERT INTO document_semantic_indexes
                (tenant_id, document_id, version_id, room_id, status, embedding_model_id, updated_at)
            SELECT @tenant, @document, @version, @room, 'Queued', @model, now()
            FROM owned
            ON CONFLICT (tenant_id, document_id, version_id) DO UPDATE SET
                status = CASE WHEN document_semantic_indexes.status = 'Ready'
                    AND document_semantic_indexes.embedding_model_id = EXCLUDED.embedding_model_id
                    THEN document_semantic_indexes.status ELSE 'Queued' END,
                room_id = EXCLUDED.room_id,
                embedding_model_id = EXCLUDED.embedding_model_id,
                error_code = CASE WHEN document_semantic_indexes.status = 'Ready'
                    AND document_semantic_indexes.embedding_model_id = EXCLUDED.embedding_model_id
                    THEN document_semantic_indexes.error_code ELSE NULL END,
                error_message = CASE WHEN document_semantic_indexes.status = 'Ready'
                    AND document_semantic_indexes.embedding_model_id = EXCLUDED.embedding_model_id
                    THEN document_semantic_indexes.error_message ELSE NULL END,
                updated_at = CASE WHEN document_semantic_indexes.status = 'Ready'
                    AND document_semantic_indexes.embedding_model_id = EXCLUDED.embedding_model_id
                    THEN document_semantic_indexes.updated_at ELSE now() END
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddJobScope(command, tenantId, processingClaim.JobId, processingClaim.LeaseId, processingClaim.Attempt);
        command.Parameters.AddWithValue("session", captureSessionId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue("model", embeddingModelId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The capture job lease is no longer owned by this attempt.");
    }

    public async ValueTask ReplaceAsync(
        ReplaceDocumentSemanticIndexCommand command, CancellationToken cancellationToken = default)
    {
        if (command.Chunks.Count is < 1 or > 20_000) throw new ArgumentException("A semantic index must contain between 1 and 20,000 chunks.");
        var dimensions = command.Chunks[0].Embedding.Count;
        if (dimensions is < 1 or > 4096 || command.Chunks.Any(chunk => chunk.PageNumber < 1 ||
                chunk.ChunkOrdinal < 1 || string.IsNullOrWhiteSpace(chunk.Text) || chunk.Text.Length > 8000 ||
                chunk.Embedding.Count != dimensions || chunk.Embedding.Any(value => !float.IsFinite(value))))
            throw new ArgumentException("Semantic chunks are invalid or have inconsistent embeddings.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await AssertOwnedJobAsync(connection, transaction, command, cancellationToken);
        await using (var upsert = new NpgsqlCommand("""
            INSERT INTO document_semantic_indexes
                (tenant_id, document_id, version_id, room_id, status, embedding_model_id,
                 embedding_dimensions, chunk_count, indexed_at, updated_at)
            VALUES (@tenant, @document, @version, @room, 'Processing', @model, @dimensions, 0, NULL, now())
            ON CONFLICT (tenant_id, document_id, version_id) DO UPDATE SET
                status = 'Processing', room_id = EXCLUDED.room_id, embedding_model_id = EXCLUDED.embedding_model_id,
                embedding_dimensions = EXCLUDED.embedding_dimensions, chunk_count = 0,
                error_code = NULL, error_message = NULL, indexed_at = NULL, updated_at = now()
            """, connection, transaction))
        {
            AddScope(upsert, command);
            upsert.Parameters.AddWithValue("model", command.EmbeddingModelId);
            upsert.Parameters.AddWithValue("dimensions", dimensions);
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var delete = new NpgsqlCommand("""
            DELETE FROM document_semantic_chunks
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
            """, connection, transaction))
        {
            delete.Parameters.AddWithValue("tenant", command.TenantId);
            delete.Parameters.AddWithValue("document", command.DocumentId);
            delete.Parameters.AddWithValue("version", command.VersionId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }
        foreach (var chunk in command.Chunks)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO document_semantic_chunks
                    (tenant_id, document_id, version_id, chunk_id, page_number, chunk_ordinal, content_text, embedding)
                VALUES (@tenant, @document, @version, @chunk, @page, @ordinal, @text, @embedding)
                """, connection, transaction);
            insert.Parameters.AddWithValue("tenant", command.TenantId);
            insert.Parameters.AddWithValue("document", command.DocumentId);
            insert.Parameters.AddWithValue("version", command.VersionId);
            insert.Parameters.AddWithValue("chunk", chunk.ChunkId);
            insert.Parameters.AddWithValue("page", chunk.PageNumber);
            insert.Parameters.AddWithValue("ordinal", chunk.ChunkOrdinal);
            insert.Parameters.AddWithValue("text", chunk.Text);
            insert.Parameters.AddWithValue("embedding", NpgsqlDbType.Array | NpgsqlDbType.Real, chunk.Embedding.ToArray());
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var ready = new NpgsqlCommand("""
            UPDATE document_semantic_indexes SET status = 'Ready', chunk_count = @count,
                indexed_at = @indexed, updated_at = @indexed
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
            """, connection, transaction))
        {
            ready.Parameters.AddWithValue("tenant", command.TenantId);
            ready.Parameters.AddWithValue("document", command.DocumentId);
            ready.Parameters.AddWithValue("version", command.VersionId);
            ready.Parameters.AddWithValue("count", command.Chunks.Count);
            ready.Parameters.AddWithValue("indexed", command.IndexedAt);
            await ready.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask MarkFailedFromJobAsync(
        string tenantId, Guid documentId, Guid versionId, Guid processingJobId, Guid leaseId, int attempt,
        string errorCode, string errorMessage, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1
                FROM document_processing_jobs
                WHERE tenant_id = @tenant AND job_id = @job AND status = 'Processing'
                  AND lease_id = @lease AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BuildDocumentSemanticIndex'
                  AND metadata_json ->> 'documentId' = @document::text
                  AND metadata_json ->> 'documentVersionId' = @version::text
                FOR UPDATE
            )
            UPDATE document_semantic_indexes SET status = 'Failed', error_code = @code,
                error_message = @message, updated_at = now()
            FROM owned
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddJobScope(command, tenantId, processingJobId, leaseId, attempt);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("code", errorCode);
        command.Parameters.AddWithValue("message", errorMessage.Length <= 2000 ? errorMessage : errorMessage[..2000]);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The document semantic index job lease is no longer owned by this attempt.");
    }

    public async ValueTask<IReadOnlyList<DocumentSemanticMatch>> SearchAsync(
        string tenantId, Guid documentId, Guid versionId, IReadOnlyList<float> queryEmbedding, int limit,
        CancellationToken cancellationToken = default)
    {
        if (queryEmbedding.Count is < 1 or > 4096 || queryEmbedding.Any(value => !float.IsFinite(value)))
            throw new ArgumentException("Query embedding is invalid.");
        const string sql = """
            SELECT chunk_id, page_number, chunk_ordinal, content_text,
                   COALESCE((SELECT sum(embedding[i] * (@query)[i])
                       FROM generate_subscripts(embedding, 1) AS i), 0)::double precision AS score
            FROM document_semantic_chunks
            WHERE tenant_id = @tenant AND document_id = @document AND version_id = @version
              AND cardinality(embedding) = cardinality(@query)
            ORDER BY score DESC, page_number, chunk_ordinal
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("query", NpgsqlDbType.Array | NpgsqlDbType.Real, queryEmbedding.ToArray());
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 20));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var matches = new List<DocumentSemanticMatch>();
        while (await reader.ReadAsync(cancellationToken))
            matches.Add(new DocumentSemanticMatch(reader.GetGuid(0), reader.GetInt32(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetDouble(4)));
        return matches;
    }

    public async ValueTask SaveAnswerAsync(
        SaveDocumentQuestionAnswerCommand command, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1
                FROM document_processing_jobs
                WHERE tenant_id = @tenant AND job_id = @job AND status = 'Processing'
                  AND lease_id = @lease AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'DocumentQuestionAnswer'
                  AND metadata_json ->> 'documentId' = @document::text
                  AND metadata_json ->> 'documentVersionId' = @version::text
                FOR UPDATE
            )
            INSERT INTO document_ai_answers
                (job_id, tenant_id, document_id, version_id, question, model_id, answer_json, completed_at)
            SELECT @job, @tenant, @document, @version, @question, @model, @answer, @completed
            FROM owned
            ON CONFLICT (job_id) DO UPDATE SET
                document_id = EXCLUDED.document_id, version_id = EXCLUDED.version_id,
                question = EXCLUDED.question, model_id = EXCLUDED.model_id,
                answer_json = EXCLUDED.answer_json, completed_at = EXCLUDED.completed_at
            WHERE document_ai_answers.tenant_id = EXCLUDED.tenant_id
            """;
        await using var db = dataSource.CreateCommand(sql);
        AddJobScope(db, command.TenantId, command.JobId, command.LeaseId, command.Attempt);
        db.Parameters.AddWithValue("document", command.DocumentId);
        db.Parameters.AddWithValue("version", command.VersionId);
        db.Parameters.AddWithValue("question", command.Question);
        db.Parameters.AddWithValue("model", command.ModelId);
        db.Parameters.AddWithValue("answer", NpgsqlDbType.Jsonb, command.AnswerJson);
        db.Parameters.AddWithValue("completed", command.CompletedAt);
        if (await db.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The document question-answer job lease is no longer owned by this attempt.");
    }

    public async ValueTask<DocumentQuestionAnswerJob?> FindAnswerJobAsync(
        string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT j.job_id, (j.metadata_json ->> 'documentId')::uuid,
                   (j.metadata_json ->> 'documentVersionId')::uuid, j.status,
                   j.metadata_json ->> 'question', COALESCE(a.model_id, ''), a.answer_json::text,
                   j.error_code, j.error_message, j.created_at, j.completed_at
            FROM document_processing_jobs j
            LEFT JOIN document_ai_answers a ON a.job_id = j.job_id AND a.tenant_id = j.tenant_id
            WHERE j.tenant_id = @tenant AND j.job_id = @job AND j.job_type = 'DocumentQuestionAnswer'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("job", jobId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new DocumentQuestionAnswerJob(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10));
    }

    private static void AddScope(NpgsqlCommand command, ReplaceDocumentSemanticIndexCommand value)
    {
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("version", value.VersionId);
        command.Parameters.AddWithValue("room", value.RoomId);
    }

    private static void AddJobScope(
        NpgsqlCommand command, string tenantId, Guid jobId, Guid leaseId, int attempt)
    {
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("job", jobId);
        command.Parameters.AddWithValue("lease", leaseId);
        command.Parameters.AddWithValue("attempt", attempt);
    }

    private static void AssertCaptureClaim(Guid sessionId, DocumentProcessingWriteClaim claim)
    {
        if (!claim.JobType.Equals("BatchScanImport", StringComparison.Ordinal) ||
            !claim.MetadataKey.Equals("captureSessionId", StringComparison.Ordinal) ||
            !Guid.TryParse(claim.MetadataValue, out var claimedSessionId) || claimedSessionId != sessionId)
            throw new ArgumentException("The document-processing claim does not identify this capture session.");
    }

    private static async ValueTask AssertOwnedJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, ReplaceDocumentSemanticIndexCommand value,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE document_processing_jobs
            SET lease_expires_at = now() + interval '30 minutes', updated_at = now()
            WHERE tenant_id = @tenant AND job_id = @job AND status = 'Processing'
              AND lease_id = @lease AND attempts = @attempt AND lease_expires_at > now()
              AND job_type = 'BuildDocumentSemanticIndex'
              AND metadata_json ->> 'documentId' = @document::text
              AND metadata_json ->> 'documentVersionId' = @version::text
              AND metadata_json ->> 'roomId' = @room::text
            RETURNING 1
            """, connection, transaction);
        AddJobScope(command, value.TenantId, value.ProcessingJobId, value.LeaseId, value.Attempt);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("version", value.VersionId);
        command.Parameters.AddWithValue("room", value.RoomId);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new InvalidOperationException("The document semantic index job lease is no longer owned by this attempt.");
    }
}
