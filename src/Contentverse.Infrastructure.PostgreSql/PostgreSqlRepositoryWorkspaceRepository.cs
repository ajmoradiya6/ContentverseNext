using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRepositoryWorkspaceRepository(NpgsqlDataSource dataSource) : IRepositoryWorkspaceRepository
{
    public async ValueTask<RepositoryListLayoutResolution> ResolveListLayoutAsync(
        string tenantId, Guid userId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ResolveListLayoutAsync(connection, tenantId, userId, roomId, folderId, cancellationToken);
    }

    public async ValueTask<RepositoryListLayoutResolution?> SaveListLayoutAsync(
        string tenantId, Guid userId, Guid roomId, Guid? folderId, JsonElement layout,
        long expectedVersion, string updatedBy, CancellationToken cancellationToken = default)
    {
        ValidateListLayout(layout);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var commandText = expectedVersion == 0 ? """
            INSERT INTO repository_user_list_layouts (
                layout_id, tenant_id, user_id, room_id, folder_id, layout_json, row_version, updated_by)
            VALUES (gen_random_uuid(), @tenant_id, @user_id, @room_id, @folder_id, @layout_json, 1, @updated_by)
            ON CONFLICT DO NOTHING
            RETURNING row_version
            """ : """
            UPDATE repository_user_list_layouts
            SET layout_json = @layout_json, row_version = row_version + 1,
                updated_by = @updated_by, updated_at = now()
            WHERE tenant_id = @tenant_id AND user_id = @user_id AND room_id = @room_id
              AND folder_id IS NOT DISTINCT FROM @folder_id AND row_version = @expected_version
            RETURNING row_version
            """;
        await using var command = new NpgsqlCommand(commandText, connection);
        AddListLayoutParameters(command, tenantId, userId, roomId, folderId);
        command.Parameters.AddWithValue("layout_json", NpgsqlDbType.Jsonb, layout.GetRawText());
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        command.Parameters.AddWithValue("updated_by", updatedBy);
        if (await command.ExecuteScalarAsync(cancellationToken) is null) return null;
        return await ResolveListLayoutAsync(connection, tenantId, userId, roomId, folderId, cancellationToken);
    }

    public async ValueTask<RepositoryListLayoutResolution?> ResetListLayoutAsync(
        string tenantId, Guid userId, Guid roomId, Guid? folderId, long expectedVersion,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        const string sql = """
            DELETE FROM repository_user_list_layouts
            WHERE tenant_id = @tenant_id AND user_id = @user_id AND room_id = @room_id
              AND folder_id IS NOT DISTINCT FROM @folder_id AND row_version = @expected_version
            RETURNING layout_id
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        AddListLayoutParameters(command, tenantId, userId, roomId, folderId);
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        if (await command.ExecuteScalarAsync(cancellationToken) is null) return null;
        return await ResolveListLayoutAsync(connection, tenantId, userId, roomId, folderId, cancellationToken);
    }

    public async ValueTask<RepositoryWorkspacePage> ListAsync(
        string tenantId,
        Guid roomId,
        Guid? folderId,
        string? search,
        bool includeArchived,
        int skip,
        int take,
        CancellationToken cancellationToken = default,
        IReadOnlyList<Guid>? customFieldIds = null,
        string? sortKey = null,
        bool sortDescending = false,
        DocumentAccessPrincipal? accessPrincipal = null)
    {
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var selectedFieldIds = (customFieldIds ?? []).Distinct().Take(20).ToArray();
        var sort = ResolveRepositorySort(sortKey, sortDescending, selectedFieldIds);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);

        var folderSql = """
            SELECT f.folder_id, f.room_id, f.parent_folder_id, f.name, f.status, f.row_version,
                   f.created_by, f.created_at, f.updated_at,
                   (SELECT count(*)::integer FROM repository_folders child
                    WHERE child.tenant_id = f.tenant_id AND child.parent_folder_id = f.folder_id
                      AND child.status = 'Active') AS child_folder_count,
                   (SELECT count(*)::integer FROM documents document
                    WHERE document.tenant_id = f.tenant_id AND document.folder_id = f.folder_id
                      AND document.status <> 'Deleted') AS document_count
            FROM repository_folders f
            WHERE f.tenant_id = @tenant_id AND f.room_id = @room_id
              AND (@include_archived OR f.status = 'Active')
              AND (@apply_repository_access = false OR __FOLDER_BROWSE_PREDICATE__)
              AND (
                    (@search IS NULL AND f.parent_folder_id IS NOT DISTINCT FROM @folder_id)
                    OR (@search IS NOT NULL AND f.name ILIKE '%' || @search || '%')
                  )
            ORDER BY CASE WHEN f.status = 'Active' THEN 0 ELSE 1 END, lower(f.name), f.folder_id
            """.Replace("__FOLDER_BROWSE_PREDICATE__", RepositoryAccessQuery.FolderBrowsePredicate,
                StringComparison.Ordinal);

        var folders = new List<RepositoryFolderRecord>();
        await using (var command = new NpgsqlCommand(folderSql, connection))
        {
            AddNavigationParameters(command, tenantId, roomId, folderId, normalizedSearch, includeArchived);
            RepositoryAccessQuery.AddParameters(command, accessPrincipal);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) folders.Add(ReadFolder(reader));
        }

        var documentSql = """
            SELECT d.document_id, d.room_id, d.name, d.content_type, d.size_bytes, d.status,
                   d.row_version, d.current_version_id, v.version_number, v.revision_number,
                   v.created_by, d.created_at, COALESCE(v.created_at, d.updated_at), d.folder_id,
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
            __SORT_JOIN__
            WHERE d.tenant_id = @tenant_id AND d.room_id = @room_id
              AND d.status <> 'Deleted'
              AND (@include_archived OR d.status <> 'Archived')
              AND (@apply_repository_access = false OR __DOCUMENT_READ_PREDICATE__)
              AND (
                    (@search IS NULL AND d.folder_id IS NOT DISTINCT FROM @folder_id)
                    OR (@search IS NOT NULL AND d.name ILIKE '%' || @search || '%')
                  )
            ORDER BY __SORT_ORDER__, lower(d.name), d.document_id
            LIMIT @take OFFSET @skip
            """
            .Replace("__SORT_JOIN__", sort.JoinSql, StringComparison.Ordinal)
            .Replace("__SORT_ORDER__", sort.OrderSql, StringComparison.Ordinal)
            .Replace("__DOCUMENT_READ_PREDICATE__", RepositoryAccessQuery.DocumentReadPredicate,
                StringComparison.Ordinal);

        var documents = new List<DocumentListItem>();
        var total = 0L;
        await using (var command = new NpgsqlCommand(documentSql, connection))
        {
            AddNavigationParameters(command, tenantId, roomId, folderId, normalizedSearch, includeArchived);
            RepositoryAccessQuery.AddParameters(command, accessPrincipal);
            if (sort.FieldId is Guid sortFieldId) command.Parameters.AddWithValue("sort_field_id", sortFieldId);
            command.Parameters.AddWithValue("skip", skip);
            command.Parameters.AddWithValue("take", take);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                total = reader.GetInt64(29);
                documents.Add(new DocumentListItem(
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
        }

        if (documents.Count > 0 && selectedFieldIds.Length > 0)
        {
            const string metadataSql = """
                SELECT value.document_id, value.field_id, value.value_json::text
                FROM document_metadata_values value
                WHERE value.tenant_id = @tenant_id
                  AND value.document_id = ANY(@document_ids)
                  AND value.field_id = ANY(@field_ids)
                  AND NOT value.is_sensitive
                """;
            await using var metadataCommand = new NpgsqlCommand(metadataSql, connection);
            metadataCommand.Parameters.AddWithValue("tenant_id", tenantId);
            metadataCommand.Parameters.AddWithValue("document_ids", documents.Select(value => value.DocumentId).ToArray());
            metadataCommand.Parameters.AddWithValue("field_ids", selectedFieldIds);
            var values = documents.ToDictionary(value => value.DocumentId, _ => new Dictionary<Guid, string?>());
            await using var metadataReader = await metadataCommand.ExecuteReaderAsync(cancellationToken);
            while (await metadataReader.ReadAsync(cancellationToken))
                values[metadataReader.GetGuid(0)][metadataReader.GetGuid(1)] = metadataReader.GetString(2);
            documents = documents.Select(value => value with { CustomFieldValues = values[value.DocumentId] }).ToList();
        }

        var breadcrumbs = await ReadBreadcrumbsAsync(connection, tenantId, roomId, folderId, cancellationToken);
        return new RepositoryWorkspacePage(folders, documents, breadcrumbs, total, skip, take);
    }

    public async ValueTask<RepositoryColumnFieldPage> ListColumnFieldsAsync(
        string tenantId,
        Guid roomId,
        string? search,
        int skip,
        int take,
        IReadOnlyList<Guid>? includeFieldIds = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT field.field_id, type.document_type_id, type.type_code, type.name,
                   field.field_key, field.label, field.field_type, field.is_sensitive,
                   count(*) OVER() AS total_count
            FROM document_types type
            JOIN document_type_fields field ON field.document_type_id = type.document_type_id
            WHERE type.tenant_id = @tenant_id
              AND type.lifecycle_status = 'Active'
              AND NOT field.is_retired
              AND (
                    type.room_scope = 'AllRooms'
                    OR EXISTS (
                        SELECT 1 FROM document_type_rooms room
                        WHERE room.document_type_id = type.document_type_id AND room.room_id = @room_id)
                  )
              AND (
                    @search IS NULL
                    OR field.label ILIKE '%' || @search || '%'
                    OR field.field_key ILIKE '%' || @search || '%'
                    OR type.name ILIKE '%' || @search || '%'
                    OR field.field_id = ANY(@include_field_ids)
                  )
            ORDER BY CASE WHEN field.field_id = ANY(@include_field_ids) THEN 0 ELSE 1 END,
                     lower(type.name), type.document_type_id, field.ordinal, lower(field.label), field.field_id
            LIMIT @take OFFSET @skip
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.Add(new NpgsqlParameter("search", NpgsqlDbType.Text)
        {
            Value = (object?)(string.IsNullOrWhiteSpace(search) ? null : search.Trim()) ?? DBNull.Value
        });
        command.Parameters.AddWithValue("include_field_ids", (includeFieldIds ?? []).Distinct().Take(20).ToArray());
        command.Parameters.AddWithValue("skip", Math.Max(skip, 0));
        command.Parameters.AddWithValue("take", Math.Clamp(take, 1, 500));
        var items = new List<RepositoryColumnField>();
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(8);
            items.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7)));
        }
        return new(items, total, Math.Max(skip, 0), Math.Clamp(take, 1, 500));
    }

    private static RepositorySortSql ResolveRepositorySort(
        string? sortKey,
        bool descending,
        IReadOnlyCollection<Guid> selectedFieldIds)
    {
        var direction = descending ? "DESC" : "ASC";
        var normalized = sortKey?.Trim().ToLowerInvariant();
        var systemOrder = normalized switch
        {
            "system:type" => $"lower(d.content_type) {direction}",
            "system:size" => $"d.size_bytes {direction}",
            "system:modified" => $"COALESCE(v.created_at, d.updated_at) {direction}",
            "system:status" => $"lower(d.status) {direction}",
            "system:document-type" => $"lower(d.document_type_name) {direction} NULLS LAST",
            "system:workflow-status" => $"lower(workflow.workflow_status) {direction} NULLS LAST",
            "system:workflow-stage" => $"lower(workflow.workflow_stage_name) {direction} NULLS LAST",
            "system:workflow-owner" => $"lower(workflow.owner_user_id) {direction} NULLS LAST",
            "system:workflow-assignee" => $"lower(workflow.current_assignee) {direction} NULLS LAST",
            "system:workflow-due" => $"workflow.due_at {direction} NULLS LAST",
            "system:workflow-sla" => $"lower(workflow.sla_state) {direction} NULLS LAST",
            "system:missing-evidence" => $"workflow.missing_evidence_count {direction} NULLS LAST",
            "system:evidence-completion" => $"workflow.evidence_accepted {direction}, workflow.evidence_total {direction}",
            "system:external-response" => $"lower(workflow.external_response_status) {direction} NULLS LAST",
            "system:last-external-contact" => $"workflow.last_external_contact_at {direction} NULLS LAST",
            "system:last-activity" => $"GREATEST(COALESCE(v.created_at, d.updated_at), COALESCE(workflow.updated_at, d.updated_at)) {direction}",
            _ => $"lower(d.name) {direction}"
        };
        if (normalized is null || !normalized.StartsWith("field:", StringComparison.Ordinal) ||
            !Guid.TryParse(normalized["field:".Length..], out var fieldId) || !selectedFieldIds.Contains(fieldId))
            return new("", systemOrder, null);

        const string join = """
            LEFT JOIN document_metadata_values sort_value
              ON sort_value.tenant_id = d.tenant_id
             AND sort_value.document_id = d.document_id
             AND sort_value.field_id = @sort_field_id
             AND NOT sort_value.is_sensitive
            """;
        var order = $$"""
            sort_value.value_json IS NULL,
            CASE WHEN sort_value.field_type IN ('Number', 'Currency', 'AutoSequence')
                       AND (sort_value.value_json #>> '{}') ~ '^-?[0-9]+(?:\.[0-9]+)?$'
                 THEN (sort_value.value_json #>> '{}')::numeric END {{direction}} NULLS LAST,
            CASE WHEN sort_value.field_type IN ('Date', 'DateTime')
                 THEN sort_value.value_json #>> '{}' END {{direction}} NULLS LAST,
            CASE WHEN sort_value.field_type = 'Checkbox'
                 THEN lower(sort_value.value_json #>> '{}') END {{direction}} NULLS LAST,
            lower(COALESCE(sort_value.value_json #>> '{}', sort_value.value_json::text)) {{direction}} NULLS LAST
            """;
        return new(join, order, fieldId);
    }

    private sealed record RepositorySortSql(string JoinSql, string OrderSql, Guid? FieldId);

    public async ValueTask<RepositoryFolderRecord?> FindFolderAsync(
        string tenantId,
        Guid roomId,
        Guid folderId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT f.folder_id, f.room_id, f.parent_folder_id, f.name, f.status, f.row_version,
                   f.created_by, f.created_at, f.updated_at,
                   (SELECT count(*)::integer FROM repository_folders child
                    WHERE child.tenant_id = f.tenant_id AND child.parent_folder_id = f.folder_id
                      AND child.status = 'Active'),
                   (SELECT count(*)::integer FROM documents document
                    WHERE document.tenant_id = f.tenant_id AND document.folder_id = f.folder_id
                      AND document.status <> 'Deleted')
            FROM repository_folders f
            WHERE f.tenant_id = @tenant_id AND f.room_id = @room_id AND f.folder_id = @folder_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadFolder(reader) : null;
    }

    public async ValueTask<IReadOnlyList<RepositoryFolderOption>> ListFolderOptionsAsync(
        string tenantId,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH RECURSIVE folder_tree AS (
                SELECT folder_id, parent_folder_id, name, name::text AS path
                FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id
                  AND parent_folder_id IS NULL AND status = 'Active'
                UNION ALL
                SELECT child.folder_id, child.parent_folder_id, child.name,
                       parent.path || ' / ' || child.name
                FROM repository_folders child
                JOIN folder_tree parent ON child.parent_folder_id = parent.folder_id
                WHERE child.tenant_id = @tenant_id AND child.room_id = @room_id
                  AND child.status = 'Active'
            )
            SELECT folder_id, path FROM folder_tree ORDER BY lower(path), folder_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        var result = new List<RepositoryFolderOption>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new RepositoryFolderOption(reader.GetGuid(0), reader.GetString(1)));
        return result;
    }

    public async ValueTask<RepositoryFolderRecord> CreateFolderAsync(
        CreateRepositoryFolderCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateName(value.Name);
        var folderId = Guid.NewGuid();
        const string sql = """
            INSERT INTO repository_folders
                (folder_id, tenant_id, room_id, parent_folder_id, name, status, created_by,
                 row_version, created_at, updated_at)
            SELECT @folder_id, @tenant_id, @room_id, @parent_folder_id, @name, 'Active', @actor,
                   1, now(), now()
            WHERE @parent_folder_id IS NULL OR EXISTS (
                SELECT 1 FROM repository_folders parent
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
                  AND parent.folder_id = @parent_folder_id AND parent.status = 'Active'
            )
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("folder_id", folderId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("room_id", value.RoomId);
        command.Parameters.AddWithValue("parent_folder_id", NpgsqlDbType.Uuid, (object?)value.ParentFolderId ?? DBNull.Value);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("actor", value.ActorUserId);
        try
        {
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("The parent folder is unavailable.");
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException("A folder with this name already exists in the current location.", exception);
        }
        return await FindFolderAsync(value.TenantId, value.RoomId, folderId, cancellationToken)
            ?? throw new InvalidOperationException("The created folder could not be loaded.");
    }

    public async ValueTask<RepositoryFolderRecord?> FindOrCreateFolderPathAsync(
        ResolveRepositoryFolderPathCommand value,
        CancellationToken cancellationToken = default)
    {
        if (value.Segments.Count == 0)
            return value.BaseFolderId is Guid baseId
                ? await FindFolderAsync(value.TenantId, value.RoomId, baseId, cancellationToken)
                : null;
        if (value.Segments.Count > 20) throw new ArgumentException("Folder path cannot exceed 20 levels.");
        foreach (var segment in value.Segments) ValidateName(segment);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var parentId = value.BaseFolderId;
        if (parentId is Guid requestedBase)
        {
            const string validateBase = """
                SELECT 1 FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id AND status = 'Active'
                """;
            await using var baseCommand = new NpgsqlCommand(validateBase, connection, transaction);
            baseCommand.Parameters.AddWithValue("tenant_id", value.TenantId);
            baseCommand.Parameters.AddWithValue("room_id", value.RoomId);
            baseCommand.Parameters.AddWithValue("folder_id", requestedBase);
            if (await baseCommand.ExecuteScalarAsync(cancellationToken) is null)
                throw new InvalidOperationException("The base destination folder is unavailable.");
        }

        foreach (var rawSegment in value.Segments)
        {
            var segment = rawSegment.Trim();
            const string lockSql = "SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))";
            await using (var lockCommand = new NpgsqlCommand(lockSql, connection, transaction))
            {
                lockCommand.Parameters.AddWithValue("lock_key",
                    $"capture-folder|{value.TenantId}|{value.RoomId:N}|{parentId?.ToString("N") ?? "root"}|{segment.ToLowerInvariant()}");
                await lockCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            const string findSql = """
                SELECT folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id
                  AND parent_folder_id IS NOT DISTINCT FROM @parent_folder_id
                  AND lower(name) = lower(@name) AND status = 'Active'
                """;
            await using (var findCommand = new NpgsqlCommand(findSql, connection, transaction))
            {
                findCommand.Parameters.AddWithValue("tenant_id", value.TenantId);
                findCommand.Parameters.AddWithValue("room_id", value.RoomId);
                findCommand.Parameters.AddWithValue("parent_folder_id", NpgsqlDbType.Uuid, (object?)parentId ?? DBNull.Value);
                findCommand.Parameters.AddWithValue("name", segment);
                var existing = await findCommand.ExecuteScalarAsync(cancellationToken);
                if (existing is Guid existingId)
                {
                    parentId = existingId;
                    continue;
                }
            }

            var currentParentId = parentId;
            var newFolderId = Guid.NewGuid();
            const string insertSql = """
                INSERT INTO repository_folders
                    (folder_id, tenant_id, room_id, parent_folder_id, name, status, created_by,
                     row_version, created_at, updated_at)
                VALUES (@folder_id, @tenant_id, @room_id, @parent_folder_id, @name, 'Active', @actor,
                        1, now(), now())
                """;
            await using var insertCommand = new NpgsqlCommand(insertSql, connection, transaction);
            insertCommand.Parameters.AddWithValue("folder_id", newFolderId);
            insertCommand.Parameters.AddWithValue("tenant_id", value.TenantId);
            insertCommand.Parameters.AddWithValue("room_id", value.RoomId);
            insertCommand.Parameters.AddWithValue("parent_folder_id", NpgsqlDbType.Uuid,
                (object?)currentParentId ?? DBNull.Value);
            insertCommand.Parameters.AddWithValue("name", segment);
            insertCommand.Parameters.AddWithValue("actor", value.ActorUserId);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
            parentId = newFolderId;
        }

        await transaction.CommitAsync(cancellationToken);
        return parentId is Guid resolvedId
            ? await FindFolderAsync(value.TenantId, value.RoomId, resolvedId, cancellationToken)
            : null;
    }

    public async ValueTask<RepositoryFolderRecord?> RenameFolderAsync(
        RenameRepositoryFolderCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateName(value.Name);
        const string sql = """
            UPDATE repository_folders
            SET name = @name, row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
              AND status = 'Active' AND row_version = @expected_row_version
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("room_id", value.RoomId);
        command.Parameters.AddWithValue("folder_id", value.FolderId);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("expected_row_version", value.ExpectedRowVersion);
        try
        {
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return null;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException("A folder with this name already exists in the current location.", exception);
        }
        return await FindFolderAsync(value.TenantId, value.RoomId, value.FolderId, cancellationToken);
    }

    public async ValueTask<bool> SetFolderStatusAsync(
        string tenantId,
        Guid roomId,
        Guid folderId,
        string status,
        long expectedRowVersion,
        CancellationToken cancellationToken = default)
    {
        if (status is not ("Active" or "Archived")) throw new ArgumentException("Unsupported folder status.", nameof(status));
        const string sql = """
            UPDATE repository_folders folder
            SET status = @status, row_version = row_version + 1, updated_at = now()
            WHERE folder.tenant_id = @tenant_id AND folder.room_id = @room_id
              AND folder.folder_id = @folder_id AND folder.row_version = @expected_row_version
              AND (
                    @status = 'Active'
                    OR (
                        NOT EXISTS (
                            SELECT 1 FROM repository_folders child
                            WHERE child.tenant_id = folder.tenant_id
                              AND child.parent_folder_id = folder.folder_id
                              AND child.status = 'Active'
                        )
                        AND NOT EXISTS (
                            SELECT 1 FROM documents document
                            WHERE document.tenant_id = folder.tenant_id
                              AND document.folder_id = folder.folder_id
                              AND document.status NOT IN ('Deleted', 'Archived')
                        )
                    )
                  )
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", folderId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("expected_row_version", expectedRowVersion);
        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    public async ValueTask<DocumentListItem?> UpdateDocumentAsync(
        UpdateDocumentOrganizationCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateName(value.Name);
        if (value.Status is not ("Active" or "Archived" or "Deleted")) throw new ArgumentException("Unsupported document status.");
        const string sql = """
            UPDATE documents document
            SET folder_id = @folder_id, name = @name, status = @status,
                row_version = row_version + 1, updated_at = now()
            WHERE document.tenant_id = @tenant_id AND document.room_id = @room_id
              AND document.document_id = @document_id AND document.row_version = @expected_row_version
              AND document.status <> 'Deleted'
              AND (
                    @status <> 'Deleted'
                    OR NOT EXISTS (
                        SELECT 1 FROM workflow_instances workflow
                        WHERE workflow.tenant_id = document.tenant_id
                          AND workflow.document_id = document.document_id
                          AND workflow.status = 'Running'
                    )
                  )
              AND (
                    @folder_id IS NULL
                    OR EXISTS (
                        SELECT 1 FROM repository_folders folder
                        WHERE folder.tenant_id = document.tenant_id AND folder.room_id = document.room_id
                          AND folder.folder_id = @folder_id AND folder.status = 'Active'
                    )
                  )
            RETURNING document.document_id, document.room_id, document.name, document.content_type,
                      document.size_bytes, document.status, document.row_version, document.current_version_id,
                      NULL::integer, NULL::integer, document.created_by, document.created_at,
                      document.updated_at, document.folder_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("room_id", value.RoomId);
        command.Parameters.AddWithValue("document_id", value.DocumentId);
        command.Parameters.AddWithValue("folder_id", NpgsqlDbType.Uuid, (object?)value.FolderId ?? DBNull.Value);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("status", value.Status);
        command.Parameters.AddWithValue("expected_row_version", value.ExpectedRowVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new DocumentListItem(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
            reader.GetInt64(4), reader.GetString(5), reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            null, null, reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetGuid(13));
    }

    public async ValueTask<RepositoryItemOperationResult> CopyItemAsync(
        CopyRepositoryItemCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateItemType(value.ItemType);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await EnsureDestinationAsync(
                connection, transaction, value.TenantId, value.RoomId, value.DestinationFolderId, cancellationToken);

            RepositoryItemOperationResult result;
            if (value.ItemType == "Document")
            {
                var copied = await CopyDocumentAsync(
                    connection, transaction, value.TenantId, value.RoomId, value.ItemId,
                    value.DestinationFolderId, value.ActorUserId, cancellationToken);
                result = new RepositoryItemOperationResult(
                    "Document", value.ItemId, copied.DocumentId, value.DestinationFolderId,
                    copied.Name, 0, 1);
            }
            else
            {
                if (value.DestinationFolderId == value.ItemId)
                    throw new InvalidOperationException("A folder cannot be copied into itself.");
                if (value.DestinationFolderId is Guid destinationId &&
                    await IsFolderDescendantAsync(
                        connection, transaction, value.TenantId, value.RoomId,
                        value.ItemId, destinationId, cancellationToken))
                    throw new InvalidOperationException("A folder cannot be copied into one of its descendants.");

                var sourceFolders = await ReadFolderSubtreeAsync(
                    connection, transaction, value.TenantId, value.RoomId, value.ItemId, cancellationToken);
                if (sourceFolders.Count == 0)
                    throw new KeyNotFoundException("The source folder was not found in this room.");

                var mappedFolders = new Dictionary<Guid, Guid>();
                string? copiedRootName = null;
                foreach (var source in sourceFolders)
                {
                    var destinationParent = source.FolderId == value.ItemId
                        ? value.DestinationFolderId
                        : mappedFolders[source.ParentFolderId!.Value];
                    var name = source.FolderId == value.ItemId
                        ? await ResolveUniqueNameAsync(
                            connection, transaction, value.TenantId, value.RoomId,
                            destinationParent, source.Name, true, cancellationToken)
                        : source.Name;
                    var copiedFolderId = Guid.NewGuid();
                    await InsertFolderAsync(
                        connection, transaction, value.TenantId, value.RoomId, copiedFolderId,
                        destinationParent, name, value.ActorUserId, cancellationToken);
                    mappedFolders[source.FolderId] = copiedFolderId;
                    copiedRootName ??= name;
                }

                var copiedDocuments = 0;
                foreach (var source in sourceFolders)
                {
                    var documentIds = await ReadFolderDocumentIdsAsync(
                        connection, transaction, value.TenantId, value.RoomId, source.FolderId, cancellationToken);
                    foreach (var documentId in documentIds)
                    {
                        await CopyDocumentAsync(
                            connection, transaction, value.TenantId, value.RoomId, documentId,
                            mappedFolders[source.FolderId], value.ActorUserId, cancellationToken);
                        copiedDocuments++;
                    }
                }

                result = new RepositoryItemOperationResult(
                    "Folder", value.ItemId, mappedFolders[value.ItemId], value.DestinationFolderId,
                    copiedRootName!, mappedFolders.Count, copiedDocuments);
            }

            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async ValueTask<RepositoryItemOperationResult?> MoveItemAsync(
        MoveRepositoryItemCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateItemType(value.ItemType);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await EnsureDestinationAsync(
                connection, transaction, value.TenantId, value.RoomId, value.DestinationFolderId, cancellationToken);

            RepositoryItemOperationResult? result;
            if (value.ItemType == "Document")
            {
                const string sql = """
                    UPDATE documents
                    SET folder_id = @destination_folder_id, row_version = row_version + 1, updated_at = now()
                    WHERE tenant_id = @tenant_id AND room_id = @room_id AND document_id = @item_id
                      AND status = 'Active' AND row_version = @expected_row_version
                    RETURNING name
                    """;
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                AddOperationParameters(command, value.TenantId, value.RoomId, value.ItemId, value.DestinationFolderId);
                command.Parameters.AddWithValue("expected_row_version", value.ExpectedRowVersion);
                var name = await command.ExecuteScalarAsync(cancellationToken) as string;
                result = name is null
                    ? null
                    : new RepositoryItemOperationResult(
                        "Document", value.ItemId, value.ItemId, value.DestinationFolderId, name, 0, 1);
            }
            else
            {
                if (value.DestinationFolderId == value.ItemId)
                    throw new InvalidOperationException("A folder cannot be moved into itself.");
                if (value.DestinationFolderId is Guid destinationId &&
                    await IsFolderDescendantAsync(
                        connection, transaction, value.TenantId, value.RoomId,
                        value.ItemId, destinationId, cancellationToken))
                    throw new InvalidOperationException("A folder cannot be moved into one of its descendants.");

                const string sql = """
                    UPDATE repository_folders
                    SET parent_folder_id = @destination_folder_id,
                        row_version = row_version + 1,
                        updated_at = now()
                    WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @item_id
                      AND status = 'Active' AND row_version = @expected_row_version
                    RETURNING name
                    """;
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                AddOperationParameters(command, value.TenantId, value.RoomId, value.ItemId, value.DestinationFolderId);
                command.Parameters.AddWithValue("expected_row_version", value.ExpectedRowVersion);
                string? name;
                try
                {
                    name = await command.ExecuteScalarAsync(cancellationToken) as string;
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    throw new InvalidOperationException(
                        "A folder with this name already exists in the destination.", exception);
                }
                result = name is null
                    ? null
                    : new RepositoryItemOperationResult(
                        "Folder", value.ItemId, value.ItemId, value.DestinationFolderId, name, 1, 0);
            }

            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async ValueTask<RepositoryBatchOperationResult> CopyItemsAsync(
        CopyRepositoryItemsCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(value.Items);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await EnsureDestinationAsync(
                connection, transaction, value.TenantId, value.RoomId, value.DestinationFolderId, cancellationToken);
            await EnsureNoNestedFolderSelectionAsync(
                connection, transaction, value.TenantId, value.RoomId, value.Items, cancellationToken);

            var results = new List<RepositoryItemOperationResult>(value.Items.Count);
            foreach (var item in value.Items)
            {
                await EnsureItemVersionAsync(
                    connection, transaction, value.TenantId, value.RoomId, item, cancellationToken);
                results.Add(await CopyItemInTransactionAsync(
                    connection, transaction, value.TenantId, value.RoomId, item,
                    value.DestinationFolderId, value.ActorUserId, cancellationToken));
            }

            await transaction.CommitAsync(cancellationToken);
            return new RepositoryBatchOperationResult(value.OperationId, results);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async ValueTask<RepositoryBatchOperationResult> MoveItemsAsync(
        MoveRepositoryItemsCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(value.Items);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await EnsureDestinationAsync(
                connection, transaction, value.TenantId, value.RoomId, value.DestinationFolderId, cancellationToken);
            await EnsureNoNestedFolderSelectionAsync(
                connection, transaction, value.TenantId, value.RoomId, value.Items, cancellationToken);

            var results = new List<RepositoryItemOperationResult>(value.Items.Count);
            foreach (var item in value.Items)
            {
                var result = await MoveItemInTransactionAsync(
                    connection, transaction, value.TenantId, value.RoomId, item,
                    value.DestinationFolderId, cancellationToken);
                if (result is null)
                    throw new InvalidOperationException(
                        "An item changed or is no longer active. Refresh and try again.");
                results.Add(result);
            }

            await transaction.CommitAsync(cancellationToken);
            return new RepositoryBatchOperationResult(value.OperationId, results);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async ValueTask<RepositoryBatchStatusResult> SetItemsStatusAsync(
        SetRepositoryItemsStatusCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(value.Items);
        if (value.Status is not ("Active" or "Archived" or "Deleted"))
            throw new ArgumentException("Unsupported repository item status.", nameof(value));
        if (value.Status == "Deleted" && value.Items.Any(item => item.ItemType != "Document"))
            throw new ArgumentException("Only documents can be deleted.", nameof(value));

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await EnsureNoNestedFolderSelectionAsync(
                connection, transaction, value.TenantId, value.RoomId, value.Items, cancellationToken);
            foreach (var item in value.Items)
            {
                var changed = item.ItemType == "Folder"
                    ? await SetFolderStatusInTransactionAsync(
                        connection, transaction, value.TenantId, value.RoomId, item,
                        value.Status, cancellationToken)
                    : await SetDocumentStatusInTransactionAsync(
                        connection, transaction, value.TenantId, value.RoomId, item,
                        value.Status, cancellationToken);
                if (!changed)
                    throw new InvalidOperationException(value.Status == "Deleted"
                        ? "A document changed, is unavailable, or still has a running workflow. Refresh and try again."
                        : "An item changed, is unavailable, or a selected folder is not empty. Refresh and try again.");
            }

            await transaction.CommitAsync(cancellationToken);
            return new RepositoryBatchStatusResult(value.OperationId, value.Status, value.Items);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private static async ValueTask<RepositoryItemOperationResult> CopyItemInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        RepositoryBatchItem item,
        Guid? destinationFolderId,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        if (item.ItemType == "Document")
        {
            var copied = await CopyDocumentAsync(
                connection, transaction, tenantId, roomId, item.ItemId,
                destinationFolderId, actorUserId, cancellationToken);
            return new RepositoryItemOperationResult(
                "Document", item.ItemId, copied.DocumentId, destinationFolderId,
                copied.Name, 0, 1);
        }

        if (destinationFolderId == item.ItemId)
            throw new InvalidOperationException("A folder cannot be copied into itself.");
        if (destinationFolderId is Guid destinationId &&
            await IsFolderDescendantAsync(
                connection, transaction, tenantId, roomId, item.ItemId, destinationId, cancellationToken))
            throw new InvalidOperationException("A folder cannot be copied into one of its descendants.");

        var sourceFolders = await ReadFolderSubtreeAsync(
            connection, transaction, tenantId, roomId, item.ItemId, cancellationToken);
        if (sourceFolders.Count == 0)
            throw new KeyNotFoundException("The source folder was not found in this room.");

        var mappedFolders = new Dictionary<Guid, Guid>();
        string? copiedRootName = null;
        foreach (var source in sourceFolders)
        {
            var destinationParent = source.FolderId == item.ItemId
                ? destinationFolderId
                : mappedFolders[source.ParentFolderId!.Value];
            var name = source.FolderId == item.ItemId
                ? await ResolveUniqueNameAsync(
                    connection, transaction, tenantId, roomId,
                    destinationParent, source.Name, true, cancellationToken)
                : source.Name;
            var copiedFolderId = Guid.NewGuid();
            await InsertFolderAsync(
                connection, transaction, tenantId, roomId, copiedFolderId,
                destinationParent, name, actorUserId, cancellationToken);
            mappedFolders[source.FolderId] = copiedFolderId;
            copiedRootName ??= name;
        }

        var copiedDocuments = 0;
        foreach (var source in sourceFolders)
        {
            var documentIds = await ReadFolderDocumentIdsAsync(
                connection, transaction, tenantId, roomId, source.FolderId, cancellationToken);
            foreach (var documentId in documentIds)
            {
                await CopyDocumentAsync(
                    connection, transaction, tenantId, roomId, documentId,
                    mappedFolders[source.FolderId], actorUserId, cancellationToken);
                copiedDocuments++;
            }
        }

        return new RepositoryItemOperationResult(
            "Folder", item.ItemId, mappedFolders[item.ItemId], destinationFolderId,
            copiedRootName!, mappedFolders.Count, copiedDocuments);
    }

    private static async ValueTask<RepositoryItemOperationResult?> MoveItemInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        RepositoryBatchItem item,
        Guid? destinationFolderId,
        CancellationToken cancellationToken)
    {
        if (item.ItemType == "Document")
        {
            const string documentSql = """
                UPDATE documents
                SET folder_id = @destination_folder_id, row_version = row_version + 1, updated_at = now()
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND document_id = @item_id
                  AND status = 'Active' AND row_version = @expected_row_version
                RETURNING name
                """;
            await using var command = new NpgsqlCommand(documentSql, connection, transaction);
            AddOperationParameters(command, tenantId, roomId, item.ItemId, destinationFolderId);
            command.Parameters.AddWithValue("expected_row_version", item.ExpectedRowVersion);
            var name = await command.ExecuteScalarAsync(cancellationToken) as string;
            return name is null
                ? null
                : new RepositoryItemOperationResult(
                    "Document", item.ItemId, item.ItemId, destinationFolderId, name, 0, 1);
        }

        if (destinationFolderId == item.ItemId)
            throw new InvalidOperationException("A folder cannot be moved into itself.");
        if (destinationFolderId is Guid destinationId &&
            await IsFolderDescendantAsync(
                connection, transaction, tenantId, roomId, item.ItemId, destinationId, cancellationToken))
            throw new InvalidOperationException("A folder cannot be moved into one of its descendants.");

        const string folderSql = """
            UPDATE repository_folders
            SET parent_folder_id = @destination_folder_id,
                row_version = row_version + 1,
                updated_at = now()
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @item_id
              AND status = 'Active' AND row_version = @expected_row_version
            RETURNING name
            """;
        await using var folderCommand = new NpgsqlCommand(folderSql, connection, transaction);
        AddOperationParameters(folderCommand, tenantId, roomId, item.ItemId, destinationFolderId);
        folderCommand.Parameters.AddWithValue("expected_row_version", item.ExpectedRowVersion);
        try
        {
            var name = await folderCommand.ExecuteScalarAsync(cancellationToken) as string;
            return name is null
                ? null
                : new RepositoryItemOperationResult(
                    "Folder", item.ItemId, item.ItemId, destinationFolderId, name, 1, 0);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException(
                "A folder with this name already exists in the destination.", exception);
        }
    }

    private static async ValueTask<bool> SetFolderStatusInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        RepositoryBatchItem item,
        string status,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE repository_folders folder
            SET status = @status, row_version = row_version + 1, updated_at = now()
            WHERE folder.tenant_id = @tenant_id AND folder.room_id = @room_id
              AND folder.folder_id = @item_id AND folder.row_version = @expected_row_version
              AND (
                    @status = 'Active'
                    OR (
                        NOT EXISTS (
                            SELECT 1 FROM repository_folders child
                            WHERE child.tenant_id = folder.tenant_id
                              AND child.parent_folder_id = folder.folder_id
                              AND child.status = 'Active'
                        )
                        AND NOT EXISTS (
                            SELECT 1 FROM documents document
                            WHERE document.tenant_id = folder.tenant_id
                              AND document.folder_id = folder.folder_id
                              AND document.status NOT IN ('Deleted', 'Archived')
                        )
                    )
                  )
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddBatchStatusParameters(command, tenantId, roomId, item, status);
        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    private static async ValueTask<bool> SetDocumentStatusInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        RepositoryBatchItem item,
        string status,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE documents
            SET status = @status, row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant_id AND room_id = @room_id
              AND document_id = @item_id AND row_version = @expected_row_version
              AND status <> 'Deleted'
              AND (
                    @status <> 'Deleted'
                    OR NOT EXISTS (
                        SELECT 1 FROM workflow_instances workflow
                        WHERE workflow.tenant_id = documents.tenant_id
                          AND workflow.document_id = documents.document_id
                          AND workflow.status = 'Running'
                    )
                  )
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddBatchStatusParameters(command, tenantId, roomId, item, status);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static void AddBatchStatusParameters(
        NpgsqlCommand command,
        string tenantId,
        Guid roomId,
        RepositoryBatchItem item,
        string status)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("item_id", item.ItemId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("expected_row_version", item.ExpectedRowVersion);
    }

    private static async ValueTask EnsureItemVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        RepositoryBatchItem item,
        CancellationToken cancellationToken)
    {
        var table = item.ItemType == "Folder" ? "repository_folders" : "documents";
        var idColumn = item.ItemType == "Folder" ? "folder_id" : "document_id";
        var sql = $"""
            SELECT 1 FROM {table}
            WHERE tenant_id = @tenant_id AND room_id = @room_id
              AND {idColumn} = @item_id AND status = 'Active' AND row_version = @expected_row_version
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("item_id", item.ItemId);
        command.Parameters.AddWithValue("expected_row_version", item.ExpectedRowVersion);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new InvalidOperationException(
                "An item changed or is no longer active. Refresh and try again.");
    }

    private static async ValueTask EnsureNoNestedFolderSelectionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        IReadOnlyList<RepositoryBatchItem> items,
        CancellationToken cancellationToken)
    {
        var folderIds = items
            .Where(item => item.ItemType == "Folder")
            .Select(item => item.ItemId)
            .ToArray();
        if (folderIds.Length < 2) return;

        const string sql = """
            WITH RECURSIVE selected(folder_id) AS (
                SELECT unnest(@folder_ids::uuid[])
            ),
            descendants(root_id, folder_id) AS (
                SELECT selected.folder_id, child.folder_id
                FROM selected
                JOIN repository_folders child
                  ON child.tenant_id = @tenant_id
                 AND child.room_id = @room_id
                 AND child.parent_folder_id = selected.folder_id
                UNION ALL
                SELECT descendants.root_id, child.folder_id
                FROM descendants
                JOIN repository_folders child
                  ON child.tenant_id = @tenant_id
                 AND child.room_id = @room_id
                 AND child.parent_folder_id = descendants.folder_id
            )
            SELECT EXISTS (
                SELECT 1
                FROM descendants
                JOIN selected ON selected.folder_id = descendants.folder_id
            )
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue(
            "folder_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, folderIds);
        if (await command.ExecuteScalarAsync(cancellationToken) is true)
            throw new InvalidOperationException(
                "Select either a parent folder or its descendant, not both.");
    }

    private static void ValidateBatch(IReadOnlyList<RepositoryBatchItem> items)
    {
        if (items.Count is < 1 or > 100)
            throw new ArgumentException("A batch must contain between 1 and 100 items.", nameof(items));
        foreach (var item in items) ValidateItemType(item.ItemType);
        if (items.Select(item => (item.ItemType, item.ItemId)).Distinct().Count() != items.Count)
            throw new ArgumentException("A batch cannot contain duplicate items.", nameof(items));
    }

    private static async ValueTask<CopyDocumentResult> CopyDocumentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid sourceDocumentId,
        Guid? destinationFolderId,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        const string documentSql = """
            SELECT name, content_type, size_bytes
            FROM documents
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND document_id = @document_id
              AND status = 'Active' AND current_version_id IS NOT NULL
            """;
        string sourceName;
        string contentType;
        long sizeBytes;
        await using (var command = new NpgsqlCommand(documentSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("room_id", roomId);
            command.Parameters.AddWithValue("document_id", sourceDocumentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new KeyNotFoundException("The source document was not found in this room.");
            sourceName = reader.GetString(0);
            contentType = reader.GetString(1);
            sizeBytes = reader.GetInt64(2);
        }

        var name = await ResolveUniqueNameAsync(
            connection, transaction, tenantId, roomId, destinationFolderId,
            sourceName, false, cancellationToken);
        var documentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        const string insertDocument = """
            INSERT INTO documents
                (document_id, tenant_id, room_id, folder_id, name, current_version_object_key,
                 current_version_id, content_type, size_bytes, status, created_by,
                 row_version, created_at, updated_at)
            VALUES
                (@document_id, @tenant_id, @room_id, @folder_id, @name, NULL,
                 NULL, @content_type, @size_bytes, 'Active', @actor,
                 1, now(), now())
            """;
        await using (var command = new NpgsqlCommand(insertDocument, connection, transaction))
        {
            command.Parameters.AddWithValue("document_id", documentId);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("room_id", roomId);
            command.Parameters.AddWithValue("folder_id", NpgsqlDbType.Uuid, (object?)destinationFolderId ?? DBNull.Value);
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("content_type", contentType);
            command.Parameters.AddWithValue("size_bytes", sizeBytes);
            command.Parameters.AddWithValue("actor", actorUserId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        const string insertVersion = """
            INSERT INTO document_versions
                (version_id, tenant_id, document_id, version_number, revision_number,
                 state, comment, created_by, created_at)
            VALUES (@version_id, @tenant_id, @document_id, 1, 0,
                    'Committed', @comment, @actor, now())
            """;
        await using (var command = new NpgsqlCommand(insertVersion, connection, transaction))
        {
            command.Parameters.AddWithValue("version_id", versionId);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            command.Parameters.AddWithValue("comment", $"Copied from document {sourceDocumentId}");
            command.Parameters.AddWithValue("actor", actorUserId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var contentItems = await ReadCopyContentItemsAsync(
            connection, transaction, tenantId, sourceDocumentId, cancellationToken);
        if (contentItems.Count == 0)
            throw new InvalidOperationException("The source document contains no active content items.");
        foreach (var item in contentItems)
        {
            var artifactId = Guid.NewGuid();
            const string artifactSql = """
                INSERT INTO document_artifacts
                    (artifact_id, tenant_id, document_id, version_id, object_id, artifact_type,
                     page_number, ordinal, generation, original_file_name, media_type,
                     supersedes_artifact_id, created_by, created_at)
                VALUES
                    (@artifact_id, @tenant_id, @document_id, @version_id, @object_id, @artifact_type,
                     @page_number, @ordinal, @generation, @file_name, @media_type,
                     NULL, @actor, now())
                """;
            await using var command = new NpgsqlCommand(artifactSql, connection, transaction);
            command.Parameters.AddWithValue("artifact_id", artifactId);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            command.Parameters.AddWithValue("version_id", versionId);
            command.Parameters.AddWithValue("object_id", item.ObjectId);
            command.Parameters.AddWithValue("artifact_type", item.ArtifactType);
            command.Parameters.AddWithValue("page_number", NpgsqlDbType.Integer, (object?)item.PageNumber ?? DBNull.Value);
            command.Parameters.AddWithValue("ordinal", item.ArtifactOrdinal);
            command.Parameters.AddWithValue("generation", item.Generation);
            command.Parameters.AddWithValue("file_name", item.OriginalFileName);
            command.Parameters.AddWithValue("media_type", item.MediaType);
            command.Parameters.AddWithValue("actor", actorUserId);
            await command.ExecuteNonQueryAsync(cancellationToken);

            var contentItemId = Guid.NewGuid();
            var itemVersionId = Guid.NewGuid();
            const string itemSql = """
                INSERT INTO document_content_items
                    (content_item_id, tenant_id, document_id, ordinal, current_item_version_id,
                     status, created_by, row_version, created_at, updated_at)
                VALUES
                    (@content_item_id, @tenant_id, @document_id, @ordinal, NULL,
                     'Active', @actor, 1, now(), now())
                """;
            await using (var itemCommand = new NpgsqlCommand(itemSql, connection, transaction))
            {
                itemCommand.Parameters.AddWithValue("content_item_id", contentItemId);
                itemCommand.Parameters.AddWithValue("tenant_id", tenantId);
                itemCommand.Parameters.AddWithValue("document_id", documentId);
                itemCommand.Parameters.AddWithValue("ordinal", item.ContentOrdinal);
                itemCommand.Parameters.AddWithValue("actor", actorUserId);
                await itemCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            const string itemVersionSql = """
                INSERT INTO document_content_item_versions
                    (item_version_id, tenant_id, document_id, content_item_id,
                     document_version_id, artifact_id, version_number, name, media_type,
                     size_bytes, plaintext_sha256, created_by, created_at)
                VALUES
                    (@item_version_id, @tenant_id, @document_id, @content_item_id,
                     @document_version_id, @artifact_id, 1, @name, @media_type,
                     @size_bytes, @sha256, @actor, now())
                """;
            await using (var itemVersionCommand = new NpgsqlCommand(itemVersionSql, connection, transaction))
            {
                itemVersionCommand.Parameters.AddWithValue("item_version_id", itemVersionId);
                itemVersionCommand.Parameters.AddWithValue("tenant_id", tenantId);
                itemVersionCommand.Parameters.AddWithValue("document_id", documentId);
                itemVersionCommand.Parameters.AddWithValue("content_item_id", contentItemId);
                itemVersionCommand.Parameters.AddWithValue("document_version_id", versionId);
                itemVersionCommand.Parameters.AddWithValue("artifact_id", artifactId);
                itemVersionCommand.Parameters.AddWithValue("name", item.Name);
                itemVersionCommand.Parameters.AddWithValue("media_type", item.MediaType);
                itemVersionCommand.Parameters.AddWithValue("size_bytes", item.SizeBytes);
                itemVersionCommand.Parameters.AddWithValue("sha256", item.PlaintextSha256);
                itemVersionCommand.Parameters.AddWithValue("actor", actorUserId);
                await itemVersionCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            const string setCurrentItemVersionSql = """
                UPDATE document_content_items
                SET current_item_version_id = @item_version_id
                WHERE tenant_id = @tenant_id
                  AND document_id = @document_id
                  AND content_item_id = @content_item_id
                """;
            await using var setCurrentItemVersion =
                new NpgsqlCommand(setCurrentItemVersionSql, connection, transaction);
            setCurrentItemVersion.Parameters.AddWithValue("item_version_id", itemVersionId);
            setCurrentItemVersion.Parameters.AddWithValue("tenant_id", tenantId);
            setCurrentItemVersion.Parameters.AddWithValue("document_id", documentId);
            setCurrentItemVersion.Parameters.AddWithValue("content_item_id", contentItemId);
            await setCurrentItemVersion.ExecuteNonQueryAsync(cancellationToken);
        }

        const string snapshotSql = """
            INSERT INTO document_revision_content_items
                (tenant_id, document_id, document_version_id,
                 content_item_id, item_version_id, ordinal)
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
            snapshot.Parameters.AddWithValue("version_id", versionId);
            snapshot.Parameters.AddWithValue("tenant_id", tenantId);
            snapshot.Parameters.AddWithValue("document_id", documentId);
            await snapshot.ExecuteNonQueryAsync(cancellationToken);
        }

        const string setCurrentVersion = """
            UPDATE documents SET current_version_id = @version_id, row_version = row_version + 1
            WHERE tenant_id = @tenant_id AND document_id = @document_id
            """;
        await using (var command = new NpgsqlCommand(setCurrentVersion, connection, transaction))
        {
            command.Parameters.AddWithValue("version_id", versionId);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        return new CopyDocumentResult(documentId, name);
    }

    private static async ValueTask<IReadOnlyList<CopyFolderSource>> ReadFolderSubtreeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid sourceFolderId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH RECURSIVE folder_tree AS (
                SELECT folder_id, parent_folder_id, name, 0 AS depth
                FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id
                  AND folder_id = @source_folder_id AND status = 'Active'
                UNION ALL
                SELECT child.folder_id, child.parent_folder_id, child.name, parent.depth + 1
                FROM repository_folders child
                JOIN folder_tree parent ON child.parent_folder_id = parent.folder_id
                WHERE child.tenant_id = @tenant_id AND child.room_id = @room_id
                  AND child.status = 'Active'
            )
            SELECT folder_id, parent_folder_id, name, depth
            FROM folder_tree ORDER BY depth, folder_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("source_folder_id", sourceFolderId);
        var values = new List<CopyFolderSource>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new CopyFolderSource(
                reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2), reader.GetInt32(3)));
        return values;
    }

    private static async ValueTask<IReadOnlyList<Guid>> ReadFolderDocumentIdsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid folderId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT document_id FROM documents
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
              AND status = 'Active' AND current_version_id IS NOT NULL
            ORDER BY document_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", folderId);
        var values = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(reader.GetGuid(0));
        return values;
    }

    private static async ValueTask<IReadOnlyList<CopyContentItemSource>> ReadCopyContentItemsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT ci.ordinal, civ.name, civ.media_type, civ.size_bytes, civ.plaintext_sha256,
                   a.object_id, a.artifact_type, a.page_number, a.ordinal, a.generation,
                   a.original_file_name
            FROM document_content_items ci
            JOIN document_content_item_versions civ
              ON civ.tenant_id = ci.tenant_id
             AND civ.content_item_id = ci.content_item_id
             AND civ.item_version_id = ci.current_item_version_id
            JOIN document_artifacts a
              ON a.tenant_id = civ.tenant_id
             AND a.document_id = civ.document_id
             AND a.artifact_id = civ.artifact_id
            WHERE ci.tenant_id = @tenant_id
              AND ci.document_id = @document_id
              AND ci.status = 'Active'
            ORDER BY ci.ordinal, ci.content_item_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        var values = new List<CopyContentItemSource>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new CopyContentItemSource(
                reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                reader.GetInt64(3), reader.GetString(4), reader.GetGuid(5),
                reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetInt32(8), reader.GetInt32(9), reader.GetString(10)));
        return values;
    }

    private static async ValueTask InsertFolderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid folderId,
        Guid? parentFolderId,
        string name,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO repository_folders
                (folder_id, tenant_id, room_id, parent_folder_id, name, status,
                 created_by, row_version, created_at, updated_at)
            VALUES
                (@folder_id, @tenant_id, @room_id, @parent_folder_id, @name, 'Active',
                 @actor, 1, now(), now())
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("folder_id", folderId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("parent_folder_id", NpgsqlDbType.Uuid, (object?)parentFolderId ?? DBNull.Value);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("actor", actorUserId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask EnsureDestinationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid? destinationFolderId,
        CancellationToken cancellationToken)
    {
        if (destinationFolderId is null) return;
        const string sql = """
            SELECT 1 FROM repository_folders
            WHERE tenant_id = @tenant_id AND room_id = @room_id
              AND folder_id = @folder_id AND status = 'Active'
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", destinationFolderId.Value);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new InvalidOperationException("The destination folder is unavailable in this room.");
    }

    private static async ValueTask<bool> IsFolderDescendantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid sourceFolderId,
        Guid destinationFolderId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH RECURSIVE descendants AS (
                SELECT folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id
                  AND parent_folder_id = @source_folder_id AND status = 'Active'
                UNION ALL
                SELECT child.folder_id
                FROM repository_folders child
                JOIN descendants parent ON child.parent_folder_id = parent.folder_id
                WHERE child.tenant_id = @tenant_id AND child.room_id = @room_id
                  AND child.status = 'Active'
            )
            SELECT EXISTS (SELECT 1 FROM descendants WHERE folder_id = @destination_folder_id)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("source_folder_id", sourceFolderId);
        command.Parameters.AddWithValue("destination_folder_id", destinationFolderId);
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    private static async ValueTask<string> ResolveUniqueNameAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid roomId,
        Guid? destinationFolderId,
        string sourceName,
        bool folder,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            var candidate = attempt == 0
                ? sourceName
                : CreateCopyName(sourceName, attempt);
            const string sql = """
                SELECT EXISTS (
                    SELECT 1 FROM repository_folders
                    WHERE tenant_id = @tenant_id AND room_id = @room_id
                      AND parent_folder_id IS NOT DISTINCT FROM @folder_id
                      AND status = 'Active' AND lower(name) = lower(@name)
                    UNION ALL
                    SELECT 1 FROM documents
                    WHERE tenant_id = @tenant_id AND room_id = @room_id
                      AND folder_id IS NOT DISTINCT FROM @folder_id
                      AND status = 'Active' AND lower(name) = lower(@name)
                )
                """;
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("room_id", roomId);
            command.Parameters.AddWithValue("folder_id", NpgsqlDbType.Uuid, (object?)destinationFolderId ?? DBNull.Value);
            command.Parameters.AddWithValue("name", candidate);
            if (await command.ExecuteScalarAsync(cancellationToken) is false) return candidate;
        }
        throw new InvalidOperationException($"A unique {(folder ? "folder" : "document")} name could not be generated.");
    }

    private static string CreateCopyName(string sourceName, int attempt)
    {
        var extensionIndex = sourceName.LastIndexOf('.');
        var hasExtension = extensionIndex > 0 && extensionIndex < sourceName.Length - 1;
        var stem = hasExtension ? sourceName[..extensionIndex] : sourceName;
        var extension = hasExtension ? sourceName[extensionIndex..] : string.Empty;
        var suffix = attempt == 1 ? " (copy)" : $" (copy {attempt})";
        var maximumStemLength = Math.Max(1, 255 - extension.Length - suffix.Length);
        if (stem.Length > maximumStemLength) stem = stem[..maximumStemLength];
        return stem + suffix + extension;
    }

    private static void AddOperationParameters(
        NpgsqlCommand command,
        string tenantId,
        Guid roomId,
        Guid itemId,
        Guid? destinationFolderId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("item_id", itemId);
        command.Parameters.AddWithValue(
            "destination_folder_id", NpgsqlDbType.Uuid, (object?)destinationFolderId ?? DBNull.Value);
    }

    private static void ValidateItemType(string itemType)
    {
        if (itemType is not ("Folder" or "Document"))
            throw new ArgumentException("Item type must be Folder or Document.", nameof(itemType));
    }

    private static async ValueTask<IReadOnlyList<RepositoryBreadcrumbItem>> ReadBreadcrumbsAsync(
        NpgsqlConnection connection,
        string tenantId,
        Guid roomId,
        Guid? folderId,
        CancellationToken cancellationToken)
    {
        if (folderId is null) return [];
        const string sql = """
            WITH RECURSIVE ancestors AS (
                SELECT folder_id, parent_folder_id, name, 0 AS depth
                FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                UNION ALL
                SELECT parent.folder_id, parent.parent_folder_id, parent.name, child.depth + 1
                FROM repository_folders parent
                JOIN ancestors child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            )
            SELECT folder_id, name FROM ancestors ORDER BY depth DESC
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", folderId.Value);
        var result = new List<RepositoryBreadcrumbItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new RepositoryBreadcrumbItem(reader.GetGuid(0), reader.GetString(1)));
        return result;
    }

    private static async ValueTask<RepositoryListLayoutResolution> ResolveListLayoutAsync(
        NpgsqlConnection connection, string tenantId, Guid userId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH RECURSIVE ancestors AS (
                SELECT folder_id, parent_folder_id, name, 0 AS depth
                FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                UNION ALL
                SELECT parent.folder_id, parent.parent_folder_id, parent.name, child.depth + 1
                FROM repository_folders parent
                JOIN ancestors child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            ), candidates AS (
                SELECT layout.layout_json, 'Folder'::text AS source_kind,
                       layout.folder_id AS source_folder_id, ancestor.name AS source_name,
                       ancestor.depth AS priority
                FROM ancestors ancestor
                JOIN repository_user_list_layouts layout
                  ON layout.tenant_id = @tenant_id AND layout.user_id = @user_id
                 AND layout.room_id = @room_id AND layout.folder_id = ancestor.folder_id
                UNION ALL
                SELECT layout.layout_json, 'Room'::text, NULL::uuid, room.display_name, 2147483647
                FROM repository_user_list_layouts layout
                JOIN rooms room ON room.tenant_id = layout.tenant_id AND room.room_id = layout.room_id
                WHERE layout.tenant_id = @tenant_id AND layout.user_id = @user_id
                  AND layout.room_id = @room_id AND layout.folder_id IS NULL
            )
            SELECT effective.layout_json::text, effective.source_kind,
                   effective.source_folder_id, effective.source_name,
                   local.layout_id IS NOT NULL, COALESCE(local.row_version, 0)
            FROM (SELECT 1) seed
            LEFT JOIN LATERAL (SELECT * FROM candidates ORDER BY priority LIMIT 1) effective ON true
            LEFT JOIN repository_user_list_layouts local
              ON local.tenant_id = @tenant_id AND local.user_id = @user_id
             AND local.room_id = @room_id AND local.folder_id IS NOT DISTINCT FROM @folder_id
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        AddListLayoutParameters(command, tenantId, userId, roomId, folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        JsonElement? layout = null;
        if (!reader.IsDBNull(0)) layout = JsonDocument.Parse(reader.GetString(0)).RootElement.Clone();
        return new RepositoryListLayoutResolution(
            layout,
            reader.IsDBNull(1) ? "Default" : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetBoolean(4),
            reader.GetInt64(5));
    }

    private static void AddListLayoutParameters(
        NpgsqlCommand command, string tenantId, Guid userId, Guid roomId, Guid? folderId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", NpgsqlDbType.Uuid, (object?)folderId ?? DBNull.Value);
    }

    private static void ValidateListLayout(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("version", out var version) || version.GetInt32() != 1 ||
            !value.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array ||
            columns.GetArrayLength() is < 5 or > 25)
            throw new ArgumentException("The repository list layout is invalid.");

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in columns.EnumerateArray())
        {
            if (!column.TryGetProperty("key", out var keyValue) || keyValue.GetString() is not { Length: > 0 } key ||
                !keys.Add(key) || !column.TryGetProperty("width", out var widthValue) ||
                !widthValue.TryGetInt32(out var width) || width is < 72 or > 720)
                throw new ArgumentException("The repository list layout contains an invalid column.");
        }
        if (!keys.Contains("system:name") || !keys.Contains("system:type") || !keys.Contains("system:size") ||
            !keys.Contains("system:modified") || !keys.Contains("system:status"))
            throw new ArgumentException("The repository list layout must contain all system columns.");
        if (value.TryGetProperty("sort", out var sort) && sort.ValueKind != JsonValueKind.Null)
        {
            var key = sort.TryGetProperty("key", out var sortKey) ? sortKey.GetString() : null;
            var direction = sort.TryGetProperty("direction", out var sortDirection) ? sortDirection.GetString() : null;
            if (key is null || !keys.Contains(key) || direction is not ("asc" or "desc"))
                throw new ArgumentException("The repository list sort is invalid.");
        }
    }

    private static void AddNavigationParameters(
        NpgsqlCommand command,
        string tenantId,
        Guid roomId,
        Guid? folderId,
        string? search,
        bool includeArchived)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", NpgsqlDbType.Uuid, (object?)folderId ?? DBNull.Value);
        command.Parameters.AddWithValue("search", NpgsqlDbType.Text, (object?)search ?? DBNull.Value);
        command.Parameters.AddWithValue("include_archived", includeArchived);
    }

    private static RepositoryFolderRecord ReadFolder(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
        reader.GetString(3), reader.GetString(4), reader.GetInt64(5), reader.GetString(6),
        reader.GetFieldValue<DateTimeOffset>(7), reader.GetFieldValue<DateTimeOffset>(8),
        reader.GetInt32(9), reader.GetInt32(10));

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 255)
            throw new ArgumentException("Name is required and must not exceed 255 characters.");
    }

    private sealed record CopyFolderSource(Guid FolderId, Guid? ParentFolderId, string Name, int Depth);
    private sealed record CopyContentItemSource(
        int ContentOrdinal,
        string Name,
        string MediaType,
        long SizeBytes,
        string PlaintextSha256,
        Guid ObjectId,
        string ArtifactType,
        int? PageNumber,
        int ArtifactOrdinal,
        int Generation,
        string OriginalFileName);
    private sealed record CopyDocumentResult(Guid DocumentId, string Name);
}
