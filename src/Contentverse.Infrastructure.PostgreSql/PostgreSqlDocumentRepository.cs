using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Contracts.Jobs;
using Contentverse.Modules.Audit;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentRepository(NpgsqlDataSource dataSource) : IDocumentRepository, IContentThumbnailArtifactRepository
{
    public async ValueTask<DocumentListPage> ListAsync(
        string tenantId,
        Guid? roomId,
        IReadOnlyCollection<Guid>? allowedRoomIds,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default,
        DocumentAccessPrincipal? accessPrincipal = null)
    {
        var sql = """
            SELECT d.document_id, d.room_id, d.name, d.content_type, d.size_bytes, d.status,
                   d.row_version, d.current_version_id, v.version_number, v.revision_number,
                   v.created_by, d.created_at, COALESCE(v.created_at, d.updated_at) AS modified_at, d.folder_id,
                   d.document_type_id, d.document_type_code, d.document_type_name,
                   workflow.workflow_status, workflow.workflow_stage_name,
                   workflow.due_at, workflow.sla_state, workflow.missing_evidence_count,
                   workflow.owner_user_id, workflow.current_assignee,
                   workflow.evidence_total, workflow.evidence_accepted,
                   workflow.external_response_status, workflow.last_external_contact_at,
                   GREATEST(COALESCE(v.created_at, d.updated_at),
                       COALESCE(workflow.updated_at, d.updated_at)) AS last_activity_at,
                   count(*) OVER() AS total_count
            FROM documents d
            LEFT JOIN document_versions v
              ON v.tenant_id = d.tenant_id AND v.version_id = d.current_version_id
            LEFT JOIN document_workflow_projections workflow
              ON workflow.tenant_id = d.tenant_id AND workflow.document_id = d.document_id
            WHERE d.tenant_id = @tenant_id
              AND d.status <> 'Deleted'
              AND (@room_id IS NULL OR d.room_id = @room_id)
              AND (@allowed_room_ids IS NULL OR d.room_id = ANY(@allowed_room_ids))
              AND (@search IS NULL OR d.name ILIKE '%' || @search || '%')
              AND (@apply_repository_access = false OR __DOCUMENT_READ_PREDICATE__)
            ORDER BY COALESCE(v.created_at, d.updated_at) DESC, d.document_id
            LIMIT @take OFFSET @skip
            """.Replace("__DOCUMENT_READ_PREDICATE__", RepositoryAccessQuery.DocumentReadPredicate,
                StringComparison.Ordinal);

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", NpgsqlDbType.Uuid, (object?)roomId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "allowed_room_ids",
            NpgsqlDbType.Array | NpgsqlDbType.Uuid,
            allowedRoomIds is null ? DBNull.Value : allowedRoomIds.ToArray());
        command.Parameters.AddWithValue("search", NpgsqlDbType.Text, string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
        command.Parameters.AddWithValue("skip", skip);
        command.Parameters.AddWithValue("take", take);
        RepositoryAccessQuery.AddParameters(command, accessPrincipal);

        var items = new List<DocumentListItem>();
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(29);
            items.Add(new DocumentListItem(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt64(4),
                reader.GetString(5),
                reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.GetFieldValue<DateTimeOffset>(11),
                reader.GetFieldValue<DateTimeOffset>(12),
                reader.IsDBNull(13) ? null : reader.GetGuid(13),
                reader.IsDBNull(14) ? null : reader.GetGuid(14),
                reader.IsDBNull(15) ? null : reader.GetString(15),
                reader.IsDBNull(16) ? null : reader.GetString(16),
                null,
                reader.IsDBNull(17) ? null : reader.GetString(17),
                reader.IsDBNull(18) ? null : reader.GetString(18),
                reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19),
                reader.IsDBNull(20) ? null : reader.GetString(20),
                reader.IsDBNull(21) ? null : reader.GetInt32(21),
                reader.IsDBNull(22) ? null : reader.GetString(22),
                reader.IsDBNull(23) ? null : reader.GetString(23),
                reader.IsDBNull(24) ? null : reader.GetInt32(24),
                reader.IsDBNull(25) ? null : reader.GetInt32(25),
                reader.IsDBNull(26) ? null : reader.GetString(26),
                reader.IsDBNull(27) ? null : reader.GetFieldValue<DateTimeOffset>(27),
                reader.GetFieldValue<DateTimeOffset>(28)));
        }

        return new DocumentListPage(items, total, skip, take);
    }

    public async ValueTask<EmailAttachmentInfo> GetEmailAttachmentInfoAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT source.original_file_name, source.artifact_id,
                EXISTS(SELECT 1 FROM document_email_attachments e WHERE e.tenant_id=@tenant AND e.document_id=@document AND e.source_artifact_id=@artifact)
            FROM (SELECT 1) seed
            LEFT JOIN document_content_item_versions v ON v.tenant_id=@tenant AND v.document_id=@document AND v.artifact_id=@artifact
            LEFT JOIN document_email_attachments e ON e.tenant_id=v.tenant_id AND e.content_item_id=v.content_item_id
            LEFT JOIN document_artifacts source ON source.tenant_id=e.tenant_id AND source.artifact_id=e.source_artifact_id
            LIMIT 1
            """);
        command.Parameters.AddWithValue("tenant", tenantId); command.Parameters.AddWithValue("document", documentId); command.Parameters.AddWithValue("artifact", artifactId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetBoolean(2));
    }

    public async ValueTask<Guid?> FindPdfSourceArtifactAsync(string tenantId, Guid documentId, Guid pdfArtifactId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("SELECT source_artifact_id FROM document_pdf_sources WHERE tenant_id=@tenant AND document_id=@document AND pdf_artifact_id=@pdf");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("pdf", pdfArtifactId);
        return await command.ExecuteScalarAsync(cancellationToken) is Guid id ? id : null;
    }

    public async ValueTask<DocumentRecord?> FindByIdAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT document_id, tenant_id, room_id, name, current_version_id, content_type,
                   size_bytes, status, row_version, created_at, folder_id,
                   document_type_id, document_type_code, document_type_name
            FROM documents WHERE tenant_id = @tenant_id AND document_id = @document_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDocument(reader) : null;
    }

    public async ValueTask<IReadOnlyList<DocumentContentSearchResult>> SearchContentItemsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> allowedRoomIds,
        string name,
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT ci.content_item_id, ci.document_id, civ.item_version_id, civ.document_version_id,
                   civ.artifact_id, civ.name, civ.media_type, civ.size_bytes, civ.plaintext_sha256,
                   ci.ordinal, ci.status, civ.version_number, ci.created_at, ci.updated_at,
                   d.room_id, d.folder_id, d.name, d.status, d.document_type_name
            FROM document_content_items ci
            JOIN document_content_item_versions civ
              ON civ.tenant_id = ci.tenant_id
             AND civ.content_item_id = ci.content_item_id
             AND civ.item_version_id = ci.current_item_version_id
            JOIN documents d
              ON d.tenant_id = ci.tenant_id AND d.document_id = ci.document_id
            WHERE ci.tenant_id = @tenant_id
              AND ci.status = 'Active' AND d.status <> 'Deleted'
              AND d.room_id = ANY(@allowed_room_ids)
              AND lower(civ.name) = lower(@name)
            ORDER BY lower(d.name), d.document_id, ci.ordinal, ci.content_item_id
            LIMIT @take
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("allowed_room_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid,
            allowedRoomIds.ToArray());
        command.Parameters.AddWithValue("name", name.Trim());
        command.Parameters.AddWithValue("take", Math.Clamp(take, 1, 100));
        var result = new List<DocumentContentSearchResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var file = new DocumentContentItemRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4),
                reader.GetString(5), reader.GetString(6), reader.GetInt64(7), reader.GetString(8), reader.GetInt32(9),
                reader.GetString(10), reader.GetInt32(11), reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetFieldValue<DateTimeOffset>(13));
            result.Add(new DocumentContentSearchResult(file,
                reader.IsDBNull(14) ? null : reader.GetGuid(14),
                reader.IsDBNull(15) ? null : reader.GetGuid(15),
                reader.GetString(16), reader.GetString(17),
                reader.IsDBNull(18) ? null : reader.GetString(18)));
        }
        return result;
    }

    public async ValueTask<IReadOnlyList<DocumentContentSearchResult>> SuggestContentItemsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> allowedRoomIds,
        string namePrefix,
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT ci.content_item_id, ci.document_id, civ.item_version_id, civ.document_version_id,
                   civ.artifact_id, civ.name, civ.media_type, civ.size_bytes, civ.plaintext_sha256,
                   ci.ordinal, ci.status, civ.version_number, ci.created_at, ci.updated_at,
                   d.room_id, d.folder_id, d.name, d.status, d.document_type_name
            FROM document_content_items ci
            JOIN document_content_item_versions civ
              ON civ.tenant_id = ci.tenant_id
             AND civ.content_item_id = ci.content_item_id
             AND civ.item_version_id = ci.current_item_version_id
            JOIN documents d
              ON d.tenant_id = ci.tenant_id AND d.document_id = ci.document_id
            WHERE ci.tenant_id = @tenant_id
              AND ci.status = 'Active' AND d.status <> 'Deleted'
              AND d.room_id = ANY(@allowed_room_ids)
              AND lower(civ.name) LIKE lower(@prefix) || '%'
            ORDER BY lower(civ.name), lower(d.name), d.document_id, ci.ordinal
            LIMIT @take
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("allowed_room_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid,
            allowedRoomIds.ToArray());
        command.Parameters.AddWithValue("prefix", namePrefix.Trim());
        command.Parameters.AddWithValue("take", Math.Clamp(take, 1, 100));
        var result = new List<DocumentContentSearchResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var file = new DocumentContentItemRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4),
                reader.GetString(5), reader.GetString(6), reader.GetInt64(7), reader.GetString(8), reader.GetInt32(9),
                reader.GetString(10), reader.GetInt32(11), reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetFieldValue<DateTimeOffset>(13));
            result.Add(new DocumentContentSearchResult(file,
                reader.IsDBNull(14) ? null : reader.GetGuid(14),
                reader.IsDBNull(15) ? null : reader.GetGuid(15),
                reader.GetString(16), reader.GetString(17),
                reader.IsDBNull(18) ? null : reader.GetString(18)));
        }
        return result;
    }

    public async ValueTask<DocumentContentItemPage> ListContentItemsAsync(
        string tenantId,
        Guid documentId,
        Guid? documentVersionId,
        string? search,
        DocumentContentCursor? cursor,
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH matched AS (
                SELECT ci.content_item_id, ci.document_id, civ.item_version_id,
                       civ.document_version_id, civ.artifact_id, civ.name, civ.media_type,
                       civ.size_bytes, civ.plaintext_sha256, ci.ordinal, ci.status,
                       civ.version_number, ci.created_at, ci.updated_at
                FROM document_content_items ci
                JOIN document_content_item_versions civ
                  ON civ.tenant_id = ci.tenant_id
                 AND civ.content_item_id = ci.content_item_id
                 AND civ.item_version_id = ci.current_item_version_id
                WHERE ci.tenant_id = @tenant_id
                  AND ci.document_id = @document_id
                  AND @document_version_id IS NULL
                  AND ci.status = 'Active'
                  AND (@search IS NULL OR civ.name ILIKE '%' || @search || '%')
                UNION ALL
                SELECT ci.content_item_id, ci.document_id, civ.item_version_id,
                       civ.document_version_id, civ.artifact_id, civ.name, civ.media_type,
                       civ.size_bytes, civ.plaintext_sha256, snapshot.ordinal, ci.status,
                       civ.version_number, ci.created_at, civ.created_at
                FROM document_revision_content_items snapshot
                JOIN document_content_items ci
                  ON ci.tenant_id = snapshot.tenant_id
                 AND ci.document_id = snapshot.document_id
                 AND ci.content_item_id = snapshot.content_item_id
                JOIN document_content_item_versions civ
                  ON civ.tenant_id = snapshot.tenant_id
                 AND civ.content_item_id = snapshot.content_item_id
                 AND civ.item_version_id = snapshot.item_version_id
                WHERE snapshot.tenant_id = @tenant_id
                  AND snapshot.document_id = @document_id
                  AND snapshot.document_version_id = @document_version_id
                  AND @document_version_id IS NOT NULL
                  AND (@search IS NULL OR civ.name ILIKE '%' || @search || '%')
            ),
            numbered AS (
                SELECT matched.*, count(*) OVER() AS total_count
                FROM matched
            )
            SELECT content_item_id, document_id, item_version_id, document_version_id,
                   artifact_id, name, media_type, size_bytes, plaintext_sha256, ordinal,
                   status, version_number, created_at, updated_at, total_count
            FROM numbered
            WHERE @after_ordinal IS NULL
               OR (ordinal, content_item_id) > (@after_ordinal, @after_id)
            ORDER BY ordinal, content_item_id
            LIMIT @take_plus_one
            """;

        take = Math.Clamp(take, 1, 100);
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue(
            "document_version_id",
            NpgsqlDbType.Uuid,
            (object?)documentVersionId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "search",
            NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(search) ? DBNull.Value : search.Trim());
        command.Parameters.AddWithValue(
            "after_ordinal",
            NpgsqlDbType.Integer,
            cursor is null ? DBNull.Value : cursor.Ordinal);
        command.Parameters.AddWithValue(
            "after_id",
            NpgsqlDbType.Uuid,
            cursor is null ? DBNull.Value : cursor.ContentItemId);
        command.Parameters.AddWithValue("take_plus_one", take + 1);

        var items = new List<DocumentContentItemRecord>(take + 1);
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(14);
            items.Add(ReadContentItem(reader));
        }

        DocumentContentCursor? nextCursor = null;
        if (items.Count > take)
        {
            items.RemoveAt(items.Count - 1);
            var last = items[^1];
            nextCursor = new DocumentContentCursor(last.Ordinal, last.ContentItemId);
        }

        return new DocumentContentItemPage(items, total, nextCursor, take);
    }

    public async ValueTask<DocumentContentItemRecord?> FindContentItemAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT ci.content_item_id, ci.document_id, civ.item_version_id,
                   civ.document_version_id, civ.artifact_id, civ.name, civ.media_type,
                   civ.size_bytes, civ.plaintext_sha256, ci.ordinal, ci.status,
                   civ.version_number, ci.created_at, ci.updated_at
            FROM document_content_items ci
            JOIN document_content_item_versions civ
              ON civ.tenant_id = ci.tenant_id
             AND civ.content_item_id = ci.content_item_id
             AND civ.item_version_id = ci.current_item_version_id
            WHERE ci.tenant_id = @tenant_id
              AND ci.document_id = @document_id
              AND ci.content_item_id = @content_item_id
              AND ci.status = 'Active'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("content_item_id", contentItemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadContentItem(reader) : null;
    }

    public async ValueTask<DocumentContentItemRecord?> FindContentItemAtVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid documentVersionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT ci.content_item_id, ci.document_id, civ.item_version_id,
                   civ.document_version_id, civ.artifact_id, civ.name, civ.media_type,
                   civ.size_bytes, civ.plaintext_sha256, snapshot.ordinal, 'Active',
                   civ.version_number, ci.created_at, civ.created_at
            FROM document_revision_content_items snapshot
            JOIN document_content_items ci
              ON ci.tenant_id = snapshot.tenant_id
             AND ci.document_id = snapshot.document_id
             AND ci.content_item_id = snapshot.content_item_id
            JOIN document_content_item_versions civ
              ON civ.tenant_id = snapshot.tenant_id
             AND civ.content_item_id = snapshot.content_item_id
             AND civ.item_version_id = snapshot.item_version_id
            WHERE snapshot.tenant_id = @tenant_id
              AND snapshot.document_id = @document_id
              AND snapshot.document_version_id = @document_version_id
              AND snapshot.content_item_id = @content_item_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("document_version_id", documentVersionId);
        command.Parameters.AddWithValue("content_item_id", contentItemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadContentItem(reader) : null;
    }

    public async ValueTask<DocumentVersionHistoryPage> ListVersionsAsync(
        string tenantId,
        Guid documentId,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH history AS (
                SELECT v.version_id, v.version_number, v.revision_number, v.state,
                       v.comment, COALESCE(NULLIF(actor.display_name, ''), v.created_by), v.created_at,
                       v.version_id = d.current_version_id AS is_current,
                       count(snapshot.content_item_id)::integer AS content_item_count,
                       COALESCE(sum(civ.size_bytes), 0)::bigint AS size_bytes
                FROM document_versions v
                JOIN documents d
                  ON d.tenant_id = v.tenant_id
                 AND d.document_id = v.document_id
                LEFT JOIN users actor
                  ON actor.tenant_id = v.tenant_id
                 AND actor.user_id::text = v.created_by
                LEFT JOIN document_revision_content_items snapshot
                  ON snapshot.tenant_id = v.tenant_id
                 AND snapshot.document_id = v.document_id
                 AND snapshot.document_version_id = v.version_id
                LEFT JOIN document_content_item_versions civ
                  ON civ.tenant_id = snapshot.tenant_id
                 AND civ.content_item_id = snapshot.content_item_id
                 AND civ.item_version_id = snapshot.item_version_id
                WHERE v.tenant_id = @tenant_id
                  AND v.document_id = @document_id
                GROUP BY v.version_id, v.version_number, v.revision_number, v.state,
                         v.comment, v.created_by, actor.display_name, v.created_at, d.current_version_id
            )
            SELECT history.*, count(*) OVER() AS total_count
            FROM history
            ORDER BY version_number DESC, revision_number DESC, created_at DESC
            OFFSET @skip LIMIT @take
            """;
        skip = Math.Max(skip, 0);
        take = Math.Clamp(take, 1, 100);
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("skip", skip);
        command.Parameters.AddWithValue("take", take);
        var items = new List<DocumentVersionHistoryItem>(take);
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(10);
            items.Add(new DocumentVersionHistoryItem(
                reader.GetGuid(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetBoolean(7),
                reader.GetInt32(8),
                reader.GetInt64(9)));
        }
        return new DocumentVersionHistoryPage(items, total, skip, take);
    }

    public async ValueTask<DocumentContentItemVersionHistoryPage> ListContentItemVersionsAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT civ.item_version_id, civ.document_version_id, civ.artifact_id,
                   civ.version_number, civ.name, civ.media_type, civ.size_bytes,
                   civ.plaintext_sha256, dv.comment,
                   COALESCE(NULLIF(actor.display_name, ''), civ.created_by), civ.created_at,
                   civ.item_version_id = ci.current_item_version_id AS is_current,
                   count(*) OVER() AS total_count
            FROM document_content_item_versions civ
            JOIN document_content_items ci
              ON ci.tenant_id = civ.tenant_id
             AND ci.document_id = civ.document_id
             AND ci.content_item_id = civ.content_item_id
            JOIN document_versions dv
              ON dv.tenant_id = civ.tenant_id
             AND dv.document_id = civ.document_id
             AND dv.version_id = civ.document_version_id
            LEFT JOIN users actor
              ON actor.tenant_id = civ.tenant_id
             AND actor.user_id::text = civ.created_by
            WHERE civ.tenant_id = @tenant_id
              AND civ.document_id = @document_id
              AND civ.content_item_id = @content_item_id
            ORDER BY civ.version_number DESC, civ.created_at DESC
            OFFSET @skip LIMIT @take
            """;
        skip = Math.Max(skip, 0);
        take = Math.Clamp(take, 1, 100);
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("content_item_id", contentItemId);
        command.Parameters.AddWithValue("skip", skip);
        command.Parameters.AddWithValue("take", take);
        var items = new List<DocumentContentItemVersionHistoryItem>(take);
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(12);
            items.Add(new DocumentContentItemVersionHistoryItem(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt64(6),
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9),
                reader.GetFieldValue<DateTimeOffset>(10),
                reader.GetBoolean(11)));
        }
        return new DocumentContentItemVersionHistoryPage(items, total, skip, take);
    }

    public async ValueTask<DocumentManifest> RestoreContentItemVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid sourceItemVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var versionId = Guid.NewGuid();
        try
        {
            var nextVersion = await LockDocumentAndGetNextVersionAsync(
                connection, transaction, tenantId, documentId, cancellationToken);
            var source = await ReadRestoreSourceAsync(
                connection, transaction, tenantId, documentId, contentItemId,
                sourceItemVersionId, lockContentItem: true, cancellationToken)
                ?? throw new KeyNotFoundException("The requested file version was not found.");

            await InsertDocumentVersionAsync(
                connection, transaction, tenantId, documentId, versionId, nextVersion,
                comment ?? $"Restored {source.Name} from version {source.ItemVersionNumber}",
                actorUserId, cancellationToken);
            var restoredItemVersionId = await InsertRestoredItemVersionAsync(
                connection, transaction, tenantId, documentId, versionId, source,
                actorUserId, cancellationToken);

            const string updateItemSql = """
                UPDATE document_content_items
                SET current_item_version_id = @item_version_id,
                    status = 'Active',
                    row_version = row_version + 1,
                    updated_at = now()
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND content_item_id = @content_item_id
                """;
            await using (var updateItem = new NpgsqlCommand(updateItemSql, connection, transaction))
            {
                updateItem.Parameters.AddWithValue("item_version_id", restoredItemVersionId);
                updateItem.Parameters.AddWithValue("tenant_id", tenantId);
                updateItem.Parameters.AddWithValue("document_id", documentId);
                updateItem.Parameters.AddWithValue("content_item_id", contentItemId);
                await updateItem.ExecuteNonQueryAsync(cancellationToken);
            }

            await InsertCurrentSnapshotAsync(
                connection, transaction, tenantId, documentId, versionId, cancellationToken);
            await UpdateDocumentAggregateAsync(
                connection, transaction, tenantId, documentId, versionId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.UniqueViolation &&
            exception.ConstraintName is "uq_document_metadata_tenant_value" or "uq_document_metadata_room_value")
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DocumentMetadataUniquenessException(
                "A document already uses one of the metadata values that must be unique.");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return await GetManifestAsync(tenantId, documentId, versionId, cancellationToken)
            ?? throw new InvalidOperationException("The restored document version could not be loaded.");
    }

    public async ValueTask<DocumentManifest> RestoreVersionAsync(
        string tenantId,
        Guid documentId,
        Guid sourceVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var versionId = Guid.NewGuid();
        try
        {
            var nextVersion = await LockDocumentAndGetNextVersionAsync(
                connection, transaction, tenantId, documentId, cancellationToken);
            var sources = await ReadRestoreSnapshotAsync(
                connection, transaction, tenantId, documentId, sourceVersionId, cancellationToken);
            if (sources.Count == 0)
                throw new KeyNotFoundException("The requested document version was not found or contains no files.");

            await InsertDocumentVersionAsync(
                connection, transaction, tenantId, documentId, versionId, nextVersion,
                comment ?? $"Restored document snapshot from version {sources[0].DocumentVersionNumber}.{sources[0].DocumentRevisionNumber}",
                actorUserId, cancellationToken);

            const string lockItemsSql = """
                SELECT content_item_id
                FROM document_content_items
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                FOR UPDATE
                """;
            var existingItemIds = new List<Guid>();
            await using (var lockItems = new NpgsqlCommand(lockItemsSql, connection, transaction))
            {
                lockItems.Parameters.AddWithValue("tenant_id", tenantId);
                lockItems.Parameters.AddWithValue("document_id", documentId);
                await using var reader = await lockItems.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) existingItemIds.Add(reader.GetGuid(0));
            }

            var offset = existingItemIds.Count + sources.Count + sources.Max(source => source.Ordinal) + 1;
            const string shiftOrdinalsSql = """
                UPDATE document_content_items
                SET ordinal = ordinal + @offset
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            await using (var shift = new NpgsqlCommand(shiftOrdinalsSql, connection, transaction))
            {
                shift.Parameters.AddWithValue("offset", offset);
                shift.Parameters.AddWithValue("tenant_id", tenantId);
                shift.Parameters.AddWithValue("document_id", documentId);
                await shift.ExecuteNonQueryAsync(cancellationToken);
            }

            var sourceIds = sources.Select(source => source.ContentItemId).ToHashSet();
            foreach (var source in sources)
            {
                var restoredItemVersionId = await InsertRestoredItemVersionAsync(
                    connection, transaction, tenantId, documentId, versionId, source,
                    actorUserId, cancellationToken);
                const string restoreItemSql = """
                    UPDATE document_content_items
                    SET current_item_version_id = @item_version_id,
                        ordinal = @ordinal,
                        status = 'Active',
                        row_version = row_version + 1,
                        updated_at = now()
                    WHERE tenant_id = @tenant_id
                      AND document_id = @document_id
                      AND content_item_id = @content_item_id
                    """;
                await using var restoreItem = new NpgsqlCommand(restoreItemSql, connection, transaction);
                restoreItem.Parameters.AddWithValue("item_version_id", restoredItemVersionId);
                restoreItem.Parameters.AddWithValue("ordinal", source.Ordinal);
                restoreItem.Parameters.AddWithValue("tenant_id", tenantId);
                restoreItem.Parameters.AddWithValue("document_id", documentId);
                restoreItem.Parameters.AddWithValue("content_item_id", source.ContentItemId);
                await restoreItem.ExecuteNonQueryAsync(cancellationToken);
            }

            var archivedOrdinal = sources.Max(source => source.Ordinal) + 1;
            foreach (var contentItemId in existingItemIds.Where(id => !sourceIds.Contains(id)))
            {
                const string archiveItemSql = """
                    UPDATE document_content_items
                    SET ordinal = @ordinal,
                        status = 'Archived',
                        row_version = row_version + 1,
                        updated_at = now()
                    WHERE tenant_id = @tenant_id
                      AND document_id = @document_id
                      AND content_item_id = @content_item_id
                    """;
                await using var archiveItem = new NpgsqlCommand(archiveItemSql, connection, transaction);
                archiveItem.Parameters.AddWithValue("ordinal", archivedOrdinal++);
                archiveItem.Parameters.AddWithValue("tenant_id", tenantId);
                archiveItem.Parameters.AddWithValue("document_id", documentId);
                archiveItem.Parameters.AddWithValue("content_item_id", contentItemId);
                await archiveItem.ExecuteNonQueryAsync(cancellationToken);
            }

            await InsertCurrentSnapshotAsync(
                connection, transaction, tenantId, documentId, versionId, cancellationToken);
            await UpdateDocumentAggregateAsync(
                connection, transaction, tenantId, documentId, versionId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return await GetManifestAsync(tenantId, documentId, versionId, cancellationToken)
            ?? throw new InvalidOperationException("The restored document snapshot could not be loaded.");
    }

    public async ValueTask<DocumentManifest> ReorderContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> orderedContentItemIds,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid revisionId;

        try
        {
            const string lockDocumentSql = """
                SELECT v.version_number
                FROM documents d
                JOIN document_versions v
                  ON v.tenant_id = d.tenant_id
                 AND v.version_id = d.current_version_id
                WHERE d.tenant_id = @tenant_id
                  AND d.document_id = @document_id
                  AND d.status = 'Active'
                FOR UPDATE OF d
                """;
            int versionNumber;
            await using (var lockDocument = new NpgsqlCommand(lockDocumentSql, connection, transaction))
            {
                lockDocument.Parameters.AddWithValue("tenant_id", tenantId);
                lockDocument.Parameters.AddWithValue("document_id", documentId);
                var currentVersion = await lockDocument.ExecuteScalarAsync(cancellationToken);
                if (currentVersion is null)
                    throw new KeyNotFoundException("Document was not found for this tenant.");
                versionNumber = Convert.ToInt32(currentVersion);
            }

            const string lockItemsSql = """
                SELECT content_item_id, ordinal
                FROM document_content_items
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND status = 'Active'
                  AND content_item_id = ANY(@content_item_ids)
                ORDER BY ordinal, content_item_id
                FOR UPDATE
                """;
            var ordinalSlots = new List<int>(orderedContentItemIds.Count);
            await using (var lockItems = new NpgsqlCommand(lockItemsSql, connection, transaction))
            {
                lockItems.Parameters.AddWithValue("tenant_id", tenantId);
                lockItems.Parameters.AddWithValue("document_id", documentId);
                lockItems.Parameters.AddWithValue(
                    "content_item_ids",
                    NpgsqlDbType.Array | NpgsqlDbType.Uuid,
                    orderedContentItemIds.ToArray());
                await using var reader = await lockItems.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    ordinalSlots.Add(reader.GetInt32(1));
            }

            if (ordinalSlots.Count != orderedContentItemIds.Count)
                throw new InvalidOperationException(
                    "Every reordered content item must be active and belong to this document.");

            const string maxOrdinalSql = """
                SELECT COALESCE(MAX(ordinal), -1)
                FROM document_content_items
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            int maxOrdinal;
            await using (var maxOrdinalCommand = new NpgsqlCommand(maxOrdinalSql, connection, transaction))
            {
                maxOrdinalCommand.Parameters.AddWithValue("tenant_id", tenantId);
                maxOrdinalCommand.Parameters.AddWithValue("document_id", documentId);
                maxOrdinal = Convert.ToInt32(await maxOrdinalCommand.ExecuteScalarAsync(cancellationToken));
            }

            const string moveToTemporarySlotsSql = """
                UPDATE document_content_items
                SET ordinal = ordinal + @offset
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND content_item_id = ANY(@content_item_ids)
                """;
            await using (var moveToTemporarySlots = new NpgsqlCommand(
                moveToTemporarySlotsSql, connection, transaction))
            {
                moveToTemporarySlots.Parameters.AddWithValue("tenant_id", tenantId);
                moveToTemporarySlots.Parameters.AddWithValue("document_id", documentId);
                moveToTemporarySlots.Parameters.AddWithValue("offset", maxOrdinal + orderedContentItemIds.Count + 1);
                moveToTemporarySlots.Parameters.AddWithValue(
                    "content_item_ids",
                    NpgsqlDbType.Array | NpgsqlDbType.Uuid,
                    orderedContentItemIds.ToArray());
                await moveToTemporarySlots.ExecuteNonQueryAsync(cancellationToken);
            }

            const string assignOrdinalSql = """
                UPDATE document_content_items
                SET ordinal = @ordinal,
                    row_version = row_version + 1,
                    updated_at = now()
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND content_item_id = @content_item_id
                """;
            for (var index = 0; index < orderedContentItemIds.Count; index++)
            {
                await using var assignOrdinal = new NpgsqlCommand(assignOrdinalSql, connection, transaction);
                assignOrdinal.Parameters.AddWithValue("tenant_id", tenantId);
                assignOrdinal.Parameters.AddWithValue("document_id", documentId);
                assignOrdinal.Parameters.AddWithValue("content_item_id", orderedContentItemIds[index]);
                assignOrdinal.Parameters.AddWithValue("ordinal", ordinalSlots[index]);
                await assignOrdinal.ExecuteNonQueryAsync(cancellationToken);
            }

            const string nextRevisionSql = """
                SELECT COALESCE(MAX(revision_number), -1) + 1
                FROM document_versions
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND version_number = @version_number
                """;
            int revisionNumber;
            await using (var nextRevision = new NpgsqlCommand(nextRevisionSql, connection, transaction))
            {
                nextRevision.Parameters.AddWithValue("tenant_id", tenantId);
                nextRevision.Parameters.AddWithValue("document_id", documentId);
                nextRevision.Parameters.AddWithValue("version_number", versionNumber);
                revisionNumber = Convert.ToInt32(await nextRevision.ExecuteScalarAsync(cancellationToken));
            }

            revisionId = Guid.NewGuid();
            const string insertRevisionSql = """
                INSERT INTO document_versions (
                    version_id, tenant_id, document_id, version_number, revision_number,
                    state, comment, created_by, created_at
                )
                VALUES (
                    @version_id, @tenant_id, @document_id, @version_number, @revision_number,
                    'Committed', 'Reordered document files', @actor, now()
                )
                """;
            await using (var insertRevision = new NpgsqlCommand(insertRevisionSql, connection, transaction))
            {
                insertRevision.Parameters.AddWithValue("version_id", revisionId);
                insertRevision.Parameters.AddWithValue("tenant_id", tenantId);
                insertRevision.Parameters.AddWithValue("document_id", documentId);
                insertRevision.Parameters.AddWithValue("version_number", versionNumber);
                insertRevision.Parameters.AddWithValue("revision_number", revisionNumber);
                insertRevision.Parameters.AddWithValue("actor", actorUserId);
                await insertRevision.ExecuteNonQueryAsync(cancellationToken);
            }

            const string snapshotSql = """
                INSERT INTO document_revision_content_items (
                    tenant_id, document_id, document_version_id,
                    content_item_id, item_version_id, ordinal
                )
                SELECT tenant_id, document_id, @version_id,
                       content_item_id, current_item_version_id, ordinal
                FROM document_content_items
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND status = 'Active'
                  AND current_item_version_id IS NOT NULL
                ORDER BY ordinal, content_item_id
                """;
            await using (var snapshot = new NpgsqlCommand(snapshotSql, connection, transaction))
            {
                snapshot.Parameters.AddWithValue("version_id", revisionId);
                snapshot.Parameters.AddWithValue("tenant_id", tenantId);
                snapshot.Parameters.AddWithValue("document_id", documentId);
                await snapshot.ExecuteNonQueryAsync(cancellationToken);
            }

            const string updateDocumentSql = """
                UPDATE documents
                SET current_version_id = @version_id,
                    row_version = row_version + 1,
                    updated_at = now()
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            await using (var updateDocument = new NpgsqlCommand(updateDocumentSql, connection, transaction))
            {
                updateDocument.Parameters.AddWithValue("version_id", revisionId);
                updateDocument.Parameters.AddWithValue("tenant_id", tenantId);
                updateDocument.Parameters.AddWithValue("document_id", documentId);
                await updateDocument.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return await GetManifestAsync(tenantId, documentId, revisionId, cancellationToken)
            ?? throw new InvalidOperationException("The reordered document revision could not be loaded.");
    }

    public async ValueTask<DocumentManifest> RemoveContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> contentItemIds,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var versionId = Guid.NewGuid();

        try
        {
            var nextVersion = await LockDocumentAndGetNextVersionAsync(
                connection, transaction, tenantId, documentId, cancellationToken);

            const string lockItemsSql = """
                SELECT content_item_id
                FROM document_content_items
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND status = 'Active'
                ORDER BY ordinal, content_item_id
                FOR UPDATE
                """;
            var activeItemIds = new List<Guid>();
            await using (var lockItems = new NpgsqlCommand(lockItemsSql, connection, transaction))
            {
                lockItems.Parameters.AddWithValue("tenant_id", tenantId);
                lockItems.Parameters.AddWithValue("document_id", documentId);
                await using var reader = await lockItems.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) activeItemIds.Add(reader.GetGuid(0));
            }

            var removedIds = contentItemIds.ToHashSet();
            if (!removedIds.IsSubsetOf(activeItemIds))
                throw new InvalidOperationException("Every selected file must be active and belong to this document.");
            var remainingIds = activeItemIds.Where(id => !removedIds.Contains(id)).ToArray();
            if (remainingIds.Length == 0)
                throw new InvalidOperationException("A document must retain at least one file. Delete the document instead.");

            const string maxOrdinalSql = """
                SELECT COALESCE(MAX(ordinal), -1)
                FROM document_content_items
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            int maxOrdinal;
            await using (var maxOrdinalCommand = new NpgsqlCommand(maxOrdinalSql, connection, transaction))
            {
                maxOrdinalCommand.Parameters.AddWithValue("tenant_id", tenantId);
                maxOrdinalCommand.Parameters.AddWithValue("document_id", documentId);
                maxOrdinal = Convert.ToInt32(await maxOrdinalCommand.ExecuteScalarAsync(cancellationToken));
            }

            await InsertDocumentVersionAsync(
                connection,
                transaction,
                tenantId,
                documentId,
                versionId,
                nextVersion,
                comment ?? $"Removed {contentItemIds.Count} document {(contentItemIds.Count == 1 ? "file" : "files")}",
                actorUserId,
                cancellationToken);

            const string shiftSql = """
                UPDATE document_content_items
                SET ordinal = ordinal + @offset
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND status = 'Active'
                """;
            await using (var shift = new NpgsqlCommand(shiftSql, connection, transaction))
            {
                shift.Parameters.AddWithValue("offset", maxOrdinal + activeItemIds.Count + 1);
                shift.Parameters.AddWithValue("tenant_id", tenantId);
                shift.Parameters.AddWithValue("document_id", documentId);
                await shift.ExecuteNonQueryAsync(cancellationToken);
            }

            const string updateItemSql = """
                UPDATE document_content_items
                SET ordinal = @ordinal,
                    status = @status,
                    row_version = row_version + 1,
                    updated_at = now()
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND content_item_id = @content_item_id
                """;
            for (var ordinal = 0; ordinal < remainingIds.Length; ordinal++)
            {
                await using var updateItem = new NpgsqlCommand(updateItemSql, connection, transaction);
                updateItem.Parameters.AddWithValue("ordinal", ordinal);
                updateItem.Parameters.AddWithValue("status", "Active");
                updateItem.Parameters.AddWithValue("tenant_id", tenantId);
                updateItem.Parameters.AddWithValue("document_id", documentId);
                updateItem.Parameters.AddWithValue("content_item_id", remainingIds[ordinal]);
                await updateItem.ExecuteNonQueryAsync(cancellationToken);
            }
            var archivedOrdinal = maxOrdinal + 1;
            foreach (var contentItemId in activeItemIds.Where(removedIds.Contains))
            {
                await using var updateItem = new NpgsqlCommand(updateItemSql, connection, transaction);
                updateItem.Parameters.AddWithValue("ordinal", archivedOrdinal++);
                updateItem.Parameters.AddWithValue("status", "Archived");
                updateItem.Parameters.AddWithValue("tenant_id", tenantId);
                updateItem.Parameters.AddWithValue("document_id", documentId);
                updateItem.Parameters.AddWithValue("content_item_id", contentItemId);
                await updateItem.ExecuteNonQueryAsync(cancellationToken);
            }

            await InsertCurrentSnapshotAsync(
                connection, transaction, tenantId, documentId, versionId, cancellationToken);
            await UpdateDocumentAggregateAsync(
                connection, transaction, tenantId, documentId, versionId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return await GetManifestAsync(tenantId, documentId, versionId, cancellationToken)
            ?? throw new InvalidOperationException("The document version created by file removal could not be loaded.");
    }

    public async ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default)
    {
        const string headerSql = """
            SELECT d.document_id, d.tenant_id, d.room_id, d.name, d.current_version_id, d.content_type,
                   d.size_bytes, d.status, d.row_version, d.created_at, d.folder_id,
                   d.document_type_id, d.document_type_code, d.document_type_name, d.document_type_row_version,
                   v.version_id, v.version_number, v.revision_number, v.state, v.comment, v.created_by, v.created_at
            FROM documents d
            JOIN document_versions v ON v.tenant_id = d.tenant_id
             AND v.document_id = d.document_id
             AND v.version_id = COALESCE(@version_id, d.current_version_id)
            WHERE d.tenant_id = @tenant_id AND d.document_id = @document_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var header = new NpgsqlCommand(headerSql, connection);
        header.Parameters.AddWithValue("tenant_id", tenantId);
        header.Parameters.AddWithValue("document_id", documentId);
        header.Parameters.AddWithValue("version_id", (object?)versionId ?? DBNull.Value);
        DocumentRecord document;
        DocumentVersionRecord version;
        long? documentTypeRowVersion;
        await using (var reader = await header.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            document = ReadDocument(reader);
            documentTypeRowVersion = reader.IsDBNull(14) ? null : reader.GetInt64(14);
            version = new DocumentVersionRecord(reader.GetGuid(15), reader.GetInt32(16), reader.GetInt32(17), reader.GetString(18),
                reader.IsDBNull(19) ? null : reader.GetString(19), reader.GetString(20), reader.GetFieldValue<DateTimeOffset>(21));
        }

        const string artifactSql = """
            SELECT a.artifact_id, a.object_id, a.artifact_type, a.page_number, a.ordinal, a.generation,
                   a.original_file_name, a.media_type, o.plaintext_size_bytes, o.plaintext_sha256, a.created_at
            FROM document_artifacts a
            JOIN storage_objects o ON o.tenant_id = a.tenant_id AND o.object_id = a.object_id
            WHERE a.tenant_id = @tenant_id AND a.version_id = @version_id AND o.status = 'Available'
            ORDER BY a.artifact_type, a.page_number NULLS FIRST, a.ordinal, a.generation DESC
            """;
        await using var artifactsCommand = new NpgsqlCommand(artifactSql, connection);
        artifactsCommand.Parameters.AddWithValue("tenant_id", tenantId);
        artifactsCommand.Parameters.AddWithValue("version_id", version.VersionId);
        var artifacts = new List<DocumentArtifactRecord>();
        await using (var artifactsReader = await artifactsCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await artifactsReader.ReadAsync(cancellationToken))
            {
                artifacts.Add(new DocumentArtifactRecord(
                    artifactsReader.GetGuid(0), artifactsReader.GetGuid(1), Enum.Parse<DocumentArtifactType>(artifactsReader.GetString(2)),
                    artifactsReader.IsDBNull(3) ? null : artifactsReader.GetInt32(3), artifactsReader.GetInt32(4), artifactsReader.GetInt32(5),
                    artifactsReader.GetString(6), artifactsReader.GetString(7), artifactsReader.GetInt64(8), artifactsReader.GetString(9),
                    artifactsReader.GetFieldValue<DateTimeOffset>(10)));
            }
        }

        DocumentClassificationRecord? classification = null;
        if (document.DocumentTypeId is Guid documentTypeId)
        {
            const string metadataSql = """
                SELECT field_id, field_key, field_label, field_type,
                       CASE WHEN is_sensitive THEN NULL ELSE value_json::text END,
                       is_searchable, is_sensitive, uniqueness_scope
                FROM document_metadata_values
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                ORDER BY field_key
                """;
            await using var metadataCommand = new NpgsqlCommand(metadataSql, connection);
            metadataCommand.Parameters.AddWithValue("tenant_id", tenantId);
            metadataCommand.Parameters.AddWithValue("document_id", documentId);
            var metadata = new List<DocumentMetadataValueRecord>();
            await using var metadataReader = await metadataCommand.ExecuteReaderAsync(cancellationToken);
            while (await metadataReader.ReadAsync(cancellationToken))
            {
                metadata.Add(new(
                    metadataReader.GetGuid(0), metadataReader.GetString(1), metadataReader.GetString(2),
                    metadataReader.GetString(3), metadataReader.IsDBNull(4) ? null : metadataReader.GetString(4),
                    metadataReader.GetBoolean(5), metadataReader.GetBoolean(6), metadataReader.GetString(7)));
            }
            classification = new(
                documentTypeId,
                document.DocumentTypeCode!,
                document.DocumentTypeName!,
                documentTypeRowVersion!.Value,
                metadata);
        }
        return new DocumentManifest(document, version, artifacts, classification);
    }

    public async ValueTask<DocumentManifest> UpdateMetadataAsync(
        UpdateDocumentMetadataCommand value,
        CancellationToken cancellationToken = default)
    {
        if (value.MutableFieldIds.Count == 0)
            return await GetManifestAsync(value.TenantId, value.DocumentId, null, cancellationToken)
                ?? throw new KeyNotFoundException("The document was not found.");
        if (value.Metadata.Any(item => !value.MutableFieldIds.Contains(item.FieldId)))
            throw new DocumentMetadataValidationException("Only governed metadata fields may be changed.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            Guid roomId;
            await using (var document = new NpgsqlCommand("""
                SELECT room_id, document_type_id, row_version
                FROM documents
                WHERE tenant_id = @tenant AND document_id = @document
                FOR UPDATE
                """, connection, transaction))
            {
                document.Parameters.AddWithValue("tenant", value.TenantId);
                document.Parameters.AddWithValue("document", value.DocumentId);
                await using var reader = await document.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    throw new KeyNotFoundException("The document was not found.");
                if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.GetGuid(1) != value.DocumentTypeId)
                    throw new DocumentMetadataValidationException("The document classification changed after it was loaded.");
                if (reader.GetInt64(2) != value.ExpectedDocumentRowVersion)
                    throw new DocumentMetadataConcurrencyException(
                        "The document changed after it was loaded. Refresh and try again.");
                roomId = reader.GetGuid(0);
            }

            var mutableIds = value.MutableFieldIds.Distinct().ToArray();
            var retainedIds = value.Metadata.Select(item => item.FieldId).Distinct().ToArray();
            var before = new Dictionary<Guid, (string Key, string Value, bool Sensitive)>();
            await using (var snapshot = new NpgsqlCommand("""
                SELECT field_id, field_key, value_json::text, is_sensitive
                FROM document_metadata_values
                WHERE tenant_id = @tenant AND document_id = @document
                  AND field_id = ANY(@mutable_fields)
                """, connection, transaction))
            {
                snapshot.Parameters.AddWithValue("tenant", value.TenantId);
                snapshot.Parameters.AddWithValue("document", value.DocumentId);
                snapshot.Parameters.AddWithValue("mutable_fields", mutableIds);
                await using var reader = await snapshot.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    before[reader.GetGuid(0)] = (reader.GetString(1), reader.GetString(2), reader.GetBoolean(3));
            }
            await using (var delete = new NpgsqlCommand("""
                DELETE FROM document_metadata_values
                WHERE tenant_id = @tenant AND document_id = @document
                  AND field_id = ANY(@mutable_fields)
                  AND NOT (field_id = ANY(@retained_fields))
                """, connection, transaction))
            {
                delete.Parameters.AddWithValue("tenant", value.TenantId);
                delete.Parameters.AddWithValue("document", value.DocumentId);
                delete.Parameters.AddWithValue("mutable_fields", mutableIds);
                delete.Parameters.AddWithValue("retained_fields", retainedIds);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var metadata in value.Metadata)
            {
                if (metadata.ValueJson is null) continue;
                await using var upsert = new NpgsqlCommand("""
                    INSERT INTO document_metadata_values (
                        document_id, tenant_id, room_id, document_type_id, field_id,
                        field_key, field_label, field_type, value_json, is_searchable,
                        is_sensitive, uniqueness_scope, normalized_value_hash)
                    VALUES (@document, @tenant, @room, @document_type, @field,
                        @key, @label, @type, @value, @searchable, @sensitive,
                        @uniqueness, @hash)
                    ON CONFLICT (document_id, field_id) DO UPDATE SET
                        field_key = EXCLUDED.field_key,
                        field_label = EXCLUDED.field_label,
                        field_type = EXCLUDED.field_type,
                        value_json = EXCLUDED.value_json,
                        is_searchable = EXCLUDED.is_searchable,
                        is_sensitive = EXCLUDED.is_sensitive,
                        uniqueness_scope = EXCLUDED.uniqueness_scope,
                        normalized_value_hash = EXCLUDED.normalized_value_hash
                    """, connection, transaction);
                upsert.Parameters.AddWithValue("document", value.DocumentId);
                upsert.Parameters.AddWithValue("tenant", value.TenantId);
                upsert.Parameters.AddWithValue("room", roomId);
                upsert.Parameters.AddWithValue("document_type", value.DocumentTypeId);
                upsert.Parameters.AddWithValue("field", metadata.FieldId);
                upsert.Parameters.AddWithValue("key", metadata.FieldKey);
                upsert.Parameters.AddWithValue("label", metadata.Label);
                upsert.Parameters.AddWithValue("type", metadata.FieldType);
                upsert.Parameters.AddWithValue("value", NpgsqlDbType.Jsonb, metadata.ValueJson);
                upsert.Parameters.AddWithValue("searchable", metadata.IsSearchable);
                upsert.Parameters.AddWithValue("sensitive", metadata.IsSensitive);
                upsert.Parameters.AddWithValue("uniqueness", metadata.UniquenessScope);
                upsert.Parameters.AddWithValue("hash", NpgsqlDbType.Text,
                    (object?)metadata.NormalizedValueHash ?? DBNull.Value);
                await upsert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var update = new NpgsqlCommand("""
                UPDATE documents
                SET row_version = row_version + 1, updated_at = now()
                WHERE tenant_id = @tenant AND document_id = @document
                  AND row_version = @expected
                """, connection, transaction))
            {
                update.Parameters.AddWithValue("tenant", value.TenantId);
                update.Parameters.AddWithValue("document", value.DocumentId);
                update.Parameters.AddWithValue("expected", value.ExpectedDocumentRowVersion);
                if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                    throw new DocumentMetadataConcurrencyException(
                        "The document changed after it was loaded. Refresh and try again.");
            }

            var after = value.Metadata.Where(item => item.ValueJson is not null)
                .ToDictionary(item => item.FieldId);
            var changed = mutableIds.Where(fieldId =>
            {
                var hadBefore = before.TryGetValue(fieldId, out var oldValue);
                var hasAfter = after.TryGetValue(fieldId, out var newValue);
                return hadBefore != hasAfter || hadBefore &&
                    !string.Equals(oldValue.Value, newValue!.ValueJson, StringComparison.Ordinal);
            }).Take(200).ToArray();
            if (changed.Length > 0)
            {
                var auditMetadata = new Dictionary<string, string>
                {
                    ["documentId"] = value.DocumentId.ToString(),
                    ["workflowInstanceId"] = value.WorkflowInstanceId?.ToString() ?? "None",
                    ["workflowNodeId"] = value.WorkflowNodeId?.ToString() ?? "None",
                    ["stage"] = value.WorkflowStage ?? "No active Workflow",
                    ["fieldKeys"] = string.Join(',', changed.Select(fieldId =>
                        after.TryGetValue(fieldId, out var current) ? current.FieldKey : before[fieldId].Key)),
                    ["fieldCount"] = changed.Length.ToString()
                };
                await using var audit = new NpgsqlCommand("""
                    INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                        entity_type, entity_id, succeeded, metadata_json, occurred_at)
                    VALUES (@id, @tenant, @actor, 'document.metadata_changed',
                        'Document', @document_text, true, @metadata, now())
                    """, connection, transaction);
                audit.Parameters.AddWithValue("id", Guid.NewGuid());
                audit.Parameters.AddWithValue("tenant", value.TenantId);
                audit.Parameters.AddWithValue("actor", value.ChangedBy);
                audit.Parameters.AddWithValue("document_text", value.DocumentId.ToString());
                audit.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
                    JsonSerializer.Serialize(auditMetadata));
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.UniqueViolation &&
            exception.ConstraintName is "uq_document_metadata_tenant_value" or "uq_document_metadata_room_value")
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DocumentMetadataUniquenessException(
                "A document already uses one of the metadata values that must be unique.");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return await GetManifestAsync(value.TenantId, value.DocumentId, null, cancellationToken)
            ?? throw new KeyNotFoundException("The updated document was not found.");
    }

    public async ValueTask<ArtifactStorageLocator?> FindArtifactAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT a.artifact_id, a.tenant_id, o.storage_id, o.object_key, o.encryption_key_id,
                   a.media_type, a.original_file_name, o.plaintext_size_bytes, o.plaintext_sha256
            FROM document_artifacts a
            JOIN storage_objects o ON o.tenant_id = a.tenant_id AND o.object_id = a.object_id
            WHERE a.tenant_id = @tenant_id AND a.document_id = @document_id
              AND a.artifact_id = @artifact_id AND o.status = 'Available'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("artifact_id", artifactId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new ArtifactStorageLocator(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetString(6), reader.GetInt64(7), reader.GetString(8));
    }

    public async ValueTask<ContentThumbnailArtifact?> FindAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemVersionId,
        string profile,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT t.item_version_id, t.profile,
                   a.artifact_id, a.tenant_id, o.storage_id, o.object_key, o.encryption_key_id,
                   a.media_type, a.original_file_name, o.plaintext_size_bytes, o.plaintext_sha256
            FROM document_content_thumbnail_artifacts t
            JOIN document_artifacts a
              ON a.tenant_id = t.tenant_id AND a.artifact_id = t.artifact_id
            JOIN storage_objects o
              ON o.tenant_id = a.tenant_id AND o.object_id = a.object_id
            WHERE t.tenant_id = @tenant_id
              AND t.document_id = @document_id
              AND t.item_version_id = @item_version_id
              AND t.profile = @profile
              AND o.status = 'Available'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("item_version_id", contentItemVersionId);
        command.Parameters.AddWithValue("profile", profile);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new ContentThumbnailArtifact(
            reader.GetGuid(0),
            reader.GetString(1),
            new ArtifactStorageLocator(
                reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetInt64(9), reader.GetString(10)));
    }

    public async ValueTask<ContentThumbnailArtifact> CommitAsync(
        CommitContentThumbnailCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            Guid documentVersionId;
            int ordinal;
            const string contentSql = """
                SELECT civ.document_version_id, ci.ordinal
                FROM document_content_item_versions civ
                JOIN document_content_items ci
                  ON ci.tenant_id = civ.tenant_id
                 AND ci.document_id = civ.document_id
                 AND ci.content_item_id = civ.content_item_id
                WHERE civ.tenant_id = @tenant_id
                  AND civ.document_id = @document_id
                  AND civ.item_version_id = @item_version_id
                """;
            await using (var content = new NpgsqlCommand(contentSql, connection, transaction))
            {
                content.Parameters.AddWithValue("tenant_id", value.TenantId);
                content.Parameters.AddWithValue("document_id", value.DocumentId);
                content.Parameters.AddWithValue("item_version_id", value.ContentItemVersionId);
                await using var reader = await content.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    throw new InvalidOperationException("The thumbnail source content-item revision does not exist.");
                documentVersionId = reader.GetGuid(0);
                ordinal = reader.GetInt32(1);
            }

            const string objectSql = """
                INSERT INTO storage_objects
                    (object_id, tenant_id, storage_id, object_key, plaintext_size_bytes, ciphertext_size_bytes,
                     plaintext_sha256, encryption_algorithm, encryption_key_id, encryption_chunk_size, status, created_at)
                VALUES (@object_id, @tenant_id, @storage_id, @object_key, @plain_size, @cipher_size,
                        @sha256, @algorithm, @key_id, @chunk_size, 'Available', now())
                """;
            await using (var storedObject = new NpgsqlCommand(objectSql, connection, transaction))
            {
                storedObject.Parameters.AddWithValue("object_id", value.StoredObject.ObjectId);
                storedObject.Parameters.AddWithValue("tenant_id", value.TenantId);
                storedObject.Parameters.AddWithValue("storage_id", value.StoredObject.StorageId);
                storedObject.Parameters.AddWithValue("object_key", value.StoredObject.ObjectKey);
                storedObject.Parameters.AddWithValue("plain_size", value.StoredObject.PlaintextSizeBytes);
                storedObject.Parameters.AddWithValue("cipher_size", value.StoredObject.CiphertextSizeBytes);
                storedObject.Parameters.AddWithValue("sha256", value.StoredObject.PlaintextSha256);
                storedObject.Parameters.AddWithValue("algorithm", value.StoredObject.EncryptionAlgorithm);
                storedObject.Parameters.AddWithValue("key_id", value.StoredObject.EncryptionKeyId);
                storedObject.Parameters.AddWithValue("chunk_size", value.StoredObject.EncryptionChunkSize);
                await storedObject.ExecuteNonQueryAsync(cancellationToken);
            }

            const string artifactSql = """
                INSERT INTO document_artifacts
                    (artifact_id, tenant_id, document_id, version_id, object_id, artifact_type,
                     page_number, ordinal, generation, original_file_name, media_type, created_by, created_at)
                VALUES (@artifact_id, @tenant_id, @document_id, @version_id, @object_id, 'Thumbnail',
                        NULL, @ordinal, @generation, @file_name, @media_type, @actor, now())
                """;
            await using (var artifact = new NpgsqlCommand(artifactSql, connection, transaction))
            {
                artifact.Parameters.AddWithValue("artifact_id", value.ArtifactId);
                artifact.Parameters.AddWithValue("tenant_id", value.TenantId);
                artifact.Parameters.AddWithValue("document_id", value.DocumentId);
                artifact.Parameters.AddWithValue("version_id", documentVersionId);
                artifact.Parameters.AddWithValue("object_id", value.StoredObject.ObjectId);
                artifact.Parameters.AddWithValue("ordinal", ordinal);
                artifact.Parameters.AddWithValue("generation", value.Generation);
                artifact.Parameters.AddWithValue("file_name", value.OriginalFileName);
                artifact.Parameters.AddWithValue("media_type", value.MediaType);
                artifact.Parameters.AddWithValue("actor", value.ActorUserId);
                await artifact.ExecuteNonQueryAsync(cancellationToken);
            }

            const string mappingSql = """
                INSERT INTO document_content_thumbnail_artifacts
                    (tenant_id, document_id, item_version_id, profile, artifact_id, created_at)
                VALUES (@tenant_id, @document_id, @item_version_id, @profile, @artifact_id, now())
                """;
            await using (var mapping = new NpgsqlCommand(mappingSql, connection, transaction))
            {
                mapping.Parameters.AddWithValue("tenant_id", value.TenantId);
                mapping.Parameters.AddWithValue("document_id", value.DocumentId);
                mapping.Parameters.AddWithValue("item_version_id", value.ContentItemVersionId);
                mapping.Parameters.AddWithValue("profile", value.Profile);
                mapping.Parameters.AddWithValue("artifact_id", value.ArtifactId);
                await mapping.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return new ContentThumbnailArtifact(
                value.ContentItemVersionId,
                value.Profile,
                new ArtifactStorageLocator(
                    value.ArtifactId, value.TenantId, value.StoredObject.StorageId,
                    value.StoredObject.ObjectKey, value.StoredObject.EncryptionKeyId,
                    value.MediaType, value.OriginalFileName,
                    value.StoredObject.PlaintextSizeBytes, value.StoredObject.PlaintextSha256));
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async ValueTask<DocumentManifest> CommitVersionAsync(CommitDocumentVersionCommand value, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            (Guid SessionId, int CandidateOrdinal)? captureCommit = null;
            (Guid WorkflowInstanceId, Guid NodeId)? workflowContentCommit = null;
            WorkflowEvidenceCommitLease? evidenceContentCommit = null;
            if (value.WorkflowContentContext is not null && value.EvidenceContentContext is not null)
                throw new ArgumentException(
                    "A document content commit cannot use task and evidence contexts together.");
            if (value.ProcessingClaim is not null)
            {
                await AssertOwnedDocumentProcessingJobAsync(
                    connection, transaction, value, value.ProcessingClaim, cancellationToken);
                if (value.ProcessingClaim.JobType.Equals("BatchScanImport", StringComparison.Ordinal))
                {
                    captureCommit = ParseCaptureCommitIdentity(value, value.ProcessingClaim);
                    await LockCaptureCandidateAsync(connection, transaction, value.TenantId,
                        captureCommit.Value.SessionId, captureCommit.Value.CandidateOrdinal, cancellationToken);
                }
            }
            if (value.WorkflowContentContext is not null)
                workflowContentCommit = await LockWorkflowContentCommitAsync(
                    connection, transaction, value, value.WorkflowContentContext,
                    cancellationToken);
            if (value.EvidenceContentContext is not null)
                evidenceContentCommit = await LockWorkflowEvidenceContentCommitAsync(
                    connection, transaction, value, value.EvidenceContentContext,
                    cancellationToken);
            await EnsureStorageAsync(connection, transaction, value, cancellationToken);
            int versionNumber;
            if (value.IsNewDocument)
            {
                const string insertDocument = """
                    INSERT INTO documents
                        (document_id, tenant_id, room_id, folder_id, name, current_version_object_key, content_type, size_bytes,
                         status, created_by, row_version, document_type_id, document_type_code,
                         document_type_name, document_type_row_version, selected_workflow_id,
                         selected_workflow_version_number, created_at, updated_at)
                    VALUES (@document_id, @tenant_id, @room_id, @folder_id, @name, NULL, @content_type, @size_bytes,
                            'Active', @actor, 1, @document_type_id, @document_type_code,
                            @document_type_name, @document_type_row_version, @selected_workflow_id,
                            @selected_workflow_version_number, now(), now())
                    """;
                await using var command = new NpgsqlCommand(insertDocument, connection, transaction);
                AddDocumentParameters(command, value);
                await command.ExecuteNonQueryAsync(cancellationToken);
                if (value.Classification is not null)
                    await InsertClassificationAsync(connection, transaction, value, cancellationToken);
                versionNumber = 1;
            }
            else
            {
                const string lockDocument = """
                    SELECT current_version_id FROM documents
                    WHERE tenant_id = @tenant_id AND document_id = @document_id AND status = 'Active'
                    FOR UPDATE
                    """;
                await using var command = new NpgsqlCommand(lockDocument, connection, transaction);
                command.Parameters.AddWithValue("tenant_id", value.TenantId);
                command.Parameters.AddWithValue("document_id", value.DocumentId);
                var result = await command.ExecuteScalarAsync(cancellationToken);
                if (result is null) throw new KeyNotFoundException("Document was not found for this tenant.");
                if (value.ExpectedBaseVersionId is Guid expectedBaseVersionId &&
                    result is Guid currentVersionId && currentVersionId != expectedBaseVersionId)
                    throw new InvalidOperationException("DocumentVersionChanged");
                const string nextVersion = """
                    SELECT COALESCE(MAX(version_number), 0) + 1
                    FROM document_versions WHERE tenant_id = @tenant_id AND document_id = @document_id
                    """;
                await using var nextCommand = new NpgsqlCommand(nextVersion, connection, transaction);
                nextCommand.Parameters.AddWithValue("tenant_id", value.TenantId);
                nextCommand.Parameters.AddWithValue("document_id", value.DocumentId);
                versionNumber = Convert.ToInt32(await nextCommand.ExecuteScalarAsync(cancellationToken));
            }

            const string insertVersion = """
                INSERT INTO document_versions
                    (version_id, tenant_id, document_id, version_number, revision_number, state, comment, created_by, created_at)
                VALUES (@version_id, @tenant_id, @document_id, @version_number, 0, 'Committed', @comment, @actor, now())
                """;
            await using (var command = new NpgsqlCommand(insertVersion, connection, transaction))
            {
                command.Parameters.AddWithValue("version_id", value.VersionId);
                command.Parameters.AddWithValue("tenant_id", value.TenantId);
                command.Parameters.AddWithValue("document_id", value.DocumentId);
                command.Parameters.AddWithValue("version_number", versionNumber);
                command.Parameters.AddWithValue("comment", (object?)value.Comment ?? DBNull.Value);
                command.Parameters.AddWithValue("actor", value.ActorUserId);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var artifact in value.Artifacts)
            {
                await InsertObjectAndArtifactAsync(connection, transaction, value, artifact, cancellationToken);
            }

            foreach (var artifact in value.Artifacts.Where(a => a.PdfSourceArtifactId is not null))
            {
                if (!value.Artifacts.Any(a => a.ArtifactId == artifact.PdfSourceArtifactId) ||
                    !artifact.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Invalid pending PDF source.");
                await using var link = new NpgsqlCommand("""
                    INSERT INTO document_pdf_sources(tenant_id, document_id, pdf_artifact_id, source_artifact_id)
                    VALUES (@tenant, @document, @pdf, @source)
                    """, connection, transaction);
                link.Parameters.AddWithValue("tenant", value.TenantId);
                link.Parameters.AddWithValue("document", value.DocumentId);
                link.Parameters.AddWithValue("pdf", artifact.ArtifactId);
                link.Parameters.AddWithValue("source", artifact.PdfSourceArtifactId!.Value);
                await link.ExecuteNonQueryAsync(cancellationToken);
            }

            if (value.ContentItemChanges is { Count: > 0 })
            {
                if (value.ContentItemChanges.Count != value.Artifacts.Count ||
                    value.ContentItemChanges.Select(change => change.ContentItemId).Distinct().Count() != value.ContentItemChanges.Count ||
                    value.ContentItemChanges.Select(change => change.ArtifactId).Distinct().Count() != value.ContentItemChanges.Count)
                    throw new ArgumentException("Content item changes must map every artifact exactly once.");

                foreach (var change in value.ContentItemChanges)
                {
                    var artifact = value.Artifacts.SingleOrDefault(item => item.ArtifactId == change.ArtifactId)
                        ?? throw new ArgumentException("A content item change references an unknown artifact.");
                    await ApplyContentItemChangeAsync(
                        connection,
                        transaction,
                        value with
                        {
                            Artifacts = [artifact],
                            TargetContentItemId = change.ContentItemId,
                            ContentItemChanges = null
                        },
                        captureSnapshot: false,
                        cancellationToken: cancellationToken);
                }
            }
            else if (value.NewContentItems is { Count: > 0 })
            {
                foreach (var item in value.NewContentItems)
                {
                    var artifact = value.Artifacts.Single(x => x.ArtifactId == item.ArtifactId);
                    await ApplyContentItemChangeAsync(
                        connection,
                        transaction,
                        value with
                        {
                            Artifacts = [artifact],
                            TargetContentItemId = item.ContentItemId,
                            CreateContentItem = true,
                            NewContentItems = null
                        },
                        captureSnapshot: false,
                        cancellationToken: cancellationToken);
                }
            }
            else
            {
                await ApplyContentItemChangeAsync(
                    connection, transaction, value, captureSnapshot: false, cancellationToken: cancellationToken);
            }

            var aggregate = await CaptureSnapshotAndAggregateAsync(
                connection, transaction, value, cancellationToken);
            if (evidenceContentCommit is not null)
                await CommitWorkflowEvidenceContentAsync(connection, transaction, value,
                    value.EvidenceContentContext!, evidenceContentCommit, cancellationToken);

            const string updateDocument = """
                UPDATE documents SET current_version_id = @version_id, name = @name, content_type = @content_type,
                    size_bytes = @size_bytes, row_version = row_version + 1, updated_at = now()
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            await using (var command = new NpgsqlCommand(updateDocument, connection, transaction))
            {
                command.Parameters.AddWithValue("document_id", value.DocumentId);
                command.Parameters.AddWithValue("tenant_id", value.TenantId);
                command.Parameters.AddWithValue("name", value.DocumentName);
                command.Parameters.AddWithValue("content_type", aggregate.ContentType);
                command.Parameters.AddWithValue("size_bytes", aggregate.SizeBytes);
                command.Parameters.AddWithValue("version_id", value.VersionId);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            if (captureCommit is { } capture)
            {
                await CompleteCaptureCandidateAsync(connection, transaction, value.TenantId,
                    capture.SessionId, capture.CandidateOrdinal, value.DocumentId, cancellationToken);
                await InsertCaptureDocumentCreatedAuditAsync(connection, transaction, value, cancellationToken);
            }
            if (workflowContentCommit is { } workflowContext)
                await InsertWorkflowContentAddedAuditAsync(connection, transaction, value,
                    value.WorkflowContentContext!, workflowContext, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return await GetManifestAsync(value.TenantId, value.DocumentId, value.VersionId, cancellationToken)
            ?? throw new InvalidOperationException("Committed document manifest could not be loaded.");
    }

    private static async ValueTask<(Guid WorkflowInstanceId, Guid NodeId)>
        LockWorkflowContentCommitAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction,
            CommitDocumentVersionCommand value,
            WorkflowDocumentContentCommitContext context,
            CancellationToken cancellationToken)
    {
        if (context.WorkItemId == Guid.Empty || context.FileCount is < 1 or > 20
            || value.IsNewDocument || value.NewContentItems?.Count != context.FileCount)
            throw new ArgumentException(
                "Workflow supporting-file commits require a bounded existing-Document task context.");
        await using var command = new NpgsqlCommand("""
            SELECT workflow_instance_id, node_id
            FROM workflow_work_items
            WHERE tenant_id = @tenant AND work_item_id = @work_item
              AND document_id = @document AND status = 'Open'
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("work_item", context.WorkItemId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException(
                "The Workflow task is no longer open for supporting-file changes.");
        return (reader.GetGuid(0), reader.GetGuid(1));
    }

    private static async ValueTask InsertWorkflowContentAddedAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        CommitDocumentVersionCommand value,
        WorkflowDocumentContentCommitContext context,
        (Guid WorkflowInstanceId, Guid NodeId) workflowContext,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (
                @id, @tenant, @actor, @action, 'Document', @entity,
                true, NULL, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("actor", value.ActorUserId);
        command.Parameters.AddWithValue("action", AuditAction.DocumentContentItemAdded);
        command.Parameters.AddWithValue("entity", value.DocumentId.ToString());
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["documentId"] = value.DocumentId.ToString(),
                ["versionId"] = value.VersionId.ToString(),
                ["workflowInstanceId"] = workflowContext.WorkflowInstanceId.ToString(),
                ["workflowNodeId"] = workflowContext.NodeId.ToString(),
                ["workItemId"] = context.WorkItemId.ToString(),
                ["fileCount"] = context.FileCount.ToString()
            }));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<WorkflowEvidenceCommitLease>
        LockWorkflowEvidenceContentCommitAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction,
            CommitDocumentVersionCommand value,
            WorkflowEvidenceContentCommitContext context,
            CancellationToken cancellationToken)
    {
        var primary = value.Artifacts.Where(artifact =>
            artifact.ArtifactType == DocumentArtifactType.Original).ToArray();
        if (context.EvidenceRequirementId == Guid.Empty || context.ContentItemId == Guid.Empty
            || context.ExpectedRequirementRowVersion < 1 || value.IsNewDocument
            || context.ExternalRequestId == Guid.Empty
            || string.IsNullOrWhiteSpace(context.SubmissionIdempotencyKey)
            || context.SubmissionIdempotencyKey.Trim().Length is < 8 or > 200
            || !value.CreateContentItem || value.TargetContentItemId != context.ContentItemId
            || primary.Length != 1 || value.Artifacts.Count != 1
            || context.ArrivalChannel != "ExternalRequest")
            throw new ArgumentException(
                "Workflow evidence commits require one bounded new content item and an evidence context.");

        long externalRequestRowVersion;
        Guid requestWorkflowInstanceId;
        Guid requestNodeId;
        await using (var request = new NpgsqlCommand("""
            SELECT row_version, workflow_instance_id, node_id
            FROM workflow_external_requests
            WHERE tenant_id = @tenant AND document_id = @document
              AND external_request_id = @request
              AND participant_id IS NOT DISTINCT FROM @participant
              AND workflow_external_invitation_access(workflow_external_requests)
              AND ((evidence_requirement_id=@evidence AND request_kind IN ('Evidence','Correction'))
                OR (request_payload_json->>'setupVersion'='1'
                  AND request_payload_json->'permissions'->>'uploadRequestedDocuments'='true'
                  AND EXISTS(SELECT 1 FROM jsonb_each_text(request_payload_json->'evidenceRequirements') binding WHERE binding.value=@evidence::text)
                  AND EXISTS(SELECT 1 FROM workflow_instances i WHERE i.tenant_id=@tenant AND i.workflow_instance_id=workflow_external_requests.workflow_instance_id
                    AND i.status='Running' AND i.current_node_id=workflow_external_requests.node_id AND i.current_iteration::text=request_payload_json->>'iteration')))
              AND state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
              AND expires_at > now()
            FOR UPDATE
            """, connection, transaction))
        {
            request.Parameters.AddWithValue("tenant", value.TenantId);
            request.Parameters.AddWithValue("document", value.DocumentId);
            request.Parameters.AddWithValue("request", context.ExternalRequestId);
            request.Parameters.AddWithValue("evidence", context.EvidenceRequirementId);
            request.Parameters.Add("participant", NpgsqlDbType.Uuid).Value =
                (object?)context.SuppliedByParticipantId ?? DBNull.Value;
            await using var requestReader = await request.ExecuteReaderAsync(cancellationToken);
            if (!await requestReader.ReadAsync(cancellationToken))
                throw new WorkflowEvidenceContentCommitException("ExternalRequestChanged",
                    "The external evidence request is closed, expired, or no longer matches this upload.");
            externalRequestRowVersion = requestReader.GetInt64(0);
            requestWorkflowInstanceId = requestReader.GetGuid(1);
            requestNodeId = requestReader.GetGuid(2);
        }

        await using var command = new NpgsqlCommand("""
            SELECT requirement.workflow_instance_id, requirement.definition_node_id,
                   requirement.minimum_file_count, requirement.maximum_file_count,
                   requirement.accepted_media_types_json::text,
                   requirement.maximum_file_size_bytes, requirement.row_version,
                   (SELECT count(*)::integer FROM workflow_evidence_files file
                    WHERE file.tenant_id = requirement.tenant_id
                      AND file.evidence_requirement_id = requirement.evidence_requirement_id
                      AND file.review_state <> 'Superseded')
            FROM workflow_evidence_requirements requirement
            WHERE requirement.tenant_id = @tenant
              AND requirement.document_id = @document
              AND requirement.evidence_requirement_id = @evidence
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("evidence", context.EvidenceRequirementId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new WorkflowEvidenceContentCommitException("EvidenceRequirementNotFound",
                "The tenant-scoped evidence requirement is unavailable for this content commit.");
        Guid? requirementWorkflowInstanceId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
        var lease = new WorkflowEvidenceCommitLease(
            context.ExternalRequestId, externalRequestRowVersion,
            requestWorkflowInstanceId, requestNodeId,
            reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetInt32(2),
            reader.GetInt32(3), reader.GetInt64(6), reader.GetInt32(7),
            context.SubmissionIdempotencyKey.Trim());
        var acceptedMediaTypes = JsonSerializer.Deserialize<string[]>(reader.GetString(4)) ?? [];
        long? maximumFileSize = reader.IsDBNull(5) ? null : reader.GetInt64(5);
        await reader.DisposeAsync();

        if (requirementWorkflowInstanceId != requestWorkflowInstanceId)
            throw new WorkflowEvidenceContentCommitException("ExternalRequestChanged",
                "The external request no longer belongs to the evidence requirement's Workflow instance.");

        if (lease.RowVersion != context.ExpectedRequirementRowVersion)
            throw new WorkflowEvidenceContentCommitException("EvidenceRequirementChanged",
                "The evidence requirement changed before the immutable file could be committed.");
        if (lease.ExistingFileCount >= lease.MaximumFileCount)
            throw new WorkflowEvidenceContentCommitException("EvidenceFileLimitReached",
                "The evidence requirement already contains its maximum number of files.");
        if (acceptedMediaTypes.Length > 0 && !acceptedMediaTypes.Contains(
                primary[0].MediaType, StringComparer.OrdinalIgnoreCase))
            throw new WorkflowEvidenceContentCommitException("EvidenceMediaTypeRejected",
                "The evidence policy does not accept this content type.");
        if (maximumFileSize is { } maximumBytes
            && primary[0].StoredObject.PlaintextSizeBytes > maximumBytes)
            throw new WorkflowEvidenceContentCommitException("EvidenceFileTooLarge",
                "The evidence file exceeds the configured size policy.");
        if (context.SuppliedByParticipantId is { } participantId)
        {
            await using var participant = new NpgsqlCommand("""
                SELECT 1 FROM workflow_document_participants
                WHERE tenant_id = @tenant AND document_id = @document
                  AND participant_id = @participant
                """, connection, transaction);
            participant.Parameters.AddWithValue("tenant", value.TenantId);
            participant.Parameters.AddWithValue("document", value.DocumentId);
            participant.Parameters.AddWithValue("participant", participantId);
            if (await participant.ExecuteScalarAsync(cancellationToken) is null)
                throw new WorkflowEvidenceContentCommitException("EvidenceParticipantInvalid",
                    "The evidence supplier does not belong to this Document.");
        }
        return lease;
    }

    private static async ValueTask CommitWorkflowEvidenceContentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        CommitDocumentVersionCommand value,
        WorkflowEvidenceContentCommitContext context,
        WorkflowEvidenceCommitLease lease,
        CancellationToken cancellationToken)
    {
        Guid itemVersionId;
        string plaintextSha256;
        await using (var version = new NpgsqlCommand("""
            SELECT item_version_id, plaintext_sha256
            FROM document_content_item_versions
            WHERE tenant_id = @tenant AND document_id = @document
              AND document_version_id = @version AND content_item_id = @content
            """, connection, transaction))
        {
            version.Parameters.AddWithValue("tenant", value.TenantId);
            version.Parameters.AddWithValue("document", value.DocumentId);
            version.Parameters.AddWithValue("version", value.VersionId);
            version.Parameters.AddWithValue("content", context.ContentItemId);
            await using var reader = await version.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException(
                    "The committed immutable evidence version could not be resolved.");
            itemVersionId = reader.GetGuid(0);
            plaintextSha256 = reader.GetString(1);
        }

        var evidenceFileId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_evidence_files (
                evidence_file_id, tenant_id, evidence_requirement_id, document_id,
                content_item_id, item_version_id, supplied_by_participant_id,
                arrival_channel, plaintext_sha256, malware_scan_state,
                processing_results_json, review_state)
            VALUES (@id, @tenant, @evidence, @document, @content, @item_version,
                @participant, @channel, @sha, 'Pending', '{}'::jsonb, 'Pending')
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", evidenceFileId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("evidence", context.EvidenceRequirementId);
            insert.Parameters.AddWithValue("document", value.DocumentId);
            insert.Parameters.AddWithValue("content", context.ContentItemId);
            insert.Parameters.AddWithValue("item_version", itemVersionId);
            insert.Parameters.Add("participant", NpgsqlDbType.Uuid).Value =
                (object?)context.SuppliedByParticipantId ?? DBNull.Value;
            insert.Parameters.AddWithValue("channel", context.ArrivalChannel);
            insert.Parameters.AddWithValue("sha", plaintextSha256);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var enqueue = new NpgsqlCommand("""
            INSERT INTO workflow_evidence_processing_jobs (
                evidence_processing_job_id, tenant_id, document_id,
                evidence_requirement_id, evidence_file_id)
            VALUES (@id, @tenant, @document, @evidence, @file)
            """, connection, transaction))
        {
            enqueue.Parameters.AddWithValue("id", Guid.NewGuid());
            enqueue.Parameters.AddWithValue("tenant", value.TenantId);
            enqueue.Parameters.AddWithValue("document", value.DocumentId);
            enqueue.Parameters.AddWithValue("evidence", context.EvidenceRequirementId);
            enqueue.Parameters.AddWithValue("file", evidenceFileId);
            await enqueue.ExecuteNonQueryAsync(cancellationToken);
        }
        var nextState = lease.ExistingFileCount + 1 >= lease.MinimumFileCount
            ? "Received" : "Waiting";
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_evidence_requirements
            SET state = @state, row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND document_id = @document
              AND evidence_requirement_id = @evidence AND row_version = @row_version
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("state", nextState);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("document", value.DocumentId);
            update.Parameters.AddWithValue("evidence", context.EvidenceRequirementId);
            update.Parameters.AddWithValue("row_version", lease.RowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new WorkflowEvidenceContentCommitException("EvidenceRequirementChanged",
                    "The evidence requirement changed during its content commit.");
        }
        await using (var projection = new NpgsqlCommand("""
            INSERT INTO workflow_search_projection_events (
                projection_event_id, tenant_id, document_id, event_type,
                source_id, source_version, payload_json)
            VALUES (@id, @tenant, @document, 'EvidenceChanged',
                @evidence, @source_version, '{}'::jsonb)
            ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING
            """, connection, transaction))
        {
            projection.Parameters.AddWithValue("id", Guid.NewGuid());
            projection.Parameters.AddWithValue("tenant", value.TenantId);
            projection.Parameters.AddWithValue("document", value.DocumentId);
            projection.Parameters.AddWithValue("evidence", context.EvidenceRequirementId);
            projection.Parameters.AddWithValue("source_version", lease.RowVersion + 1);
            await projection.ExecuteNonQueryAsync(cancellationToken);
        }
        await CommitExternalEvidenceRequestAsync(connection, transaction, value, lease,
            nextState == "Received", cancellationToken);
        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action, 'WorkflowEvidenceFile', @entity,
                true, @metadata, now())
            """, connection, transaction);
        audit.Parameters.AddWithValue("id", Guid.NewGuid());
        audit.Parameters.AddWithValue("tenant", value.TenantId);
        audit.Parameters.AddWithValue("actor", value.ActorUserId);
        audit.Parameters.AddWithValue("action", AuditAction.WorkflowEvidenceFileLinked);
        audit.Parameters.AddWithValue("entity", evidenceFileId.ToString());
        audit.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["documentId"] = value.DocumentId.ToString(),
                ["workflowInstanceId"] = lease.WorkflowInstanceId.ToString(),
                ["nodeId"] = (context.NodeId ?? lease.DefinitionNodeId)?.ToString() ?? string.Empty,
                ["evidenceRequirementId"] = context.EvidenceRequirementId.ToString(),
                ["itemVersionId"] = itemVersionId.ToString(),
                ["arrivalChannel"] = context.ArrivalChannel,
                ["state"] = nextState
            }));
        await audit.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask CommitExternalEvidenceRequestAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        CommitDocumentVersionCommand value, WorkflowEvidenceCommitLease lease,
        bool minimumSatisfied, CancellationToken cancellationToken)
    {
        // Combined requests require an explicit final submission of all selected items.
        await using (var configured = new NpgsqlCommand("SELECT request_payload_json->>'setupVersion'='1' FROM workflow_external_requests WHERE tenant_id=@tenant AND external_request_id=@request",connection,transaction))
        {
            configured.Parameters.AddWithValue("tenant",value.TenantId); configured.Parameters.AddWithValue("request",lease.ExternalRequestId);
            if(await configured.ExecuteScalarAsync(cancellationToken) is true) minimumSatisfied=false;
        }
        if (minimumSatisfied)
        {
            await using var submission = new NpgsqlCommand("""
                INSERT INTO workflow_external_request_submissions (
                    external_request_submission_id, tenant_id, external_request_id,
                    idempotency_hash, submission_json)
                VALUES (@id, @tenant, @request, @hash, '{}'::jsonb)
                ON CONFLICT (tenant_id, external_request_id, idempotency_hash) DO NOTHING
                """, connection, transaction);
            submission.Parameters.AddWithValue("id", Guid.NewGuid());
            submission.Parameters.AddWithValue("tenant", value.TenantId);
            submission.Parameters.AddWithValue("request", lease.ExternalRequestId);
            submission.Parameters.AddWithValue("hash", Sha256(lease.SubmissionIdempotencyKey));
            await submission.ExecuteNonQueryAsync(cancellationToken);
        }

        var targetState = minimumSatisfied ? "Completed" : "PartiallyCompleted";
        long nextVersion;
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_external_requests
            SET state = @state,
                completed_at = CASE WHEN @completed
                    THEN COALESCE(completed_at, now()) ELSE completed_at END,
                protected_capability = CASE WHEN @completed
                    THEN '' ELSE protected_capability END,
                updated_at = now(),
                row_version = CASE WHEN state = @state THEN row_version ELSE row_version + 1 END
            WHERE tenant_id = @tenant AND document_id = @document
              AND external_request_id = @request AND row_version = @row_version
              AND state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
            RETURNING row_version
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("state", targetState);
            update.Parameters.AddWithValue("completed", minimumSatisfied);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("document", value.DocumentId);
            update.Parameters.AddWithValue("request", lease.ExternalRequestId);
            update.Parameters.AddWithValue("row_version", lease.ExternalRequestRowVersion);
            nextVersion = (long)(await update.ExecuteScalarAsync(cancellationToken)
                ?? throw new WorkflowEvidenceContentCommitException("ExternalRequestChanged",
                    "The external request changed during its evidence content commit."));
        }
        await using (var projection = new NpgsqlCommand("""
            INSERT INTO workflow_search_projection_events (
                projection_event_id, tenant_id, document_id, event_type,
                source_id, source_version, payload_json)
            VALUES (@id, @tenant, @document, 'ExternalRequestChanged',
                @request, @source_version, '{}'::jsonb)
            ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING
            """, connection, transaction))
        {
            projection.Parameters.AddWithValue("id", Guid.NewGuid());
            projection.Parameters.AddWithValue("tenant", value.TenantId);
            projection.Parameters.AddWithValue("document", value.DocumentId);
            projection.Parameters.AddWithValue("request", lease.ExternalRequestId);
            projection.Parameters.AddWithValue("source_version", nextVersion);
            await projection.ExecuteNonQueryAsync(cancellationToken);
        }
        if (!minimumSatisfied) return;

        await using var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action,
                'WorkflowExternalRequest', @entity, true, @metadata, now())
            """, connection, transaction);
        audit.Parameters.AddWithValue("id", Guid.NewGuid());
        audit.Parameters.AddWithValue("tenant", value.TenantId);
        audit.Parameters.AddWithValue("actor", value.ActorUserId);
        audit.Parameters.AddWithValue("action", AuditAction.WorkflowExternalRequestCompleted);
        audit.Parameters.AddWithValue("entity", lease.ExternalRequestId.ToString());
        audit.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["documentId"] = value.DocumentId.ToString(),
                ["workflowInstanceId"] = lease.WorkflowInstanceId.ToString(),
                ["nodeId"] = lease.RequestNodeId.ToString(),
                ["idempotentSubmission"] = "True",
                ["informationFieldCount"] = "0"
            }));
        await audit.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask AssertOwnedDocumentProcessingJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CommitDocumentVersionCommand value,
        DocumentProcessingWriteClaim claim, CancellationToken cancellationToken)
    {
        if (claim.JobType.Equals("BatchScanImport", StringComparison.Ordinal))
        {
            var markerPrefix = Guid.TryParse(claim.MetadataValue, out var sessionId)
                ? $"Created automatically from capture session {sessionId:N}, candidate "
                : string.Empty;
            var markerSuffix = value.Comment is not null && value.Comment.StartsWith(markerPrefix, StringComparison.Ordinal)
                ? value.Comment[markerPrefix.Length..]
                : string.Empty;
            if (!claim.MetadataKey.Equals("captureSessionId", StringComparison.Ordinal) ||
                markerPrefix.Length == 0 || !value.IsNewDocument || !markerSuffix.EndsWith(".", StringComparison.Ordinal) ||
                !int.TryParse(markerSuffix[..^1], out var candidateOrdinal) || candidateOrdinal < 1)
                throw new ArgumentException("The capture processing claim does not match this document commit.");
        }
        await using var command = new NpgsqlCommand("""
            UPDATE document_processing_jobs
            SET lease_expires_at = now() + interval '30 minutes', updated_at = now()
            WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
              AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
              AND job_type = @job_type AND metadata_json ->> @metadata_key = @metadata_value
            RETURNING 1
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("job_id", claim.JobId);
        command.Parameters.AddWithValue("lease_id", claim.LeaseId);
        command.Parameters.AddWithValue("attempt", claim.Attempt);
        command.Parameters.AddWithValue("job_type", claim.JobType);
        command.Parameters.AddWithValue("metadata_key", claim.MetadataKey);
        command.Parameters.AddWithValue("metadata_value", claim.MetadataValue);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new InvalidOperationException("The document-processing lease is no longer owned by this attempt.");
    }

    private static (Guid SessionId, int CandidateOrdinal) ParseCaptureCommitIdentity(
        CommitDocumentVersionCommand value, DocumentProcessingWriteClaim claim)
    {
        var sessionId = Guid.Parse(claim.MetadataValue);
        var markerPrefix = $"Created automatically from capture session {sessionId:N}, candidate ";
        return (sessionId, int.Parse(value.Comment![markerPrefix.Length..^1]));
    }

    private static async ValueTask LockCaptureCandidateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid sessionId,
        int candidateOrdinal, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 1
            FROM capture_document_candidates AS candidate
            JOIN capture_sessions AS session
              ON session.tenant_id = candidate.tenant_id AND session.session_id = candidate.session_id
            WHERE candidate.tenant_id = @tenant AND candidate.session_id = @session
              AND candidate.ordinal = @ordinal AND candidate.status = 'Detected'
              AND candidate.document_id IS NULL AND session.status = 'Processing'
            FOR UPDATE OF candidate
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new InvalidOperationException("The capture candidate is no longer available for document creation.");
    }

    private static async ValueTask CompleteCaptureCandidateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid sessionId,
        int candidateOrdinal, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE capture_document_candidates
            SET status = 'Completed', document_id = @document, updated_at = now()
            WHERE tenant_id = @tenant AND session_id = @session AND ordinal = @ordinal
              AND status = 'Detected' AND document_id IS NULL
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("document", documentId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The capture candidate could not be linked to its committed document.");
    }

    private static async ValueTask InsertCaptureDocumentCreatedAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CommitDocumentVersionCommand value,
        CancellationToken cancellationToken)
    {
        var claim = value.ProcessingClaim!;
        var (sessionId, candidateOrdinal) = ParseCaptureCommitIdentity(value, claim);
        var metadata = new Dictionary<string, string>
        {
            ["captureSessionId"] = sessionId.ToString(),
            ["candidateOrdinal"] = candidateOrdinal.ToString(),
            ["documentTypeId"] = value.Classification?.DocumentTypeId.ToString() ?? string.Empty,
            ["documentTypeCode"] = value.Classification?.DocumentTypeCode ?? string.Empty,
            ["pageCount"] = value.Artifacts.Count(artifact =>
                artifact.ArtifactType == DocumentArtifactType.Original).ToString(),
            ["destinationFolderId"] = value.FolderId?.ToString() ?? string.Empty,
            ["versionId"] = value.VersionId.ToString(),
            ["processingAttempt"] = claim.Attempt.ToString()
        };
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (
                @id, @tenant, @actor, @action, 'Document', @entity,
                true, NULL, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("actor", value.ActorUserId);
        command.Parameters.AddWithValue("action", AuditAction.DocumentCreated);
        command.Parameters.AddWithValue("entity", value.DocumentId.ToString());
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask EnsureStorageAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CommitDocumentVersionCommand value, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO storage_locations
                (tenant_id, storage_id, display_name, provider_type, status, is_default, metadata_json, created_at, updated_at)
            SELECT @tenant_id, @storage_id, @display_name, @provider_type, 'Active',
                   NOT EXISTS (SELECT 1 FROM storage_locations WHERE tenant_id = @tenant_id AND is_default), '{}'::jsonb, now(), now()
            ON CONFLICT (tenant_id, storage_id) DO UPDATE
                SET display_name = EXCLUDED.display_name, provider_type = EXCLUDED.provider_type, updated_at = now()
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("storage_id", value.Artifacts[0].StoredObject.StorageId);
        command.Parameters.AddWithValue("display_name", value.StorageDisplayName);
        command.Parameters.AddWithValue("provider_type", value.StorageProviderType);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertObjectAndArtifactAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CommitDocumentVersionCommand value, CommitDocumentArtifact artifact, CancellationToken cancellationToken)
    {
        const string objectSql = """
            INSERT INTO storage_objects
                (object_id, tenant_id, storage_id, object_key, plaintext_size_bytes, ciphertext_size_bytes,
                 plaintext_sha256, encryption_algorithm, encryption_key_id, encryption_chunk_size, status, created_at)
            VALUES (@object_id, @tenant_id, @storage_id, @object_key, @plain_size, @cipher_size,
                    @sha256, @algorithm, @key_id, @chunk_size, 'Available', now())
            """;
        await using (var command = new NpgsqlCommand(objectSql, connection, transaction))
        {
            command.Parameters.AddWithValue("object_id", artifact.StoredObject.ObjectId);
            command.Parameters.AddWithValue("tenant_id", value.TenantId);
            command.Parameters.AddWithValue("storage_id", artifact.StoredObject.StorageId);
            command.Parameters.AddWithValue("object_key", artifact.StoredObject.ObjectKey);
            command.Parameters.AddWithValue("plain_size", artifact.StoredObject.PlaintextSizeBytes);
            command.Parameters.AddWithValue("cipher_size", artifact.StoredObject.CiphertextSizeBytes);
            command.Parameters.AddWithValue("sha256", artifact.StoredObject.PlaintextSha256);
            command.Parameters.AddWithValue("algorithm", artifact.StoredObject.EncryptionAlgorithm);
            command.Parameters.AddWithValue("key_id", artifact.StoredObject.EncryptionKeyId);
            command.Parameters.AddWithValue("chunk_size", artifact.StoredObject.EncryptionChunkSize);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        const string artifactSql = """
            INSERT INTO document_artifacts
                (artifact_id, tenant_id, document_id, version_id, object_id, artifact_type, page_number,
                 ordinal, generation, original_file_name, media_type, supersedes_artifact_id, created_by, created_at)
            VALUES (@artifact_id, @tenant_id, @document_id, @version_id, @object_id, @artifact_type, @page_number,
                    @ordinal, @generation, @file_name, @media_type, @supersedes, @actor, now())
            """;
        await using var artifactCommand = new NpgsqlCommand(artifactSql, connection, transaction);
        artifactCommand.Parameters.AddWithValue("artifact_id", artifact.ArtifactId);
        artifactCommand.Parameters.AddWithValue("tenant_id", value.TenantId);
        artifactCommand.Parameters.AddWithValue("document_id", value.DocumentId);
        artifactCommand.Parameters.AddWithValue("version_id", value.VersionId);
        artifactCommand.Parameters.AddWithValue("object_id", artifact.StoredObject.ObjectId);
        artifactCommand.Parameters.AddWithValue("artifact_type", artifact.ArtifactType.ToString());
        artifactCommand.Parameters.AddWithValue("page_number", (object?)artifact.PageNumber ?? DBNull.Value);
        artifactCommand.Parameters.AddWithValue("ordinal", artifact.Ordinal);
        artifactCommand.Parameters.AddWithValue("generation", artifact.Generation);
        artifactCommand.Parameters.AddWithValue("file_name", artifact.OriginalFileName);
        artifactCommand.Parameters.AddWithValue("media_type", artifact.MediaType);
        artifactCommand.Parameters.AddWithValue("supersedes", (object?)artifact.SupersedesArtifactId ?? DBNull.Value);
        artifactCommand.Parameters.AddWithValue("actor", value.ActorUserId);
        await artifactCommand.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<DocumentContentAggregate> ApplyContentItemChangeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CommitDocumentVersionCommand value,
        bool captureSnapshot,
        CancellationToken cancellationToken)
    {
        var primary = value.Artifacts.FirstOrDefault(x => x.ArtifactType == DocumentArtifactType.Original)
            ?? value.Artifacts[0];
        Guid contentItemId;

        if (value.CreateContentItem)
        {
            contentItemId = value.TargetContentItemId ?? Guid.NewGuid();
            const string insertItem = """
                INSERT INTO document_content_items (
                    content_item_id, tenant_id, document_id, ordinal, current_item_version_id,
                    status, created_by, row_version, created_at, updated_at
                )
                SELECT @content_item_id, @tenant_id, @document_id,
                       COALESCE(MAX(ordinal), -1) + 1, NULL,
                       'Active', @actor, 1, now(), now()
                FROM document_content_items
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            await using var insert = new NpgsqlCommand(insertItem, connection, transaction);
            insert.Parameters.AddWithValue("content_item_id", contentItemId);
            insert.Parameters.AddWithValue("tenant_id", value.TenantId);
            insert.Parameters.AddWithValue("document_id", value.DocumentId);
            insert.Parameters.AddWithValue("actor", value.ActorUserId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            const string selectItem = """
                SELECT content_item_id
                FROM document_content_items
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND status = 'Active'
                  AND (@content_item_id IS NULL OR content_item_id = @content_item_id)
                ORDER BY ordinal, content_item_id
                LIMIT 1
                FOR UPDATE
                """;
            await using var select = new NpgsqlCommand(selectItem, connection, transaction);
            select.Parameters.AddWithValue("tenant_id", value.TenantId);
            select.Parameters.AddWithValue("document_id", value.DocumentId);
            select.Parameters.AddWithValue(
                "content_item_id",
                NpgsqlDbType.Uuid,
                (object?)value.TargetContentItemId ?? DBNull.Value);
            var selected = await select.ExecuteScalarAsync(cancellationToken);
            if (selected is null)
            {
                throw new KeyNotFoundException("The selected document content item was not found.");
            }
            contentItemId = (Guid)selected;
        }

        if (value.CreateContentItem && primary.EmailSourceArtifactId is Guid emailSource && primary.EmailAttachmentIndex is int emailIndex)
        {
            await using var link = new NpgsqlCommand("""
                INSERT INTO document_email_attachments(tenant_id,document_id,content_item_id,source_artifact_id,attachment_index)
                SELECT @tenant,@document,@item,artifact_id,@index FROM document_artifacts
                WHERE tenant_id=@tenant AND document_id=@document AND artifact_id=@source
                """, connection, transaction);
            link.Parameters.AddWithValue("tenant", value.TenantId); link.Parameters.AddWithValue("document", value.DocumentId);
            link.Parameters.AddWithValue("item", contentItemId); link.Parameters.AddWithValue("source", emailSource); link.Parameters.AddWithValue("index", emailIndex);
            if (await link.ExecuteNonQueryAsync(cancellationToken) != 1) throw new InvalidOperationException("Email source not found in this document.");
        }

        // Keep the source independently of version-history retention. Subsequent PDF saves inherit it.
        if (primary.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            const string linkSource = """
                INSERT INTO document_pdf_sources(tenant_id, document_id, pdf_artifact_id, source_artifact_id)
                SELECT ci.tenant_id, ci.document_id, @pdf,
                    COALESCE(ps.source_artifact_id, previous.artifact_id)
                FROM document_content_items ci
                JOIN document_content_item_versions previous ON previous.tenant_id=ci.tenant_id
                    AND previous.item_version_id=ci.current_item_version_id
                LEFT JOIN document_pdf_sources ps ON ps.tenant_id=ci.tenant_id AND ps.pdf_artifact_id=previous.artifact_id
                WHERE ci.tenant_id=@tenant AND ci.document_id=@document AND ci.content_item_id=@item
                    AND (ps.source_artifact_id IS NOT NULL OR lower(previous.name) ~ '\.(jpg|jpeg|png|bmp|gif|webp|tif|tiff|msg|eml)$')
                ON CONFLICT DO NOTHING
                """;
            await using var link = new NpgsqlCommand(linkSource, connection, transaction);
            link.Parameters.AddWithValue("tenant", value.TenantId);
            link.Parameters.AddWithValue("document", value.DocumentId);
            link.Parameters.AddWithValue("item", contentItemId);
            link.Parameters.AddWithValue("pdf", primary.ArtifactId);
            await link.ExecuteNonQueryAsync(cancellationToken);
        }

        const string nextItemVersion = """
            SELECT COALESCE(MAX(version_number), 0) + 1
            FROM document_content_item_versions
            WHERE tenant_id = @tenant_id AND content_item_id = @content_item_id
            """;
        int itemVersionNumber;
        await using (var next = new NpgsqlCommand(nextItemVersion, connection, transaction))
        {
            next.Parameters.AddWithValue("tenant_id", value.TenantId);
            next.Parameters.AddWithValue("content_item_id", contentItemId);
            itemVersionNumber = Convert.ToInt32(await next.ExecuteScalarAsync(cancellationToken));
        }

        var itemVersionId = Guid.NewGuid();
        const string insertItemVersion = """
            INSERT INTO document_content_item_versions (
                item_version_id, tenant_id, document_id, content_item_id,
                document_version_id, artifact_id, version_number, name, media_type,
                size_bytes, plaintext_sha256, created_by, created_at
            )
            VALUES (
                @item_version_id, @tenant_id, @document_id, @content_item_id,
                @document_version_id, @artifact_id, @version_number, @name, @media_type,
                @size_bytes, @sha256, @actor, now()
            )
            """;
        await using (var insertVersion = new NpgsqlCommand(insertItemVersion, connection, transaction))
        {
            insertVersion.Parameters.AddWithValue("item_version_id", itemVersionId);
            insertVersion.Parameters.AddWithValue("tenant_id", value.TenantId);
            insertVersion.Parameters.AddWithValue("document_id", value.DocumentId);
            insertVersion.Parameters.AddWithValue("content_item_id", contentItemId);
            insertVersion.Parameters.AddWithValue("document_version_id", value.VersionId);
            insertVersion.Parameters.AddWithValue("artifact_id", primary.ArtifactId);
            insertVersion.Parameters.AddWithValue("version_number", itemVersionNumber);
            insertVersion.Parameters.AddWithValue("name", primary.OriginalFileName);
            insertVersion.Parameters.AddWithValue("media_type", primary.MediaType);
            insertVersion.Parameters.AddWithValue("size_bytes", primary.StoredObject.PlaintextSizeBytes);
            insertVersion.Parameters.AddWithValue("sha256", primary.StoredObject.PlaintextSha256);
            insertVersion.Parameters.AddWithValue("actor", value.ActorUserId);
            await insertVersion.ExecuteNonQueryAsync(cancellationToken);
        }

        const string updateItem = """
            UPDATE document_content_items
            SET current_item_version_id = @item_version_id,
                row_version = row_version + 1,
                updated_at = now()
            WHERE tenant_id = @tenant_id
              AND document_id = @document_id
              AND content_item_id = @content_item_id
            """;
        await using (var update = new NpgsqlCommand(updateItem, connection, transaction))
        {
            update.Parameters.AddWithValue("item_version_id", itemVersionId);
            update.Parameters.AddWithValue("tenant_id", value.TenantId);
            update.Parameters.AddWithValue("document_id", value.DocumentId);
            update.Parameters.AddWithValue("content_item_id", contentItemId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        return captureSnapshot
            ? await CaptureSnapshotAndAggregateAsync(connection, transaction, value, cancellationToken)
            : new DocumentContentAggregate(0, value.ContentType);
    }

    private static async ValueTask<DocumentContentAggregate> CaptureSnapshotAndAggregateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CommitDocumentVersionCommand value,
        CancellationToken cancellationToken)
    {
        const string insertSnapshot = """
            INSERT INTO document_revision_content_items (
                tenant_id, document_id, document_version_id,
                content_item_id, item_version_id, ordinal
            )
            SELECT tenant_id, document_id, @document_version_id,
                   content_item_id, current_item_version_id, ordinal
            FROM document_content_items
            WHERE tenant_id = @tenant_id
              AND document_id = @document_id
              AND status = 'Active'
              AND current_item_version_id IS NOT NULL
            ORDER BY ordinal, content_item_id
            """;
        await using (var snapshot = new NpgsqlCommand(insertSnapshot, connection, transaction))
        {
            snapshot.Parameters.AddWithValue("document_version_id", value.VersionId);
            snapshot.Parameters.AddWithValue("tenant_id", value.TenantId);
            snapshot.Parameters.AddWithValue("document_id", value.DocumentId);
            await snapshot.ExecuteNonQueryAsync(cancellationToken);
        }

        const string aggregateSql = """
            SELECT COALESCE(SUM(civ.size_bytes), 0),
                   CASE
                       WHEN count(*) > 1 THEN 'application/vnd.contentverse.compound-document+json'
                       ELSE COALESCE(MAX(civ.media_type), 'application/octet-stream')
                   END
            FROM document_content_items ci
            JOIN document_content_item_versions civ
              ON civ.tenant_id = ci.tenant_id
             AND civ.content_item_id = ci.content_item_id
             AND civ.item_version_id = ci.current_item_version_id
            WHERE ci.tenant_id = @tenant_id
              AND ci.document_id = @document_id
              AND ci.status = 'Active'
            """;
        await using var aggregate = new NpgsqlCommand(aggregateSql, connection, transaction);
        aggregate.Parameters.AddWithValue("tenant_id", value.TenantId);
        aggregate.Parameters.AddWithValue("document_id", value.DocumentId);
        await using var reader = await aggregate.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("Document content aggregate could not be calculated.");
        }
        return new DocumentContentAggregate(reader.GetInt64(0), reader.GetString(1));
    }

    private static async ValueTask InsertClassificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CommitDocumentVersionCommand value,
        CancellationToken cancellationToken)
    {
        var classification = value.Classification!;
        if (value.RoomId is not Guid roomId)
            throw new DocumentMetadataValidationException("A room is required for document classification.");

        await using (var availability = new NpgsqlCommand("""
            SELECT 1
            FROM document_types t
            WHERE t.tenant_id = @tenant
              AND t.document_type_id = @document_type_id
              AND t.lifecycle_status = 'Active'
              AND t.row_version = @row_version
              AND (
                    t.room_scope = 'AllRooms'
                    OR (
                        t.room_scope = 'SelectedRooms'
                        AND EXISTS (
                            SELECT 1 FROM document_type_rooms r
                            WHERE r.document_type_id = t.document_type_id
                              AND r.room_id = @room
                        )
                    )
              )
            FOR SHARE
            """, connection, transaction))
        {
            availability.Parameters.AddWithValue("tenant", value.TenantId);
            availability.Parameters.AddWithValue("document_type_id", classification.DocumentTypeId);
            availability.Parameters.AddWithValue("row_version", classification.DocumentTypeRowVersion);
            availability.Parameters.AddWithValue("room", roomId);
            if (await availability.ExecuteScalarAsync(cancellationToken) is null)
                throw new DocumentMetadataValidationException(
                    "The selected Document Type changed or is no longer available in this room. Refresh and try again.");
        }

        foreach (var metadata in classification.Metadata)
        {
            var valueJson = metadata.ValueJson;
            var normalizedHash = metadata.NormalizedValueHash;
            if (metadata.FieldType == "AutoSequence" && !string.IsNullOrWhiteSpace(valueJson) &&
                (!long.TryParse(valueJson, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var reservedSequence) || reservedSequence <= 0))
                throw new DocumentMetadataValidationException(
                    "Reserved auto-sequence values must be positive whole numbers.");
            if (metadata.FieldType == "AutoSequence" && string.IsNullOrWhiteSpace(valueJson))
            {
                await using var sequence = new NpgsqlCommand("""
                    INSERT INTO document_type_sequences (
                        tenant_id, document_type_id, field_id, next_value)
                    VALUES (@tenant, @document_type_id, @field_id, 2)
                    ON CONFLICT (tenant_id, document_type_id, field_id) DO UPDATE
                    SET next_value = document_type_sequences.next_value + 1
                    RETURNING next_value - 1
                    """, connection, transaction);
                sequence.Parameters.AddWithValue("tenant", value.TenantId);
                sequence.Parameters.AddWithValue("document_type_id", classification.DocumentTypeId);
                sequence.Parameters.AddWithValue("field_id", metadata.FieldId);
                var generated = Convert.ToInt64(await sequence.ExecuteScalarAsync(cancellationToken));
                valueJson = generated.ToString(System.Globalization.CultureInfo.InvariantCulture);
                normalizedHash = Sha256(valueJson);
            }

            if (valueJson is null) continue;
            await using var insert = new NpgsqlCommand("""
                INSERT INTO document_metadata_values (
                    document_id, tenant_id, room_id, document_type_id,
                    field_id, field_key, field_label, field_type, value_json,
                    is_searchable, is_sensitive, uniqueness_scope, normalized_value_hash)
                VALUES (
                    @document_id, @tenant, @room, @document_type_id,
                    @field_id, @field_key, @field_label, @field_type, @value_json,
                    @searchable, @sensitive, @uniqueness_scope, @normalized_hash)
                """, connection, transaction);
            insert.Parameters.AddWithValue("document_id", value.DocumentId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("room", roomId);
            insert.Parameters.AddWithValue("document_type_id", classification.DocumentTypeId);
            insert.Parameters.AddWithValue("field_id", metadata.FieldId);
            insert.Parameters.AddWithValue("field_key", metadata.FieldKey);
            insert.Parameters.AddWithValue("field_label", metadata.Label);
            insert.Parameters.AddWithValue("field_type", metadata.FieldType);
            insert.Parameters.AddWithValue("value_json", NpgsqlDbType.Jsonb, valueJson);
            insert.Parameters.AddWithValue("searchable", metadata.IsSearchable);
            insert.Parameters.AddWithValue("sensitive", metadata.IsSensitive);
            insert.Parameters.AddWithValue("uniqueness_scope", metadata.UniquenessScope);
            insert.Parameters.AddWithValue("normalized_hash", NpgsqlDbType.Text, (object?)normalizedHash ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static string Sha256(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static void AddDocumentParameters(NpgsqlCommand command, CommitDocumentVersionCommand value)
    {
        command.Parameters.AddWithValue("document_id", value.DocumentId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("room_id", NpgsqlDbType.Uuid, (object?)value.RoomId ?? DBNull.Value);
        command.Parameters.AddWithValue("folder_id", NpgsqlDbType.Uuid, (object?)value.FolderId ?? DBNull.Value);
        command.Parameters.AddWithValue("name", value.DocumentName);
        command.Parameters.AddWithValue("content_type", value.ContentType);
        command.Parameters.AddWithValue("size_bytes", value.SizeBytes);
        command.Parameters.AddWithValue("actor", value.ActorUserId);
        command.Parameters.AddWithValue("document_type_id", NpgsqlDbType.Uuid, (object?)value.Classification?.DocumentTypeId ?? DBNull.Value);
        command.Parameters.AddWithValue("document_type_code", NpgsqlDbType.Text, (object?)value.Classification?.DocumentTypeCode ?? DBNull.Value);
        command.Parameters.AddWithValue("document_type_name", NpgsqlDbType.Text, (object?)value.Classification?.DocumentTypeName ?? DBNull.Value);
        command.Parameters.AddWithValue("document_type_row_version", NpgsqlDbType.Bigint, (object?)value.Classification?.DocumentTypeRowVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("selected_workflow_id", NpgsqlDbType.Uuid, (object?)value.WorkflowSelection?.WorkflowId ?? DBNull.Value);
        command.Parameters.AddWithValue("selected_workflow_version_number", NpgsqlDbType.Integer, (object?)value.WorkflowSelection?.WorkflowVersionNumber ?? DBNull.Value);
    }

    private static DocumentRecord ReadDocument(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetString(5), reader.GetInt64(6), reader.GetString(7),
        reader.GetInt64(8), reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetGuid(10),
        reader.IsDBNull(11) ? null : reader.GetGuid(11), reader.IsDBNull(12) ? null : reader.GetString(12),
        reader.IsDBNull(13) ? null : reader.GetString(13));

    private static DocumentContentItemRecord ReadContentItem(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
        reader.GetGuid(4), reader.GetString(5), reader.GetString(6), reader.GetInt64(7),
        reader.GetString(8), reader.GetInt32(9), reader.GetString(10), reader.GetInt32(11),
        reader.GetFieldValue<DateTimeOffset>(12), reader.GetFieldValue<DateTimeOffset>(13));

    private static async ValueTask<int> LockDocumentAndGetNextVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        const string lockSql = """
            SELECT 1
            FROM documents
            WHERE tenant_id = @tenant_id
              AND document_id = @document_id
              AND status = 'Active'
            FOR UPDATE
            """;
        await using (var command = new NpgsqlCommand(lockSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
                throw new KeyNotFoundException("Document was not found for this tenant.");
        }

        const string nextSql = """
            SELECT COALESCE(MAX(version_number), 0) + 1
            FROM document_versions
            WHERE tenant_id = @tenant_id AND document_id = @document_id
            """;
        await using var next = new NpgsqlCommand(nextSql, connection, transaction);
        next.Parameters.AddWithValue("tenant_id", tenantId);
        next.Parameters.AddWithValue("document_id", documentId);
        return Convert.ToInt32(await next.ExecuteScalarAsync(cancellationToken));
    }

    private static async ValueTask InsertDocumentVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid versionId,
        int versionNumber,
        string comment,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO document_versions (
                version_id, tenant_id, document_id, version_number, revision_number,
                state, comment, created_by, created_at
            )
            VALUES (
                @version_id, @tenant_id, @document_id, @version_number, 0,
                'Committed', @comment, @actor, now()
            )
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("version_id", versionId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("version_number", versionNumber);
        command.Parameters.AddWithValue("comment", comment);
        command.Parameters.AddWithValue("actor", actorUserId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<RestoreSource?> ReadRestoreSourceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid sourceItemVersionId,
        bool lockContentItem,
        CancellationToken cancellationToken)
    {
        var sql = """
            SELECT civ.content_item_id, civ.item_version_id, civ.artifact_id,
                   civ.version_number, civ.name, civ.media_type, civ.size_bytes,
                   civ.plaintext_sha256, ci.ordinal, a.object_id, a.artifact_type,
                   a.page_number, a.generation, a.original_file_name,
                   dv.version_number, dv.revision_number
            FROM document_content_item_versions civ
            JOIN document_content_items ci
              ON ci.tenant_id = civ.tenant_id
             AND ci.document_id = civ.document_id
             AND ci.content_item_id = civ.content_item_id
            JOIN document_artifacts a
              ON a.tenant_id = civ.tenant_id
             AND a.document_id = civ.document_id
             AND a.artifact_id = civ.artifact_id
            JOIN document_versions dv
              ON dv.tenant_id = civ.tenant_id
             AND dv.document_id = civ.document_id
             AND dv.version_id = civ.document_version_id
            WHERE civ.tenant_id = @tenant_id
              AND civ.document_id = @document_id
              AND civ.content_item_id = @content_item_id
              AND civ.item_version_id = @item_version_id
            """;
        if (lockContentItem) sql += "\nFOR UPDATE OF ci";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("content_item_id", contentItemId);
        command.Parameters.AddWithValue("item_version_id", sourceItemVersionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRestoreSource(reader) : null;
    }

    private static async ValueTask<List<RestoreSource>> ReadRestoreSnapshotAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid sourceVersionId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT civ.content_item_id, civ.item_version_id, civ.artifact_id,
                   civ.version_number, civ.name, civ.media_type, civ.size_bytes,
                   civ.plaintext_sha256, snapshot.ordinal, a.object_id, a.artifact_type,
                   a.page_number, a.generation, a.original_file_name,
                   dv.version_number, dv.revision_number
            FROM document_revision_content_items snapshot
            JOIN document_content_item_versions civ
              ON civ.tenant_id = snapshot.tenant_id
             AND civ.content_item_id = snapshot.content_item_id
             AND civ.item_version_id = snapshot.item_version_id
            JOIN document_artifacts a
              ON a.tenant_id = civ.tenant_id
             AND a.document_id = civ.document_id
             AND a.artifact_id = civ.artifact_id
            JOIN document_versions dv
              ON dv.tenant_id = snapshot.tenant_id
             AND dv.document_id = snapshot.document_id
             AND dv.version_id = snapshot.document_version_id
            WHERE snapshot.tenant_id = @tenant_id
              AND snapshot.document_id = @document_id
              AND snapshot.document_version_id = @version_id
            ORDER BY snapshot.ordinal, snapshot.content_item_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("version_id", sourceVersionId);
        var sources = new List<RestoreSource>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) sources.Add(ReadRestoreSource(reader));
        return sources;
    }

    private static RestoreSource ReadRestoreSource(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetGuid(2),
        reader.GetInt32(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetInt64(6),
        reader.GetString(7),
        reader.GetInt32(8),
        reader.GetGuid(9),
        reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetInt32(11),
        reader.GetInt32(12),
        reader.GetString(13),
        reader.GetInt32(14),
        reader.GetInt32(15));

    private static async ValueTask<Guid> InsertRestoredItemVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid documentVersionId,
        RestoreSource source,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        var artifactId = Guid.NewGuid();
        const string artifactSql = """
            INSERT INTO document_artifacts (
                artifact_id, tenant_id, document_id, version_id, object_id,
                artifact_type, page_number, ordinal, generation,
                original_file_name, media_type, supersedes_artifact_id,
                created_by, created_at
            )
            VALUES (
                @artifact_id, @tenant_id, @document_id, @version_id, @object_id,
                @artifact_type, @page_number, @ordinal, @generation,
                @name, @media_type, @supersedes_artifact_id,
                @actor, now()
            )
            """;
        await using (var artifact = new NpgsqlCommand(artifactSql, connection, transaction))
        {
            artifact.Parameters.AddWithValue("artifact_id", artifactId);
            artifact.Parameters.AddWithValue("tenant_id", tenantId);
            artifact.Parameters.AddWithValue("document_id", documentId);
            artifact.Parameters.AddWithValue("version_id", documentVersionId);
            artifact.Parameters.AddWithValue("object_id", source.ObjectId);
            artifact.Parameters.AddWithValue("artifact_type", source.ArtifactType);
            artifact.Parameters.AddWithValue(
                "page_number", NpgsqlDbType.Integer, (object?)source.PageNumber ?? DBNull.Value);
            artifact.Parameters.AddWithValue("ordinal", source.Ordinal);
            artifact.Parameters.AddWithValue("generation", source.Generation + 1);
            artifact.Parameters.AddWithValue("name", source.OriginalFileName);
            artifact.Parameters.AddWithValue("media_type", source.MediaType);
            artifact.Parameters.AddWithValue("supersedes_artifact_id", source.ArtifactId);
            artifact.Parameters.AddWithValue("actor", actorUserId);
            await artifact.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var link = new NpgsqlCommand("""
            INSERT INTO document_pdf_sources(tenant_id, document_id, pdf_artifact_id, source_artifact_id)
            SELECT tenant_id, document_id, @pdf, source_artifact_id FROM document_pdf_sources
            WHERE tenant_id=@tenant AND document_id=@document AND pdf_artifact_id=@previous
            ON CONFLICT DO NOTHING
            """, connection, transaction))
        {
            link.Parameters.AddWithValue("tenant", tenantId);
            link.Parameters.AddWithValue("document", documentId);
            link.Parameters.AddWithValue("pdf", artifactId);
            link.Parameters.AddWithValue("previous", source.ArtifactId);
            await link.ExecuteNonQueryAsync(cancellationToken);
        }

        const string nextItemVersionSql = """
            SELECT COALESCE(MAX(version_number), 0) + 1
            FROM document_content_item_versions
            WHERE tenant_id = @tenant_id AND content_item_id = @content_item_id
            """;
        int nextItemVersion;
        await using (var next = new NpgsqlCommand(nextItemVersionSql, connection, transaction))
        {
            next.Parameters.AddWithValue("tenant_id", tenantId);
            next.Parameters.AddWithValue("content_item_id", source.ContentItemId);
            nextItemVersion = Convert.ToInt32(await next.ExecuteScalarAsync(cancellationToken));
        }

        var itemVersionId = Guid.NewGuid();
        const string itemVersionSql = """
            INSERT INTO document_content_item_versions (
                item_version_id, tenant_id, document_id, content_item_id,
                document_version_id, artifact_id, version_number, name,
                media_type, size_bytes, plaintext_sha256, created_by, created_at
            )
            VALUES (
                @item_version_id, @tenant_id, @document_id, @content_item_id,
                @document_version_id, @artifact_id, @version_number, @name,
                @media_type, @size_bytes, @sha256, @actor, now()
            )
            """;
        await using var itemVersion = new NpgsqlCommand(itemVersionSql, connection, transaction);
        itemVersion.Parameters.AddWithValue("item_version_id", itemVersionId);
        itemVersion.Parameters.AddWithValue("tenant_id", tenantId);
        itemVersion.Parameters.AddWithValue("document_id", documentId);
        itemVersion.Parameters.AddWithValue("content_item_id", source.ContentItemId);
        itemVersion.Parameters.AddWithValue("document_version_id", documentVersionId);
        itemVersion.Parameters.AddWithValue("artifact_id", artifactId);
        itemVersion.Parameters.AddWithValue("version_number", nextItemVersion);
        itemVersion.Parameters.AddWithValue("name", source.Name);
        itemVersion.Parameters.AddWithValue("media_type", source.MediaType);
        itemVersion.Parameters.AddWithValue("size_bytes", source.SizeBytes);
        itemVersion.Parameters.AddWithValue("sha256", source.PlaintextSha256);
        itemVersion.Parameters.AddWithValue("actor", actorUserId);
        await itemVersion.ExecuteNonQueryAsync(cancellationToken);
        return itemVersionId;
    }

    private static async ValueTask InsertCurrentSnapshotAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid documentVersionId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO document_revision_content_items (
                tenant_id, document_id, document_version_id,
                content_item_id, item_version_id, ordinal
            )
            SELECT tenant_id, document_id, @version_id,
                   content_item_id, current_item_version_id, ordinal
            FROM document_content_items
            WHERE tenant_id = @tenant_id
              AND document_id = @document_id
              AND status = 'Active'
              AND current_item_version_id IS NOT NULL
            ORDER BY ordinal, content_item_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("version_id", documentVersionId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask UpdateDocumentAggregateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid documentVersionId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE documents d
            SET current_version_id = @version_id,
                size_bytes = aggregate.size_bytes,
                content_type = aggregate.content_type,
                row_version = d.row_version + 1,
                updated_at = now()
            FROM (
                SELECT COALESCE(SUM(civ.size_bytes), 0)::bigint AS size_bytes,
                       CASE
                           WHEN count(*) > 1 THEN 'application/vnd.contentverse.compound-document+json'
                           ELSE COALESCE(MAX(civ.media_type), 'application/octet-stream')
                       END AS content_type
                FROM document_content_items ci
                JOIN document_content_item_versions civ
                  ON civ.tenant_id = ci.tenant_id
                 AND civ.content_item_id = ci.content_item_id
                 AND civ.item_version_id = ci.current_item_version_id
                WHERE ci.tenant_id = @tenant_id
                  AND ci.document_id = @document_id
                  AND ci.status = 'Active'
            ) aggregate
            WHERE d.tenant_id = @tenant_id AND d.document_id = @document_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("version_id", documentVersionId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record DocumentContentAggregate(long SizeBytes, string ContentType);
    private sealed record WorkflowEvidenceCommitLease(
        Guid ExternalRequestId,
        long ExternalRequestRowVersion,
        Guid WorkflowInstanceId,
        Guid RequestNodeId,
        Guid? DefinitionNodeId,
        int MinimumFileCount,
        int MaximumFileCount,
        long RowVersion,
        int ExistingFileCount,
        string SubmissionIdempotencyKey);

    private sealed record RestoreSource(
        Guid ContentItemId,
        Guid ItemVersionId,
        Guid ArtifactId,
        int ItemVersionNumber,
        string Name,
        string MediaType,
        long SizeBytes,
        string PlaintextSha256,
        int Ordinal,
        Guid ObjectId,
        string ArtifactType,
        int? PageNumber,
        int Generation,
        string OriginalFileName,
        int DocumentVersionNumber,
        int DocumentRevisionNumber);
}
