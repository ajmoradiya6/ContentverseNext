using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentRepository(NpgsqlDataSource dataSource) : IDocumentRepository
{
    public async ValueTask<DocumentListPage> ListAsync(
        string tenantId,
        Guid? roomId,
        IReadOnlyCollection<Guid>? allowedRoomIds,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT d.document_id, d.room_id, d.name, d.content_type, d.size_bytes, d.status,
                   d.row_version, d.current_version_id, v.version_number, v.revision_number,
                   v.created_by, d.created_at, COALESCE(v.created_at, d.updated_at) AS modified_at,
                   count(*) OVER() AS total_count
            FROM documents d
            LEFT JOIN document_versions v
              ON v.tenant_id = d.tenant_id AND v.version_id = d.current_version_id
            WHERE d.tenant_id = @tenant_id
              AND d.status <> 'Deleted'
              AND (@room_id IS NULL OR d.room_id = @room_id)
              AND (@allowed_room_ids IS NULL OR d.room_id = ANY(@allowed_room_ids))
              AND (@search IS NULL OR d.name ILIKE '%' || @search || '%')
            ORDER BY COALESCE(v.created_at, d.updated_at) DESC, d.document_id
            LIMIT @take OFFSET @skip
            """;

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

        var items = new List<DocumentListItem>();
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(13);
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
                reader.GetFieldValue<DateTimeOffset>(12)));
        }

        return new DocumentListPage(items, total, skip, take);
    }

    public async ValueTask<DocumentRecord?> FindByIdAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT document_id, tenant_id, room_id, name, current_version_id, content_type,
                   size_bytes, status, row_version, created_at
            FROM documents WHERE tenant_id = @tenant_id AND document_id = @document_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDocument(reader) : null;
    }

    public async ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default)
    {
        const string headerSql = """
            SELECT d.document_id, d.tenant_id, d.room_id, d.name, d.current_version_id, d.content_type,
                   d.size_bytes, d.status, d.row_version, d.created_at,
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
        await using (var reader = await header.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            document = ReadDocument(reader);
            version = new DocumentVersionRecord(reader.GetGuid(10), reader.GetInt32(11), reader.GetInt32(12), reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetString(14), reader.GetString(15), reader.GetFieldValue<DateTimeOffset>(16));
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
        await using var artifactsReader = await artifactsCommand.ExecuteReaderAsync(cancellationToken);
        while (await artifactsReader.ReadAsync(cancellationToken))
        {
            artifacts.Add(new DocumentArtifactRecord(
                artifactsReader.GetGuid(0), artifactsReader.GetGuid(1), Enum.Parse<DocumentArtifactType>(artifactsReader.GetString(2)),
                artifactsReader.IsDBNull(3) ? null : artifactsReader.GetInt32(3), artifactsReader.GetInt32(4), artifactsReader.GetInt32(5),
                artifactsReader.GetString(6), artifactsReader.GetString(7), artifactsReader.GetInt64(8), artifactsReader.GetString(9),
                artifactsReader.GetFieldValue<DateTimeOffset>(10)));
        }
        return new DocumentManifest(document, version, artifacts);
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

    public async ValueTask<DocumentManifest> CommitVersionAsync(CommitDocumentVersionCommand value, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await EnsureStorageAsync(connection, transaction, value, cancellationToken);
            int versionNumber;
            if (value.IsNewDocument)
            {
                const string insertDocument = """
                    INSERT INTO documents
                        (document_id, tenant_id, room_id, name, current_version_object_key, content_type, size_bytes,
                         status, created_by, row_version, created_at, updated_at)
                    VALUES (@document_id, @tenant_id, @room_id, @name, NULL, @content_type, @size_bytes,
                            'Active', @actor, 1, now(), now())
                    """;
                await using var command = new NpgsqlCommand(insertDocument, connection, transaction);
                AddDocumentParameters(command, value);
                await command.ExecuteNonQueryAsync(cancellationToken);
                versionNumber = 1;
            }
            else
            {
                const string lockDocument = """
                    SELECT 1 FROM documents
                    WHERE tenant_id = @tenant_id AND document_id = @document_id AND status = 'Active'
                    FOR UPDATE
                    """;
                await using var command = new NpgsqlCommand(lockDocument, connection, transaction);
                command.Parameters.AddWithValue("tenant_id", value.TenantId);
                command.Parameters.AddWithValue("document_id", value.DocumentId);
                var result = await command.ExecuteScalarAsync(cancellationToken);
                if (result is null) throw new KeyNotFoundException("Document was not found for this tenant.");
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

            const string updateDocument = """
                UPDATE documents SET current_version_id = @version_id, name = @name, content_type = @content_type,
                    size_bytes = @size_bytes, row_version = row_version + 1, updated_at = now()
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                """;
            await using (var command = new NpgsqlCommand(updateDocument, connection, transaction))
            {
                AddDocumentParameters(command, value);
                command.Parameters.AddWithValue("version_id", value.VersionId);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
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

    private static void AddDocumentParameters(NpgsqlCommand command, CommitDocumentVersionCommand value)
    {
        command.Parameters.AddWithValue("document_id", value.DocumentId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("room_id", (object?)value.RoomId ?? DBNull.Value);
        command.Parameters.AddWithValue("name", value.DocumentName);
        command.Parameters.AddWithValue("content_type", value.ContentType);
        command.Parameters.AddWithValue("size_bytes", value.SizeBytes);
        command.Parameters.AddWithValue("actor", value.ActorUserId);
    }

    private static DocumentRecord ReadDocument(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetString(5), reader.GetInt64(6), reader.GetString(7),
        reader.GetInt64(8), reader.GetFieldValue<DateTimeOffset>(9));
}
