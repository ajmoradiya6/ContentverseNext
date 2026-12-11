using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.DocumentTypes;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentTypeRepository(NpgsqlDataSource dataSource) : IDocumentTypeRepository
{
    public async ValueTask<IReadOnlyList<DocumentTypeSummary>> ListAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT t.document_type_id, t.type_code, t.name, t.description, t.lifecycle_status,
                   t.room_scope,
                   (SELECT count(*)::integer FROM document_type_fields f
                    WHERE f.document_type_id = t.document_type_id AND f.is_retired = false),
                   (SELECT count(*)::integer FROM document_type_rooms r
                    WHERE r.document_type_id = t.document_type_id),
                   t.updated_at
            FROM document_types t
            WHERE t.tenant_id = @tenant_id
            ORDER BY CASE t.lifecycle_status WHEN 'Active' THEN 0 WHEN 'DraftOnly' THEN 1 ELSE 2 END,
                     lower(t.name)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<DocumentTypeSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new DocumentTypeSummary(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Enum.Parse<DocumentTypeLifecycleStatus>(reader.GetString(4)),
                Enum.Parse<DocumentTypeRoomScope>(reader.GetString(5)),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return results;
    }

    public async ValueTask<DocumentTypeDefinition?> FindAsync(
        string tenantId,
        Guid documentTypeId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadDefinitionAsync(connection, null, tenantId, documentTypeId, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DocumentTypeDefinition>> ListAvailableAsync(
        string tenantId,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT t.document_type_id
            FROM document_types t
            WHERE t.tenant_id = @tenant
              AND t.lifecycle_status = 'Active'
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
            ORDER BY lower(t.name), t.document_type_id
            """;
        var ids = new List<Guid>();
        await using (var command = dataSource.CreateCommand(sql))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("room", roomId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) ids.Add(reader.GetGuid(0));
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var results = new List<DocumentTypeDefinition>(ids.Count);
        foreach (var id in ids)
        {
            var definition = await ReadDefinitionAsync(connection, null, tenantId, id, cancellationToken);
            if (definition is not null) results.Add(definition);
        }
        return results;
    }

    public async ValueTask<DocumentTypeDefinition> SaveDraftAsync(
        SaveDocumentTypeDraftCommand value,
        CancellationToken cancellationToken = default)
    {
        DocumentTypeDefinitionValidator.ValidateDraft(value);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var documentTypeId = value.DocumentTypeId ?? Guid.NewGuid();
        DocumentTypeDefinition? before = null;

        if (value.DocumentTypeId is null)
        {
            const string insert = """
                INSERT INTO document_types (
                    document_type_id, tenant_id, type_code, lifecycle_status, row_version,
                    name, description, icon_key, room_scope, naming_pattern,
                    allow_multiple_files, maximum_document_size_bytes, default_workflow_id,
                    created_by, updated_by)
                VALUES (
                    @id, @tenant, @code, 'DraftOnly', 1,
                    @name, @description, @icon, @room_scope, @naming_pattern,
                    @allow_multiple, @max_size, @workflow_id, @user, @user)
                """;
            await using var command = new NpgsqlCommand(insert, connection, transaction);
            AddDefinitionParameters(command, value, documentTypeId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            var current = await LockAsync(connection, transaction, value.TenantId, documentTypeId, cancellationToken);
            if (current.LifecycleStatus == DocumentTypeLifecycleStatus.Archived)
                throw new InvalidOperationException("Archived document types cannot be edited.");
            if (current.RowVersion != value.ExpectedRowVersion)
                throw new DocumentTypeConcurrencyException(
                    "The document type changed after it was loaded. Refresh before saving.");
            if (!string.Equals(current.TypeCode, NormalizeCode(value.TypeCode), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The document type code cannot be changed after creation.");
            before = await ReadDefinitionAsync(
                connection, transaction, value.TenantId, documentTypeId, cancellationToken)
                ?? throw new DocumentTypeNotFoundException("Document type was not found.");

            const string update = """
                UPDATE document_types
                SET name = @name, description = @description, icon_key = @icon,
                    room_scope = @room_scope, naming_pattern = @naming_pattern,
                    allow_multiple_files = @allow_multiple,
                    maximum_document_size_bytes = @max_size,
                    default_workflow_id = @workflow_id,
                    updated_by = @user, updated_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND document_type_id = @id
                  AND row_version = @expected_row_version
                """;
            await using var command = new NpgsqlCommand(update, connection, transaction);
            AddDefinitionParameters(command, value, documentTypeId);
            command.Parameters.AddWithValue("expected_row_version", value.ExpectedRowVersion!.Value);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new DocumentTypeConcurrencyException(
                    "The document type changed after it was loaded. Refresh before saving.");
        }

        await ExecuteAsync(connection, transaction,
            "DELETE FROM document_type_fields WHERE document_type_id = @id",
            documentTypeId, cancellationToken);
        await ExecuteAsync(connection, transaction,
            "DELETE FROM document_type_rooms WHERE document_type_id = @id",
            documentTypeId, cancellationToken);

        foreach (var field in value.Fields ?? [])
            await InsertFieldAsync(connection, transaction, documentTypeId, field, cancellationToken);

        foreach (var roomId in value.RoomScope == DocumentTypeRoomScope.SelectedRooms
                     ? value.RoomIds?.Distinct() ?? []
                     : [])
        {
            const string insertRoom = """
                INSERT INTO document_type_rooms (document_type_id, room_id)
                SELECT @id, room_id FROM rooms
                WHERE tenant_id = @tenant AND room_id = @room_id
                """;
            await using var command = new NpgsqlCommand(insertRoom, connection, transaction);
            command.Parameters.AddWithValue("id", documentTypeId);
            command.Parameters.AddWithValue("tenant", value.TenantId);
            command.Parameters.AddWithValue("room_id", roomId);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new ArgumentException($"Room '{roomId}' does not belong to this organization.");
        }

        var saved = await ReadDefinitionAsync(
            connection, transaction, value.TenantId, documentTypeId, cancellationToken)
            ?? throw new DocumentTypeNotFoundException("The saved Document Type could not be reloaded.");
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.DocumentTypeSaved, documentTypeId, before, saved, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<DocumentTypeDefinition> ActivateAsync(
        string tenantId,
        Guid documentTypeId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, tenantId, documentTypeId, cancellationToken);
        if (current.RowVersion != expectedRowVersion)
            throw new DocumentTypeConcurrencyException(
                "The document type changed after it was loaded. Refresh before activating.");
        if (current.LifecycleStatus == DocumentTypeLifecycleStatus.Archived)
            throw new InvalidOperationException("Archived document types cannot be activated.");
        if (current.LifecycleStatus == DocumentTypeLifecycleStatus.Active)
            throw new InvalidOperationException("This document type is already active.");

        var definition = await ReadDefinitionAsync(
            connection, transaction, tenantId, documentTypeId, cancellationToken)
            ?? throw new DocumentTypeNotFoundException("Document type was not found.");
        DocumentTypeDefinitionValidator.ValidateForActivation(definition);
        await UpdateLifecycleAsync(
            connection, transaction, tenantId, documentTypeId, expectedRowVersion,
            DocumentTypeLifecycleStatus.Active, changedBy, cancellationToken);
        var saved = await ReadDefinitionAsync(
            connection, transaction, tenantId, documentTypeId, cancellationToken)
            ?? throw new DocumentTypeNotFoundException("The activated Document Type could not be reloaded.");
        await InsertAuditAsync(connection, transaction, tenantId, changedBy,
            AuditAction.DocumentTypeActivated, documentTypeId, definition, saved, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<DocumentTypeDefinition> ArchiveAsync(
        string tenantId,
        Guid documentTypeId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, tenantId, documentTypeId, cancellationToken);
        if (current.RowVersion != expectedRowVersion)
            throw new DocumentTypeConcurrencyException(
                "The document type changed after it was loaded. Refresh before archiving.");
        if (current.LifecycleStatus == DocumentTypeLifecycleStatus.Archived)
            throw new InvalidOperationException("This document type is already archived.");
        var before = await ReadDefinitionAsync(
            connection, transaction, tenantId, documentTypeId, cancellationToken)
            ?? throw new DocumentTypeNotFoundException("Document type was not found.");

        await UpdateLifecycleAsync(
            connection, transaction, tenantId, documentTypeId, expectedRowVersion,
            DocumentTypeLifecycleStatus.Archived, changedBy, cancellationToken);
        var saved = await ReadDefinitionAsync(
            connection, transaction, tenantId, documentTypeId, cancellationToken)
            ?? throw new DocumentTypeNotFoundException("The archived Document Type could not be reloaded.");
        await InsertAuditAsync(connection, transaction, tenantId, changedBy,
            AuditAction.DocumentTypeArchived, documentTypeId, before, saved, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    private static async ValueTask<DocumentTypeDefinition?> ReadDefinitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string tenantId,
        Guid documentTypeId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT document_type_id, tenant_id, type_code, lifecycle_status, row_version,
                   name, description, icon_key, room_scope, naming_pattern,
                   allow_multiple_files, maximum_document_size_bytes, default_workflow_id,
                   created_at, updated_at
            FROM document_types
            WHERE tenant_id = @tenant AND document_type_id = @id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", documentTypeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var header = new
        {
            Id = reader.GetGuid(0),
            Tenant = reader.GetString(1),
            Code = reader.GetString(2),
            Lifecycle = Enum.Parse<DocumentTypeLifecycleStatus>(reader.GetString(3)),
            RowVersion = reader.GetInt64(4),
            Name = reader.GetString(5),
            Description = reader.IsDBNull(6) ? null : reader.GetString(6),
            Icon = reader.IsDBNull(7) ? null : reader.GetString(7),
            RoomScope = Enum.Parse<DocumentTypeRoomScope>(reader.GetString(8)),
            NamingPattern = reader.IsDBNull(9) ? null : reader.GetString(9),
            Multiple = reader.GetBoolean(10),
            MaxSize = reader.IsDBNull(11) ? null : (long?)reader.GetInt64(11),
            Workflow = reader.IsDBNull(12) ? null : (Guid?)reader.GetGuid(12),
            Created = reader.GetFieldValue<DateTimeOffset>(13),
            Updated = reader.GetFieldValue<DateTimeOffset>(14)
        };
        await reader.CloseAsync();

        var roomIds = new List<Guid>();
        await using (var roomCommand = new NpgsqlCommand("""
            SELECT room_id FROM document_type_rooms
            WHERE document_type_id = @id ORDER BY room_id
            """, connection, transaction))
        {
            roomCommand.Parameters.AddWithValue("id", documentTypeId);
            await using var roomReader = await roomCommand.ExecuteReaderAsync(cancellationToken);
            while (await roomReader.ReadAsync(cancellationToken)) roomIds.Add(roomReader.GetGuid(0));
        }

        var fields = new List<DocumentMetadataFieldDefinition>();
        await using (var fieldCommand = new NpgsqlCommand("""
            SELECT field_id, field_key, label, field_type, ordinal, is_required, is_searchable,
                   is_sensitive, uniqueness_scope, default_value, options_json, help_text, is_retired
            FROM document_type_fields
            WHERE document_type_id = @id ORDER BY ordinal
            """, connection, transaction))
        {
            fieldCommand.Parameters.AddWithValue("id", documentTypeId);
            await using var fieldReader = await fieldCommand.ExecuteReaderAsync(cancellationToken);
            while (await fieldReader.ReadAsync(cancellationToken))
            {
                fields.Add(new DocumentMetadataFieldDefinition(
                    fieldReader.GetGuid(0),
                    fieldReader.GetString(1),
                    fieldReader.GetString(2),
                    Enum.Parse<DocumentMetadataFieldType>(fieldReader.GetString(3)),
                    fieldReader.GetInt32(4),
                    fieldReader.GetBoolean(5),
                    fieldReader.GetBoolean(6),
                    fieldReader.GetBoolean(7),
                    Enum.Parse<DocumentFieldUniquenessScope>(fieldReader.GetString(8)),
                    fieldReader.IsDBNull(9) ? null : fieldReader.GetString(9),
                    JsonSerializer.Deserialize<string[]>(fieldReader.GetString(10)) ?? [],
                    fieldReader.IsDBNull(11) ? null : fieldReader.GetString(11),
                    fieldReader.GetBoolean(12)));
            }
        }

        return new DocumentTypeDefinition(
            header.Id, header.Tenant, header.Code, header.Lifecycle, header.RowVersion,
            header.Name, header.Description, header.Icon, header.RoomScope, header.NamingPattern,
            header.Multiple, header.MaxSize, header.Workflow, roomIds, fields, header.Created, header.Updated);
    }

    private static async ValueTask<(string TypeCode, DocumentTypeLifecycleStatus LifecycleStatus, long RowVersion)> LockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentTypeId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT type_code, lifecycle_status, row_version
            FROM document_types
            WHERE tenant_id = @tenant AND document_type_id = @id
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", documentTypeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new DocumentTypeNotFoundException("Document type was not found.");
        return (
            reader.GetString(0),
            Enum.Parse<DocumentTypeLifecycleStatus>(reader.GetString(1)),
            reader.GetInt64(2));
    }

    private static async ValueTask UpdateLifecycleAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentTypeId,
        long expectedRowVersion,
        DocumentTypeLifecycleStatus status,
        string changedBy,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE document_types
            SET lifecycle_status = @status, updated_by = @user,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND document_type_id = @id
              AND row_version = @expected_row_version
            """, connection, transaction);
        command.Parameters.AddWithValue("status", status.ToString());
        command.Parameters.AddWithValue("user", changedBy);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", documentTypeId);
        command.Parameters.AddWithValue("expected_row_version", expectedRowVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new DocumentTypeConcurrencyException(
                "The document type changed after it was loaded. Refresh before continuing.");
    }

    private static async ValueTask InsertFieldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid documentTypeId,
        SaveDocumentMetadataFieldCommand field,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO document_type_fields (
                document_type_id, field_id, field_key, label, field_type, ordinal,
                is_required, is_searchable, is_sensitive, uniqueness_scope, default_value,
                options_json, help_text, is_retired)
            VALUES (
                @id, @field_id, @field_key, @label, @field_type, @ordinal,
                @required, @searchable, @sensitive, @unique_scope, @default_value,
                @options, @help_text, @retired)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", documentTypeId);
        command.Parameters.AddWithValue("field_id", field.FieldId ?? Guid.NewGuid());
        command.Parameters.AddWithValue("field_key", NormalizeCode(field.FieldKey));
        command.Parameters.AddWithValue("label", field.Label.Trim());
        command.Parameters.AddWithValue("field_type", field.FieldType.ToString());
        command.Parameters.AddWithValue("ordinal", field.Ordinal);
        command.Parameters.AddWithValue("required", field.IsRequired);
        command.Parameters.AddWithValue("searchable", field.IsSearchable);
        command.Parameters.AddWithValue("sensitive", field.IsSensitive);
        command.Parameters.AddWithValue("unique_scope", field.UniquenessScope.ToString());
        command.Parameters.AddWithValue("default_value", NpgsqlDbType.Text, (object?)field.DefaultValue?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("options", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(field.Options ?? []));
        command.Parameters.AddWithValue("help_text", NpgsqlDbType.Text, (object?)field.HelpText?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("retired", field.IsRetired);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddDefinitionParameters(
        NpgsqlCommand command,
        SaveDocumentTypeDraftCommand value,
        Guid documentTypeId)
    {
        command.Parameters.AddWithValue("id", documentTypeId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("code", NormalizeCode(value.TypeCode));
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("description", NpgsqlDbType.Text, (object?)value.Description?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("icon", NpgsqlDbType.Text, (object?)value.IconKey?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("room_scope", value.RoomScope.ToString());
        command.Parameters.AddWithValue("naming_pattern", NpgsqlDbType.Text, (object?)value.NamingPattern?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("allow_multiple", value.AllowMultipleFiles);
        command.Parameters.AddWithValue("max_size", NpgsqlDbType.Bigint, (object?)value.MaximumDocumentSizeBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("workflow_id", NpgsqlDbType.Uuid, (object?)value.DefaultWorkflowId ?? DBNull.Value);
        command.Parameters.AddWithValue("user", value.ChangedBy);
    }

    private static async ValueTask ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        Guid documentTypeId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", documentTypeId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string actor,
        string action,
        Guid documentTypeId,
        DocumentTypeDefinition? before,
        DocumentTypeDefinition after,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action, 'DocumentType', @entity_id,
                true, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("entity_id", documentTypeId.ToString());
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["typeCode"] = after.TypeCode,
                ["statusBefore"] = before?.LifecycleStatus.ToString() ?? "None",
                ["statusAfter"] = after.LifecycleStatus.ToString(),
                ["beforeDefinition"] = SerializeAuditSnapshot(before),
                ["afterDefinition"] = SerializeAuditSnapshot(after)
            }));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string SerializeAuditSnapshot(DocumentTypeDefinition? definition)
    {
        if (definition is null) return "null";
        return JsonSerializer.Serialize(new
        {
            definition.DocumentTypeId,
            definition.TypeCode,
            definition.LifecycleStatus,
            definition.RowVersion,
            definition.Name,
            definition.Description,
            definition.IconKey,
            definition.RoomScope,
            definition.NamingPattern,
            definition.AllowMultipleFiles,
            definition.MaximumDocumentSizeBytes,
            definition.DefaultWorkflowId,
            definition.RoomIds,
            Fields = definition.Fields.Select(field => new
            {
                field.FieldId,
                field.FieldKey,
                field.Label,
                field.FieldType,
                field.Ordinal,
                field.IsRequired,
                field.IsSearchable,
                field.IsSensitive,
                field.UniquenessScope,
                DefaultValue = field.IsSensitive ? null : field.DefaultValue,
                field.Options,
                field.HelpText,
                field.IsRetired
            })
        });
    }

    private static string NormalizeCode(string value)
        => DocumentTypeDefinitionValidator.NormalizeCode(value);
}
