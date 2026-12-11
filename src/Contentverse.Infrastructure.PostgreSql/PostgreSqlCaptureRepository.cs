using System.Text.Json;
using Contentverse.Contracts.Jobs;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCaptureRepository(NpgsqlDataSource dataSource) : ICaptureRepository, ICaptureStagingCleanupRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask<IReadOnlyList<CaptureProfile>> ListProfilesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT profile_id, tenant_id, name, source_kind, room_id, folder_id, document_type_id,
                   workflow_id, document_name_pattern, destination_path_pattern, default_metadata_json, scanner_settings_json,
                   automatic_processing_threshold, is_enabled, row_version, created_at, updated_at
            FROM capture_profiles
            WHERE tenant_id = @tenant_id AND deleted_at IS NULL
              AND name NOT LIKE '__quick_scan__:%'
            ORDER BY name, profile_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var result = new List<CaptureProfile>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadProfile(reader));
        return result;
    }

    public async ValueTask<CaptureProfile?> FindProfileAsync(
        string tenantId, Guid profileId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT profile_id, tenant_id, name, source_kind, room_id, folder_id, document_type_id,
                   workflow_id, document_name_pattern, destination_path_pattern, default_metadata_json, scanner_settings_json,
                   automatic_processing_threshold, is_enabled, row_version, created_at, updated_at
            FROM capture_profiles
            WHERE tenant_id = @tenant_id AND profile_id = @profile_id AND deleted_at IS NULL
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("profile_id", profileId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadProfile(reader) : null;
    }

    public async ValueTask<CaptureProfile> SaveProfileAsync(
        SaveCaptureProfileCommand command, CancellationToken cancellationToken = default)
    {
        CaptureProfileValidator.Validate(command);
        var profileId = command.ProfileId ?? Guid.NewGuid();
        if (command.ProfileId is null)
        {
            const string insert = """
                INSERT INTO capture_profiles (
                    profile_id, tenant_id, name, source_kind, room_id, folder_id, document_type_id,
                    workflow_id, document_name_pattern, destination_path_pattern, default_metadata_json, scanner_settings_json,
                    automatic_processing_threshold, is_enabled, created_by, updated_by)
                VALUES (
                    @profile_id, @tenant_id, @name, @source_kind, @room_id, @folder_id, @document_type_id,
                    @workflow_id, @document_name_pattern, @destination_path_pattern, @default_metadata_json::jsonb, @scanner_settings_json::jsonb,
                    @automatic_processing_threshold, @is_enabled, @changed_by, @changed_by)
                """;
            await using var insertCommand = dataSource.CreateCommand(insert);
            BindProfile(insertCommand, command, profileId);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            if (command.ExpectedRowVersion is null)
                throw new CaptureConcurrencyException("Expected row version is required when updating a capture profile.");
            const string update = """
                UPDATE capture_profiles
                SET name = @name, source_kind = @source_kind, room_id = @room_id, folder_id = @folder_id,
                    document_type_id = @document_type_id, workflow_id = @workflow_id,
                    document_name_pattern = @document_name_pattern,
                    destination_path_pattern = @destination_path_pattern,
                    default_metadata_json = @default_metadata_json::jsonb,
                    scanner_settings_json = @scanner_settings_json::jsonb,
                    automatic_processing_threshold = @automatic_processing_threshold,
                    is_enabled = @is_enabled, row_version = row_version + 1,
                    updated_by = @changed_by, updated_at = now()
                WHERE tenant_id = @tenant_id AND profile_id = @profile_id AND row_version = @expected_row_version
                """;
            await using var updateCommand = dataSource.CreateCommand(update);
            BindProfile(updateCommand, command, profileId);
            updateCommand.Parameters.AddWithValue("expected_row_version", command.ExpectedRowVersion.Value);
            if (await updateCommand.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new CaptureConcurrencyException("Capture profile changed or no longer exists.");
        }

        return await FindProfileAsync(command.TenantId, profileId, cancellationToken)
            ?? throw new CaptureNotFoundException("Capture profile could not be loaded after save.");
    }

    public async ValueTask<bool> DeleteProfileAsync(
        string tenantId, Guid profileId, long expectedRowVersion,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_profiles
            SET is_enabled = false, deleted_at = now(), row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant_id AND profile_id = @profile_id
              AND row_version = @expected_row_version AND deleted_at IS NULL
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("profile_id", profileId);
        command.Parameters.AddWithValue("expected_row_version", expectedRowVersion);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<IReadOnlyList<CaptureWatchEnrollment>> ListWatchEnrollmentsAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT watch_id, tenant_id, profile_id, created_by, is_enabled, last_heartbeat_at,
                   last_error, created_at, updated_at
            FROM capture_watch_enrollments
            WHERE tenant_id = @tenant_id
            ORDER BY created_at DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var result = new List<CaptureWatchEnrollment>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadWatchEnrollment(reader));
        return result;
    }

    public async ValueTask<CaptureWatchEnrollment> EnrollWatchAsync(
        Guid watchId, string tenantId, Guid profileId, string tokenHash, string createdBy,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO capture_watch_enrollments
                (watch_id, tenant_id, profile_id, agent_token_hash, created_by)
            VALUES (@watch_id, @tenant_id, @profile_id, @token_hash, @created_by)
            ON CONFLICT (tenant_id, profile_id) DO UPDATE
            SET watch_id = EXCLUDED.watch_id, agent_token_hash = EXCLUDED.agent_token_hash,
                created_by = EXCLUDED.created_by, is_enabled = true, last_heartbeat_at = NULL,
                last_error = NULL, updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("watch_id", watchId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("profile_id", profileId);
        command.Parameters.AddWithValue("token_hash", tokenHash);
        command.Parameters.AddWithValue("created_by", createdBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return (await ListWatchEnrollmentsAsync(tenantId, cancellationToken))
            .Single(item => item.ProfileId == profileId);
    }

    public async ValueTask<CaptureWatchEnrollment?> AuthenticateWatchAsync(
        Guid watchId, string tokenHash, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT watch_id, tenant_id, profile_id, created_by, is_enabled, last_heartbeat_at,
                   last_error, created_at, updated_at
            FROM capture_watch_enrollments
            WHERE watch_id = @watch_id AND agent_token_hash = @token_hash AND is_enabled = true
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("watch_id", watchId);
        command.Parameters.AddWithValue("token_hash", tokenHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWatchEnrollment(reader) : null;
    }

    public async ValueTask HeartbeatWatchAsync(
        Guid watchId, string tenantId, string? error, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_watch_enrollments
            SET last_heartbeat_at = now(), last_error = @last_error, updated_at = now()
            WHERE tenant_id = @tenant_id AND watch_id = @watch_id AND is_enabled = true
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("watch_id", watchId);
        command.Parameters.AddWithValue("last_error", Db(string.IsNullOrWhiteSpace(error) ? null : error.Trim()[..Math.Min(error.Trim().Length, 1000)]));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Watched-folder enrollment is disabled or unavailable.");
    }

    public async ValueTask<bool> DisableWatchAsync(
        Guid watchId, string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_watch_enrollments
            SET is_enabled = false, updated_at = now()
            WHERE tenant_id = @tenant_id AND watch_id = @watch_id AND is_enabled = true
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("watch_id", watchId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<CaptureSession> CreateSessionAsync(
        CreateCaptureSessionCommand command, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO capture_sessions (
                session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, agent_token_hash,
                expected_page_count, expires_at)
            VALUES (
                @session_id, @tenant_id, @profile_id, @source_kind, @room_id, @folder_id, @document_type_id,
                @document_type_row_version, @workflow_id, @workflow_version_number, @document_name_pattern, @destination_path_pattern,
                @default_metadata_json::jsonb, @scanner_settings_json::jsonb, @automatic_processing_threshold, @initiated_by,
                @agent_token_hash, @expected_page_count, @expires_at)
            """;
        await using var db = dataSource.CreateCommand(sql);
        db.Parameters.AddWithValue("session_id", command.SessionId);
        db.Parameters.AddWithValue("tenant_id", command.TenantId);
        db.Parameters.AddWithValue("profile_id", command.Profile.ProfileId);
        db.Parameters.AddWithValue("source_kind", command.Profile.SourceKind.ToString());
        db.Parameters.AddWithValue("room_id", command.Profile.RoomId);
        db.Parameters.AddWithValue("folder_id", Db(command.Profile.FolderId));
        db.Parameters.AddWithValue("document_type_id", command.Profile.DocumentTypeId);
        db.Parameters.AddWithValue("document_type_row_version", command.DocumentTypeRowVersion);
        db.Parameters.AddWithValue("workflow_id", Db(command.Profile.WorkflowId));
        db.Parameters.AddWithValue("workflow_version_number", Db(command.WorkflowVersionNumber));
        db.Parameters.AddWithValue("document_name_pattern", command.Profile.DocumentNamePattern);
        db.Parameters.AddWithValue("destination_path_pattern", Db(command.Profile.DestinationPathPattern));
        db.Parameters.AddWithValue("default_metadata_json", JsonSerializer.Serialize(command.Profile.DefaultMetadata, JsonOptions));
        db.Parameters.AddWithValue("scanner_settings_json", JsonSerializer.Serialize(command.Profile.ScannerSettings, JsonOptions));
        db.Parameters.AddWithValue("automatic_processing_threshold", command.Profile.AutomaticProcessingThreshold);
        db.Parameters.AddWithValue("initiated_by", command.InitiatedBy);
        db.Parameters.AddWithValue("agent_token_hash", command.AgentTokenHash);
        db.Parameters.AddWithValue("expected_page_count", Db(command.ExpectedPageCount));
        db.Parameters.AddWithValue("expires_at", command.ExpiresAt);
        await db.ExecuteNonQueryAsync(cancellationToken);
        return await FindSessionAsync(command.TenantId, command.SessionId, cancellationToken)
            ?? throw new CaptureNotFoundException("Capture session could not be loaded after creation.");
    }

    public async ValueTask<CaptureSourceSessionResult> CreateSourceSessionAsync(
        CreateCaptureSessionCommand command, CaptureSourceIdentity source,
        CancellationToken cancellationToken = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(source.Fingerprint, "^[0-9a-f]{64}$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new ArgumentException("Source fingerprint must be a lowercase SHA-256 value.");
        if (string.IsNullOrWhiteSpace(source.Name) || source.Name.Length > 255 ||
            string.IsNullOrWhiteSpace(source.RelativePath) || source.RelativePath.Length > 1000)
            throw new ArgumentException("Source identity name or relative path is invalid.");

        const string sql = """
            INSERT INTO capture_sessions (
                session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, agent_token_hash,
                expected_page_count, expires_at, source_fingerprint, source_name, source_relative_path, source_watch_id)
            VALUES (
                @session_id, @tenant_id, @profile_id, @source_kind, @room_id, @folder_id, @document_type_id,
                @document_type_row_version, @workflow_id, @workflow_version_number, @document_name_pattern, @destination_path_pattern,
                @default_metadata_json::jsonb, @scanner_settings_json::jsonb, @automatic_processing_threshold, @initiated_by,
                @agent_token_hash, @expected_page_count, @expires_at, @source_fingerprint, @source_name,
                @source_relative_path, @source_watch_id)
            ON CONFLICT (tenant_id, profile_id, source_fingerprint)
                WHERE source_fingerprint IS NOT NULL AND status NOT IN ('Failed', 'Expired', 'Duplicate')
            DO UPDATE SET
                agent_token_hash = CASE WHEN capture_sessions.status = 'Open'
                    THEN EXCLUDED.agent_token_hash ELSE capture_sessions.agent_token_hash END,
                expires_at = CASE WHEN capture_sessions.status = 'Open'
                    THEN GREATEST(capture_sessions.expires_at, EXCLUDED.expires_at) ELSE capture_sessions.expires_at END,
                updated_at = CASE WHEN capture_sessions.status = 'Open'
                    THEN now() ELSE capture_sessions.updated_at END
            RETURNING session_id, status
            """;
        await using var db = dataSource.CreateCommand(sql);
        BindSession(db, command);
        db.Parameters.AddWithValue("source_fingerprint", source.Fingerprint);
        db.Parameters.AddWithValue("source_name", source.Name.Trim());
        db.Parameters.AddWithValue("source_relative_path", source.RelativePath.Trim());
        db.Parameters.AddWithValue("source_watch_id", Db(source.WatchId));
        Guid sessionId;
        CaptureSessionStatus status;
        await using (var reader = await db.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            sessionId = reader.GetGuid(0);
            status = Enum.Parse<CaptureSessionStatus>(reader.GetString(1), true);
        }
        var session = await FindSessionAsync(command.TenantId, sessionId, cancellationToken)
            ?? throw new CaptureNotFoundException("Capture source session could not be loaded after creation.");
        var existed = sessionId != command.SessionId;
        return new(session, existed, !existed || status == CaptureSessionStatus.Open);
    }

    public async ValueTask<CaptureSourceFinalizationResult> FinalizeSourceIdentityAsync(
        string tenantId, Guid sessionId, string fingerprint, string sourceName, string sourceRelativePath,
        CancellationToken cancellationToken = default)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(fingerprint, "^[0-9a-f]{64}$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new ArgumentException("Source fingerprint must be a lowercase SHA-256 value.");
        if (string.IsNullOrWhiteSpace(sourceName) || sourceName.Length > 255 ||
            string.IsNullOrWhiteSpace(sourceRelativePath) || sourceRelativePath.Length > 1000)
            throw new ArgumentException("Source identity name or relative path is invalid.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string lockSql = "SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))";
        await using (var sourceLock = new NpgsqlCommand(lockSql, connection, transaction))
        {
            sourceLock.Parameters.AddWithValue("lock_key", $"{tenantId}|{fingerprint}");
            await sourceLock.ExecuteNonQueryAsync(cancellationToken);
        }

        Guid profileId;
        const string currentSql = """
            SELECT profile_id, status FROM capture_sessions
            WHERE tenant_id = @tenant_id AND session_id = @session_id FOR UPDATE
            """;
        await using (var current = new NpgsqlCommand(currentSql, connection, transaction))
        {
            current.Parameters.AddWithValue("tenant_id", tenantId);
            current.Parameters.AddWithValue("session_id", sessionId);
            await using var reader = await current.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new CaptureNotFoundException("Capture session was not found.");
            profileId = reader.GetGuid(0);
            if (!string.Equals(reader.GetString(1), CaptureSessionStatus.Open.ToString(), StringComparison.Ordinal))
                throw new CaptureStateException("Capture source identity can only be finalized for an open session.");
        }

        Guid? existingSessionId = null;
        CaptureSessionStatus? existingStatus = null;
        const string existingSql = """
            SELECT session_id, status FROM capture_sessions
            WHERE tenant_id = @tenant_id AND profile_id = @profile_id
              AND source_fingerprint = @fingerprint AND session_id <> @session_id
              AND status NOT IN ('Failed', 'Expired', 'Duplicate')
            ORDER BY created_at LIMIT 1
            """;
        await using (var existing = new NpgsqlCommand(existingSql, connection, transaction))
        {
            existing.Parameters.AddWithValue("tenant_id", tenantId);
            existing.Parameters.AddWithValue("profile_id", profileId);
            existing.Parameters.AddWithValue("fingerprint", fingerprint);
            existing.Parameters.AddWithValue("session_id", sessionId);
            await using var reader = await existing.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                existingSessionId = reader.GetGuid(0);
                existingStatus = Enum.Parse<CaptureSessionStatus>(reader.GetString(1), true);
            }
        }

        if (existingSessionId is Guid abandonedOpen && existingStatus == CaptureSessionStatus.Open)
        {
            const string transferSql = """
                UPDATE capture_sessions
                SET status = 'Duplicate', duplicate_of_session_id = @new_owner,
                    failure_code = 'DuplicateSourceOwnershipTransferred',
                    failure_message = 'A later completed upload took ownership of this source after intake stopped before queuing.',
                    updated_at = now(), completed_at = now()
                WHERE tenant_id = @tenant_id AND session_id = @abandoned_session_id AND status = 'Open'
                """;
            await using var transfer = new NpgsqlCommand(transferSql, connection, transaction);
            transfer.Parameters.AddWithValue("tenant_id", tenantId);
            transfer.Parameters.AddWithValue("abandoned_session_id", abandonedOpen);
            transfer.Parameters.AddWithValue("new_owner", sessionId);
            if (await transfer.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new CaptureStateException("Capture source ownership changed before it could be resumed.");
            existingSessionId = null;
            existingStatus = null;
        }

        if (existingSessionId is Guid duplicateOf)
        {
            const string duplicateSql = """
                UPDATE capture_sessions
                SET status = 'Duplicate', source_fingerprint = @fingerprint,
                    source_name = @source_name, source_relative_path = @source_relative_path,
                    duplicate_of_session_id = @duplicate_of, failure_code = 'DuplicateSourceSuppressed',
                    failure_message = 'This source batch was already accepted by another governed capture session.',
                    updated_at = now(), completed_at = now()
                WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'Open'
                """;
            await using var duplicate = new NpgsqlCommand(duplicateSql, connection, transaction);
            BindSourceFinalization(duplicate, tenantId, sessionId, fingerprint, sourceName, sourceRelativePath);
            duplicate.Parameters.AddWithValue("duplicate_of", duplicateOf);
            if (await duplicate.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new CaptureStateException("Capture session changed before duplicate suppression.");
        }
        else
        {
            const string acceptedSql = """
                UPDATE capture_sessions
                SET source_fingerprint = @fingerprint, source_name = @source_name,
                    source_relative_path = @source_relative_path, updated_at = now()
                WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'Open'
                """;
            await using var accepted = new NpgsqlCommand(acceptedSql, connection, transaction);
            BindSourceFinalization(accepted, tenantId, sessionId, fingerprint, sourceName, sourceRelativePath);
            if (await accepted.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new CaptureStateException("Capture session changed before source identity finalization.");
        }
        await transaction.CommitAsync(cancellationToken);
        var session = await FindSessionAsync(tenantId, sessionId, cancellationToken)
            ?? throw new CaptureNotFoundException("Capture session could not be loaded after source finalization.");
        return new(session, existingSessionId is not null, existingSessionId);
    }

    public ValueTask<CaptureSession?> FindSessionAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default) =>
        FindSessionCoreAsync("tenant_id = @tenant_id AND session_id = @session_id", tenantId, sessionId, null, cancellationToken);

    public async ValueTask<IReadOnlyList<CaptureSession>> ListResumableSessionsAsync(
        string tenantId, string initiatedBy, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                   document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                   default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, status,
                   expected_page_count, page_count, total_bytes, document_id, failure_code, failure_message,
                   automation_confidence, automation_result_json, review_approved,
                   expires_at, created_at, updated_at, completed_at
            FROM capture_sessions
            WHERE tenant_id = @tenant_id AND initiated_by = @initiated_by
              AND status IN ('Open', 'Queued', 'Processing', 'NeedsReview')
            ORDER BY updated_at DESC, session_id DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("initiated_by", initiatedBy);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 100));
        var result = new List<CaptureSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadSession(reader));
        return result;
    }

    public async ValueTask<IReadOnlyList<CaptureSession>> ListActiveSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                   document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                   default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, status,
                   expected_page_count, page_count, total_bytes, document_id, failure_code, failure_message,
                   automation_confidence, automation_result_json, review_approved,
                   expires_at, created_at, updated_at, completed_at
            FROM capture_sessions
            WHERE tenant_id = @tenant_id AND status IN ('Open', 'Queued', 'Processing')
            ORDER BY updated_at DESC, session_id DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<CaptureSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadSession(reader));
        return result;
    }

    public async ValueTask<IReadOnlyList<CaptureSession>> ListWorkbenchSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                   document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                   default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, status,
                   expected_page_count, page_count, total_bytes, document_id, failure_code, failure_message,
                   automation_confidence, automation_result_json, review_approved,
                   expires_at, created_at, updated_at, completed_at
            FROM capture_sessions
            WHERE tenant_id = @tenant_id
              AND status <> 'Expired'
              AND (status <> 'Open' OR page_count > 0)
            ORDER BY updated_at DESC, session_id DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<CaptureSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadSession(reader));
        return result;
    }

    public async ValueTask<IReadOnlyList<CaptureInboxSession>> ListInboxSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                   document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                   default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, status,
                   expected_page_count, page_count, total_bytes, document_id, failure_code, failure_message,
                   automation_confidence, automation_result_json, review_approved,
                   expires_at, created_at, updated_at, completed_at, inbox_retain_until
            FROM capture_sessions
            WHERE tenant_id = @tenant_id AND status = 'Open' AND page_count > 0
              AND (inbox_retain_until > now() OR (inbox_retain_until IS NULL AND expires_at > now()))
            ORDER BY updated_at DESC, session_id DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<CaptureInboxSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new CaptureInboxSession(ReadSession(reader), reader.IsDBNull(30)
                ? reader.GetFieldValue<DateTimeOffset>(26)
                : reader.GetFieldValue<DateTimeOffset>(30)));
        return result;
    }

    public async ValueTask<CaptureSession?> HoldSessionForIndexingAsync(
        string tenantId, Guid sessionId, DateTimeOffset retainUntil, string? pagePlanJson = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET scanner_settings_json = CASE WHEN @page_plan_json IS NULL THEN
                    jsonb_set(jsonb_set(scanner_settings_json, ARRAY[@held_key], to_jsonb('true'::text), true),
                        ARRAY[@complete_key], to_jsonb('true'::text), true)
                    ELSE jsonb_set(
                        jsonb_set(jsonb_set(scanner_settings_json, ARRAY[@held_key], to_jsonb('true'::text), true),
                            ARRAY[@complete_key], to_jsonb('true'::text), true),
                        ARRAY[@page_plan_key], to_jsonb(@page_plan_json::text), true) END,
                inbox_retain_until = @retain_until, updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id
              AND status = 'Open' AND page_count > 0 AND expires_at > now()
            RETURNING session_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("held_key", CaptureSessionSettings.InboxHeld);
        command.Parameters.AddWithValue("complete_key", CaptureSessionSettings.AcquisitionComplete);
        command.Parameters.AddWithValue("page_plan_key", CaptureSessionSettings.PagePlan);
        command.Parameters.Add("page_plan_json", NpgsqlDbType.Text).Value = Db(pagePlanJson);
        command.Parameters.AddWithValue("retain_until", retainUntil);
        return await command.ExecuteScalarAsync(cancellationToken) is null
            ? null
            : await FindSessionAsync(tenantId, sessionId, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<CaptureProcessingProgress>> ListProcessingProgressAsync(
        string tenantId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default)
    {
        if (sessionIds.Count == 0) return [];
        const string sql = """
            SELECT session_id, tenant_id, stage, current_item, completed_items, total_items, updated_at
            FROM capture_processing_progress
            WHERE tenant_id = @tenant_id AND session_id = ANY(@session_ids)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_ids", sessionIds.ToArray());
        var result = new List<CaptureProcessingProgress>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4), reader.GetInt32(5),
                reader.GetFieldValue<DateTimeOffset>(6)));
        return result;
    }

    public async ValueTask UpdateProcessingProgressAsync(
        string tenantId, Guid sessionId, string stage, string? currentItem,
        int completedItems, int totalItems, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stage) || stage.Length > 64) throw new ArgumentException("Capture stage is invalid.");
        if (completedItems < 0 || totalItems < 0 || completedItems > totalItems && totalItems > 0)
            throw new ArgumentOutOfRangeException(nameof(completedItems));
        currentItem = string.IsNullOrWhiteSpace(currentItem) ? null : currentItem.Trim()[..Math.Min(currentItem.Trim().Length, 500)];
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            INSERT INTO capture_processing_progress
                (tenant_id, session_id, stage, current_item, completed_items, total_items, updated_at)
            SELECT @tenant_id, @session_id, @stage, @current_item, @completed_items, @total_items, now()
            FROM owned
            ON CONFLICT (tenant_id, session_id) DO UPDATE
            SET stage = EXCLUDED.stage, current_item = EXCLUDED.current_item,
                completed_items = EXCLUDED.completed_items, total_items = EXCLUDED.total_items,
                updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        command.Parameters.AddWithValue("stage", stage.Trim());
        command.Parameters.AddWithValue("current_item", Db(currentItem));
        command.Parameters.AddWithValue("completed_items", completedItems);
        command.Parameters.AddWithValue("total_items", totalItems);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture progress cannot be updated after the processing lease is lost.");
    }

    public async ValueTask<IReadOnlyList<CaptureSession>> ListReviewSessionsAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                   document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                   default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, status,
                   expected_page_count, page_count, total_bytes, document_id, failure_code, failure_message,
                   automation_confidence, automation_result_json, review_approved,
                   expires_at, created_at, updated_at, completed_at
            FROM capture_sessions
            WHERE tenant_id = @tenant_id AND status = 'NeedsReview'
            ORDER BY updated_at, session_id
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<CaptureSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadSession(reader));
        return result;
    }

    public ValueTask<CaptureSession?> AuthenticateAgentAsync(
        Guid sessionId, string agentTokenHash, CancellationToken cancellationToken = default) =>
        FindSessionCoreAsync(
            "session_id = @session_id AND agent_token_hash = @agent_token_hash AND status = 'Open' AND expires_at > now()",
            null, sessionId, agentTokenHash, cancellationToken);

    public async ValueTask<bool> FailAgentSessionAsync(
        string tenantId, Guid sessionId, string failureCode, string failureMessage,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET status = 'Failed', failure_code = @failure_code, failure_message = @failure_message,
                updated_at = now(), completed_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'Open'
            RETURNING initiated_by, room_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("failure_code", failureCode);
        command.Parameters.AddWithValue("failure_message", failureMessage);
        string recipient;
        Guid roomId;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return false;
            }
            recipient = reader.GetString(0);
            roomId = reader.GetGuid(1);
        }
        await InsertCaptureFailureNotificationAsync(
            connection, transaction, tenantId, sessionId, roomId, recipient,
            failureCode, failureMessage, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask<bool> SetAgentAcquisitionStateAsync(
        string tenantId, Guid sessionId, bool complete, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET scanner_settings_json = jsonb_set(scanner_settings_json, ARRAY[@setting_key], to_jsonb(@setting_value::text), true),
                updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'Open' AND expires_at > now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("setting_key", CaptureSessionSettings.AcquisitionComplete);
        command.Parameters.AddWithValue("setting_value", complete.ToString());
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<CaptureSession?> RotateAgentTokenAsync(
        string tenantId, Guid sessionId, string agentTokenHash, DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET agent_token_hash = @token, expires_at = GREATEST(expires_at, @expires), updated_at = now()
            WHERE tenant_id = @tenant AND session_id = @session AND status = 'Open'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        command.Parameters.AddWithValue("token", agentTokenHash);
        command.Parameters.AddWithValue("expires", expiresAt);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return null;
        return await FindSessionAsync(tenantId, sessionId, cancellationToken);
    }

    public async ValueTask<CapturePageCommitResult> CommitPageAsync(
        CommitCapturePageCommand command, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        const string sessionSql = """
            SELECT status, expires_at
            FROM capture_sessions
            WHERE tenant_id = @tenant_id AND session_id = @session_id
            FOR UPDATE
            """;
        await using (var sessionCommand = new NpgsqlCommand(sessionSql, connection, transaction))
        {
            sessionCommand.Parameters.AddWithValue("tenant_id", command.TenantId);
            sessionCommand.Parameters.AddWithValue("session_id", command.SessionId);
            await using var reader = await sessionCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new CaptureNotFoundException("Capture session was not found.");
            if (!string.Equals(reader.GetString(0), CaptureSessionStatus.Open.ToString(), StringComparison.Ordinal) ||
                reader.GetFieldValue<DateTimeOffset>(1) <= DateTimeOffset.UtcNow)
                throw new CaptureStateException("Capture session is not open for page ingestion.");
        }

        const string existingSql = """
            SELECT page_id, session_id, tenant_id, ordinal, file_name, media_type, storage_id, object_key,
                   encryption_key_id, plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, captured_at
            FROM capture_pages
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND ordinal = @ordinal
            """;
        await using (var existingCommand = new NpgsqlCommand(existingSql, connection, transaction))
        {
            existingCommand.Parameters.AddWithValue("tenant_id", command.TenantId);
            existingCommand.Parameters.AddWithValue("session_id", command.SessionId);
            existingCommand.Parameters.AddWithValue("ordinal", command.Ordinal);
            await using var reader = await existingCommand.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existing = ReadPage(reader);
                if (!string.Equals(existing.PlaintextSha256, command.PlaintextSha256, StringComparison.OrdinalIgnoreCase))
                    throw new CaptureConcurrencyException($"Page ordinal {command.Ordinal} already contains different content.");
                await transaction.CommitAsync(cancellationToken);
                return new(existing, true);
            }
        }

        const string insertSql = """
            INSERT INTO capture_pages (
                page_id, tenant_id, session_id, ordinal, file_name, media_type, storage_id, object_key,
                encryption_key_id, plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, captured_at)
            VALUES (
                @page_id, @tenant_id, @session_id, @ordinal, @file_name, @media_type, @storage_id, @object_key,
                @encryption_key_id, @plaintext_size_bytes, @ciphertext_size_bytes, @plaintext_sha256, @captured_at)
            """;
        await using (var insertCommand = new NpgsqlCommand(insertSql, connection, transaction))
        {
            BindPage(insertCommand, command);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
        }
        const string updateSql = """
            UPDATE capture_sessions
            SET page_count = page_count + 1, total_bytes = total_bytes + @size_bytes, updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id
            """;
        await using (var update = new NpgsqlCommand(updateSql, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant_id", command.TenantId);
            update.Parameters.AddWithValue("session_id", command.SessionId);
            update.Parameters.AddWithValue("size_bytes", command.PlaintextSizeBytes);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(new CapturePage(
            command.PageId, command.SessionId, command.TenantId, command.Ordinal, command.FileName,
            command.MediaType, command.StorageId, command.ObjectKey, command.EncryptionKeyId,
            command.PlaintextSizeBytes, command.CiphertextSizeBytes, command.PlaintextSha256, command.CapturedAt), false);
    }

    public async ValueTask<IReadOnlyList<CapturePage>> ListPagesAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT page_id, session_id, tenant_id, ordinal, file_name, media_type, storage_id, object_key,
                   encryption_key_id, plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, captured_at
            FROM capture_pages
            WHERE tenant_id = @tenant_id AND session_id = @session_id
            ORDER BY ordinal
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        var result = new List<CapturePage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadPage(reader));
        return result;
    }

    public async ValueTask<CaptureSession> QueueSessionAsync(
        string tenantId, Guid sessionId, int? expectedPageCount, string? pagePlanJson = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET status = 'Queued', expected_page_count = COALESCE(@expected_page_count, expected_page_count),
                scanner_settings_json = CASE WHEN @page_plan_json IS NULL THEN scanner_settings_json
                    ELSE jsonb_set(scanner_settings_json, ARRAY[@page_plan_key], to_jsonb(@page_plan_json::text), true) END,
                updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'Open'
              AND (expires_at > now() OR inbox_retain_until > now()) AND page_count > 0
              AND (COALESCE(@expected_page_count, expected_page_count) IS NULL
                   OR page_count = COALESCE(@expected_page_count, expected_page_count))
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.Add("expected_page_count", NpgsqlDbType.Integer).Value = Db(expectedPageCount);
        command.Parameters.Add("page_plan_json", NpgsqlDbType.Text).Value = Db(pagePlanJson);
        command.Parameters.Add("page_plan_key", NpgsqlDbType.Text).Value = CaptureSessionSettings.PagePlan;
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture session is incomplete, expired, or no longer open.");
        return await FindSessionAsync(tenantId, sessionId, cancellationToken)
            ?? throw new CaptureNotFoundException("Capture session was not found after queueing.");
    }

    public async ValueTask<CaptureSession?> ClaimSessionAsync(
        string tenantId, Guid sessionId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            UPDATE capture_sessions AS session
            SET status = 'Processing', updated_at = now()
            FROM owned
            WHERE session.tenant_id = @tenant_id AND session.session_id = @session_id
              AND session.status IN ('Queued', 'Processing')
            RETURNING session.session_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        var claimed = await command.ExecuteScalarAsync(cancellationToken);
        return claimed is null ? null : await FindSessionAsync(tenantId, sessionId, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<CaptureDocumentCandidate>> SaveCandidatesAsync(
        string tenantId, Guid sessionId, IReadOnlyList<CaptureCandidateDefinition> candidates,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default)
    {
        if (candidates.Count == 0) throw new CaptureStateException("Capture batch did not contain document pages.");
        var existing = await ListCandidatesAsync(tenantId, sessionId, cancellationToken);
        if (existing.Count > 0) return ValidateCandidates(existing, candidates);

        const string sql = """
            INSERT INTO capture_document_candidates (
                candidate_id, tenant_id, session_id, ordinal, page_ordinals, separator_page_ordinal,
                directives_json, confidence)
            VALUES (
                @candidate_id, @tenant_id, @session_id, @ordinal, @page_ordinals, @separator_page_ordinal,
                @directives_json::jsonb, @confidence)
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await AssertOwnedCaptureJobAsync(
            connection, transaction, tenantId, sessionId, processingClaim, cancellationToken);
        foreach (var candidate in candidates)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("candidate_id", Guid.NewGuid());
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("session_id", sessionId);
            command.Parameters.AddWithValue("ordinal", candidate.Ordinal);
            command.Parameters.AddWithValue("page_ordinals", candidate.PageOrdinals.ToArray());
            command.Parameters.AddWithValue("separator_page_ordinal", Db(candidate.SeparatorPageOrdinal));
            command.Parameters.AddWithValue("directives_json", JsonSerializer.Serialize(candidate.Directives.Values, JsonOptions));
            command.Parameters.AddWithValue("confidence", candidate.Confidence);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var actorCommand = new NpgsqlCommand("""
            SELECT initiated_by
            FROM capture_sessions
            WHERE tenant_id = @tenant AND session_id = @session AND status = 'Processing'
            """, connection, transaction))
        {
            actorCommand.Parameters.AddWithValue("tenant", tenantId);
            actorCommand.Parameters.AddWithValue("session", sessionId);
            var actor = await actorCommand.ExecuteScalarAsync(cancellationToken) as string
                ?? throw new CaptureStateException("Capture session is no longer processing.");
            await InsertCaptureAuditAsync(connection, transaction, tenantId, actor,
                AuditAction.CaptureBatchSplit, sessionId, true, null,
                new Dictionary<string, string>
                {
                    ["candidateCount"] = candidates.Count.ToString(),
                    ["separatorCount"] = candidates.Count(candidate =>
                        candidate.SeparatorPageOrdinal is not null).ToString(),
                    ["documentPageCount"] = candidates.Sum(candidate => candidate.PageOrdinals.Count).ToString(),
                    ["attempt"] = processingClaim.Attempt.ToString()
                }, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return ValidateCandidates(await ListCandidatesAsync(tenantId, sessionId, cancellationToken), candidates);
    }

    public async ValueTask<IReadOnlyList<CaptureDocumentCandidate>> ListCandidatesAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT candidate_id, tenant_id, session_id, ordinal, page_ordinals, separator_page_ordinal,
                   directives_json, confidence, extracted_metadata_json, metadata_overrides_json,
                   extraction_confidence, extraction_result_json, document_type_id, document_type_row_version,
                   classification_confidence, classification_result_json, status, document_id, created_at, updated_at
            FROM capture_document_candidates
            WHERE tenant_id = @tenant_id AND session_id = @session_id
            ORDER BY ordinal
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        var result = new List<CaptureDocumentCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadCandidate(reader));
        return result;
    }

    public async ValueTask<CaptureProcessingCheckpoint?> FindProcessingCheckpointAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string checkpointSql = """
            SELECT initial_confidence, initial_result_json::text, candidate_results_json::text,
                   created_at, updated_at
            FROM capture_processing_checkpoints
            WHERE tenant_id = @tenant_id AND session_id = @session_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        decimal confidence;
        string initialResult;
        IReadOnlyList<CaptureProcessingCandidateResult> candidateResults;
        DateTimeOffset createdAt;
        DateTimeOffset updatedAt;
        await using (var command = new NpgsqlCommand(checkpointSql, connection))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("session_id", sessionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            confidence = reader.GetDecimal(0);
            initialResult = reader.GetString(1);
            candidateResults = JsonSerializer.Deserialize<CaptureProcessingCandidateResult[]>(reader.GetString(2), JsonOptions)
                ?? throw new CaptureStateException("Capture processing checkpoint is invalid.");
            createdAt = reader.GetFieldValue<DateTimeOffset>(3);
            updatedAt = reader.GetFieldValue<DateTimeOffset>(4);
        }

        const string artifactsSql = """
            SELECT artifact_id, tenant_id, session_id, candidate_ordinal, artifact_type, ordinal,
                   file_name, media_type, storage_id, object_key, encryption_key_id,
                   plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, created_at
            FROM capture_processing_artifacts
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND staging_deleted_at IS NULL
            ORDER BY candidate_ordinal, ordinal, artifact_id
            """;
        var artifacts = new List<CaptureProcessingArtifact>();
        await using (var command = new NpgsqlCommand(artifactsSql, connection))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("session_id", sessionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                artifacts.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetInt32(3),
                    reader.GetString(4), reader.GetInt32(5), reader.GetString(6), reader.GetString(7),
                    reader.GetString(8), reader.GetString(9), reader.GetString(10), reader.GetInt64(11),
                    reader.GetInt64(12), reader.GetString(13), reader.GetFieldValue<DateTimeOffset>(14)));
        }
        return new(tenantId, sessionId, confidence, initialResult, candidateResults, artifacts, createdAt, updatedAt);
    }

    public async ValueTask<CaptureProcessingCheckpoint> SaveProcessingCheckpointAsync(
        SaveCaptureProcessingCheckpointCommand value, CancellationToken cancellationToken = default)
    {
        if (value.CandidateResults.Count == 0)
            throw new CaptureStateException("Capture processing checkpoint requires candidate results.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await AssertOwnedCaptureJobAsync(connection, transaction, value.TenantId, value.SessionId,
            value.ProcessingClaim, cancellationToken);
        const string checkpointSql = """
            INSERT INTO capture_processing_checkpoints (
                tenant_id, session_id, initial_confidence, initial_result_json, candidate_results_json)
            VALUES (@tenant_id, @session_id, @initial_confidence, @initial_result_json::jsonb,
                    @candidate_results_json::jsonb)
            """;
        await using (var command = new NpgsqlCommand(checkpointSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", value.TenantId);
            command.Parameters.AddWithValue("session_id", value.SessionId);
            command.Parameters.AddWithValue("initial_confidence", value.InitialConfidence);
            command.Parameters.AddWithValue("initial_result_json", value.InitialResultJson);
            command.Parameters.AddWithValue("candidate_results_json", JsonSerializer.Serialize(value.CandidateResults, JsonOptions));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        const string artifactSql = """
            INSERT INTO capture_processing_artifacts (
                artifact_id, tenant_id, session_id, candidate_ordinal, artifact_type, ordinal,
                file_name, media_type, storage_id, object_key, encryption_key_id,
                plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256)
            VALUES (@artifact_id, @tenant_id, @session_id, @candidate_ordinal, @artifact_type, @ordinal,
                    @file_name, @media_type, @storage_id, @object_key, @encryption_key_id,
                    @plaintext_size_bytes, @ciphertext_size_bytes, @plaintext_sha256)
            """;
        foreach (var artifact in value.Artifacts)
        {
            await using var command = new NpgsqlCommand(artifactSql, connection, transaction);
            command.Parameters.AddWithValue("artifact_id", artifact.ArtifactId);
            command.Parameters.AddWithValue("tenant_id", value.TenantId);
            command.Parameters.AddWithValue("session_id", value.SessionId);
            command.Parameters.AddWithValue("candidate_ordinal", artifact.CandidateOrdinal);
            command.Parameters.AddWithValue("artifact_type", artifact.ArtifactType);
            command.Parameters.AddWithValue("ordinal", artifact.Ordinal);
            command.Parameters.AddWithValue("file_name", artifact.FileName);
            command.Parameters.AddWithValue("media_type", artifact.MediaType);
            command.Parameters.AddWithValue("storage_id", artifact.StorageId);
            command.Parameters.AddWithValue("object_key", artifact.ObjectKey);
            command.Parameters.AddWithValue("encryption_key_id", artifact.EncryptionKeyId);
            command.Parameters.AddWithValue("plaintext_size_bytes", artifact.PlaintextSizeBytes);
            command.Parameters.AddWithValue("ciphertext_size_bytes", artifact.CiphertextSizeBytes);
            command.Parameters.AddWithValue("plaintext_sha256", artifact.PlaintextSha256);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return await FindProcessingCheckpointAsync(value.TenantId, value.SessionId, cancellationToken)
            ?? throw new CaptureStateException("Capture processing checkpoint was not found after saving.");
    }

    public async ValueTask RecordCandidateClassificationAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, Guid documentTypeId,
        long documentTypeRowVersion, decimal confidence, string resultJson,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_document_candidates
            SET document_type_id = @document_type_id,
                document_type_row_version = @document_type_row_version,
                classification_confidence = @classification_confidence,
                classification_result_json = @classification_result_json::jsonb,
                updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND ordinal = @ordinal
              AND status <> 'Completed'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("document_type_id", documentTypeId);
        command.Parameters.AddWithValue("document_type_row_version", documentTypeRowVersion);
        command.Parameters.AddWithValue("classification_confidence", confidence);
        command.Parameters.AddWithValue("classification_result_json", resultJson);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture candidate is unavailable for Document Type classification.");
    }

    public async ValueTask RecordCandidateClassificationFromJobAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, Guid documentTypeId,
        long documentTypeRowVersion, decimal confidence, string resultJson,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            UPDATE capture_document_candidates AS candidate
            SET document_type_id = @document_type_id,
                document_type_row_version = @document_type_row_version,
                classification_confidence = @classification_confidence,
                classification_result_json = @classification_result_json::jsonb,
                updated_at = now()
            FROM owned
            WHERE candidate.tenant_id = @tenant_id AND candidate.session_id = @session_id
              AND candidate.ordinal = @ordinal AND candidate.status <> 'Completed'
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("document_type_id", documentTypeId);
        command.Parameters.AddWithValue("document_type_row_version", documentTypeRowVersion);
        command.Parameters.AddWithValue("classification_confidence", confidence);
        command.Parameters.AddWithValue("classification_result_json", resultJson);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture classification cannot be recorded after the processing lease is lost.");
    }

    public async ValueTask<Guid?> FindFinalizedDocumentAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT document_id
            FROM document_versions
            WHERE tenant_id = @tenant_id
              AND state = 'Committed'
              AND comment LIKE 'Created automatically from capture session %'
              AND comment = @comment
            ORDER BY created_at
            LIMIT 1
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("comment", CaptureDocumentMarker.Create(sessionId, candidateOrdinal));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is Guid documentId ? documentId : null;
    }

    public async ValueTask CompleteCandidateAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, Guid documentId,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            UPDATE capture_document_candidates AS candidate
            SET status = 'Completed', document_id = @document_id, updated_at = now()
            FROM owned
            WHERE candidate.tenant_id = @tenant_id AND candidate.session_id = @session_id
              AND candidate.ordinal = @ordinal
              AND (candidate.status = 'Detected'
                   OR (candidate.status = 'Completed' AND candidate.document_id = @document_id))
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("document_id", documentId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture document candidate could not be completed.");
    }

    public async ValueTask RecordCandidateExtractionAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, IReadOnlyDictionary<string, string?> metadata,
        decimal confidence, string resultJson, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_document_candidates
            SET extracted_metadata_json = @metadata::jsonb, extraction_confidence = @confidence,
                extraction_result_json = @result::jsonb, updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND ordinal = @ordinal
              AND status = 'Detected'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("metadata", JsonSerializer.Serialize(metadata, JsonOptions));
        command.Parameters.AddWithValue("confidence", confidence);
        command.Parameters.AddWithValue("result", resultJson);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture candidate extraction could not be recorded.");
    }

    public async ValueTask RecordCandidateExtractionFromJobAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, IReadOnlyDictionary<string, string?> metadata,
        decimal confidence, string resultJson, Guid documentTypeId, string documentTypeCode,
        DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_document_candidates AS candidate
            SET extracted_metadata_json = @metadata::jsonb, extraction_confidence = @confidence,
                extraction_result_json = @result::jsonb, updated_at = now()
            WHERE candidate.tenant_id = @tenant_id AND candidate.session_id = @session_id
              AND candidate.ordinal = @ordinal AND candidate.status = 'Detected'
              AND candidate.extraction_result_json IS NULL
            RETURNING candidate.candidate_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await AssertOwnedCaptureJobAsync(
            connection, transaction, tenantId, sessionId, processingClaim, cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("metadata", JsonSerializer.Serialize(metadata, JsonOptions));
        command.Parameters.AddWithValue("confidence", confidence);
        command.Parameters.AddWithValue("result", resultJson);
        var candidateId = await command.ExecuteScalarAsync(cancellationToken);
        if (candidateId is not Guid id)
            throw new CaptureStateException("Capture extraction cannot be recorded after the processing lease is lost.");
        await using (var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            SELECT @audit_id, @tenant_id, session.initiated_by, @action,
                   'CaptureDocumentCandidate', @entity_id, true, NULL, @audit_metadata, now()
            FROM capture_sessions AS session
            WHERE session.tenant_id = @tenant_id AND session.session_id = @session_id
            """, connection, transaction))
        {
            audit.Parameters.AddWithValue("audit_id", Guid.NewGuid());
            audit.Parameters.AddWithValue("tenant_id", tenantId);
            audit.Parameters.AddWithValue("session_id", sessionId);
            audit.Parameters.AddWithValue("action", AuditAction.CaptureMetadataExtracted);
            audit.Parameters.AddWithValue("entity_id", id.ToString());
            audit.Parameters.AddWithValue("audit_metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(
                new Dictionary<string, string>
                {
                    ["candidateOrdinal"] = candidateOrdinal.ToString(),
                    ["documentTypeId"] = documentTypeId.ToString(),
                    ["documentTypeCode"] = documentTypeCode,
                    ["fieldCount"] = metadata.Count.ToString(),
                    ["confidence"] = confidence.ToString("0.0000"),
                    ["attempt"] = processingClaim.Attempt.ToString()
                }));
            if (await audit.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new CaptureStateException("Capture extraction audit could not be recorded.");
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask SaveCandidateMetadataOverridesAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, IReadOnlyDictionary<string, string?> metadata,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_document_candidates c
            SET metadata_overrides_json = @metadata::jsonb, updated_at = now()
            FROM capture_sessions s
            WHERE c.tenant_id = @tenant_id AND c.session_id = @session_id AND c.ordinal = @ordinal
              AND c.status = 'Detected' AND s.tenant_id = c.tenant_id AND s.session_id = c.session_id
              AND s.status = 'NeedsReview'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("ordinal", candidateOrdinal);
        command.Parameters.AddWithValue("metadata", JsonSerializer.Serialize(metadata, JsonOptions));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture candidate is not available for metadata correction.");
    }

    public ValueTask CompleteSessionAsync(
        string tenantId, Guid sessionId, Guid documentId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default) =>
        SetTerminalStateAsync(tenantId, sessionId, CaptureSessionStatus.Completed, documentId, null, null,
            processingClaim, cancellationToken);

    public async ValueTask ReleaseSessionAsync(
        string tenantId, Guid sessionId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            UPDATE capture_sessions AS session
            SET status = 'Queued', updated_at = now()
            FROM owned
            WHERE session.tenant_id = @tenant_id AND session.session_id = @session_id
              AND session.status = 'Processing'
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture session could not be released for retry.");
    }

    public async ValueTask MarkSessionForReviewAsync(
        string tenantId, Guid sessionId, decimal confidence, string reasonCode, string resultJson,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            UPDATE capture_sessions AS session
            SET status = 'NeedsReview', automation_confidence = @confidence,
                automation_result_json = @result_json::jsonb, failure_code = @reason_code,
                failure_message = NULL, updated_at = now()
            FROM owned
            WHERE session.tenant_id = @tenant_id AND session.session_id = @session_id
              AND session.status = 'Processing'
            RETURNING session.initiated_by, session.automatic_processing_threshold
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        command.Parameters.AddWithValue("confidence", confidence);
        command.Parameters.AddWithValue("reason_code", reasonCode);
        command.Parameters.AddWithValue("result_json", resultJson);
        string actor;
        decimal threshold;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new CaptureStateException("Capture session could not be routed for review.");
            actor = reader.GetString(0);
            threshold = reader.GetDecimal(1);
        }
        await InsertCaptureAuditAsync(connection, transaction, tenantId, actor,
            AuditAction.CaptureSessionNeedsReview, sessionId, true, null,
            new Dictionary<string, string>
            {
                ["reasonCode"] = reasonCode,
                ["confidence"] = confidence.ToString("0.0000"),
                ["threshold"] = threshold.ToString("0.0000"),
                ["attempt"] = processingClaim.Attempt.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask RecordAutomationResultAsync(
        string tenantId, Guid sessionId, decimal confidence, string resultJson,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
                  AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
                  AND job_type = 'BatchScanImport'
                  AND metadata_json ->> 'captureSessionId' = @session_id::text
                FOR UPDATE
            )
            UPDATE capture_sessions AS session
            SET automation_confidence = @confidence, automation_result_json = @result_json::jsonb,
                updated_at = now()
            FROM owned
            WHERE session.tenant_id = @tenant_id AND session.session_id = @session_id
              AND session.status = 'Processing'
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddCaptureProcessingClaim(command, tenantId, sessionId, processingClaim);
        command.Parameters.AddWithValue("confidence", confidence);
        command.Parameters.AddWithValue("result_json", resultJson);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture automation result could not be recorded.");
    }

    public async ValueTask<CaptureSession> ApproveReviewAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET status = 'Queued', review_approved = true, failure_code = NULL,
                failure_message = NULL, updated_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'NeedsReview'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureStateException("Capture session is not waiting for review.");
        return await FindSessionAsync(tenantId, sessionId, cancellationToken)
            ?? throw new CaptureNotFoundException("Capture session was not found after review approval.");
    }

    public ValueTask FailSessionAsync(
        string tenantId, Guid sessionId, string failureCode, string failureMessage,
        DocumentProcessingWriteClaim processingClaim, CancellationToken cancellationToken = default) =>
        SetTerminalStateAsync(tenantId, sessionId, CaptureSessionStatus.Failed, null, failureCode,
            failureMessage, processingClaim, cancellationToken);

    public async ValueTask<CaptureStagingCleanupSweep> ClaimStagingCleanupAsync(
        DateTimeOffset at, TimeSpan completedRetention, TimeSpan failedRetention,
        TimeSpan leaseDuration, int limit, CancellationToken cancellationToken = default)
    {
        if (completedRetention < TimeSpan.Zero || failedRetention < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(completedRetention));
        if (leaseDuration < TimeSpan.FromMinutes(1) || leaseDuration > TimeSpan.FromHours(24))
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        limit = Math.Clamp(limit, 1, 500);
        var claimId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        const string expireSql = """
            UPDATE capture_sessions
            SET status = 'Expired',
                failure_code = CASE WHEN inbox_retain_until IS NOT NULL THEN 'CaptureInboxExpired' ELSE 'CaptureSessionExpired' END,
                failure_message = CASE WHEN inbox_retain_until IS NOT NULL
                    THEN 'Capture Inbox retention ended before indexing was started.'
                    ELSE 'Capture intake was not completed before its secure session token expired.' END,
                completed_at = @at, updated_at = @at
            WHERE status = 'Open' AND expires_at <= @at
              AND (inbox_retain_until IS NULL OR inbox_retain_until <= @at)
            RETURNING session_id, tenant_id, initiated_by, page_count, total_bytes
            """;
        var expired = new List<ExpiredCaptureSession>();
        await using (var expire = new NpgsqlCommand(expireSql, connection, transaction))
        {
            expire.Parameters.AddWithValue("at", at);
            await using var reader = await expire.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                expired.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    reader.GetInt32(3), reader.GetInt64(4)));
        }

        const string claimSql = """
            WITH candidates AS (
                SELECT session_id
                FROM capture_sessions
                WHERE status IN ('Completed', 'Failed', 'Expired', 'Duplicate')
                  AND staging_cleanup_completed_at IS NULL
                  AND (staging_cleanup_claim_id IS NULL OR staging_cleanup_lease_expires_at <= @at)
                  AND ((status = 'Completed' AND COALESCE(completed_at, updated_at) <= @completed_before)
                    OR (status IN ('Failed', 'Expired', 'Duplicate') AND COALESCE(completed_at, updated_at) <= @failed_before))
                ORDER BY COALESCE(completed_at, updated_at), session_id
                FOR UPDATE SKIP LOCKED
                LIMIT @limit
            )
            UPDATE capture_sessions AS session
            SET staging_cleanup_claim_id = @claim_id,
                staging_cleanup_lease_expires_at = @lease_expires_at,
                staging_cleanup_attempts = staging_cleanup_attempts + 1,
                staging_cleanup_error = NULL
            FROM candidates
            WHERE session.session_id = candidates.session_id
            RETURNING session.session_id, session.tenant_id, session.initiated_by,
                      session.status, session.staging_cleanup_attempts
            """;
        var claimedSessions = new List<(Guid SessionId, string TenantId, string InitiatedBy,
            CaptureSessionStatus Status, int Attempt)>();
        await using (var claim = new NpgsqlCommand(claimSql, connection, transaction))
        {
            claim.Parameters.AddWithValue("at", at);
            claim.Parameters.AddWithValue("completed_before", at - completedRetention);
            claim.Parameters.AddWithValue("failed_before", at - failedRetention);
            claim.Parameters.AddWithValue("lease_expires_at", at + leaseDuration);
            claim.Parameters.AddWithValue("claim_id", claimId);
            claim.Parameters.AddWithValue("limit", limit);
            await using var reader = await claim.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                claimedSessions.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    Enum.Parse<CaptureSessionStatus>(reader.GetString(3)), reader.GetInt32(4)));
        }

        const string pagesSql = """
            SELECT page_id, session_id, tenant_id, ordinal, file_name, media_type, storage_id, object_key,
                   encryption_key_id, plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, captured_at
            FROM capture_pages
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND staging_deleted_at IS NULL
            ORDER BY ordinal
            """;
        const string uploadChunksSql = """
            SELECT c.upload_id, c.chunk_ordinal, c.byte_offset, c.length_bytes, c.storage_id,
                   c.object_key, c.encryption_key_id, c.ciphertext_size_bytes, c.plaintext_sha256
            FROM capture_resumable_upload_chunks c
            JOIN capture_resumable_uploads u ON u.upload_id = c.upload_id
            WHERE u.tenant_id = @tenant_id AND u.session_id = @session_id
            ORDER BY c.upload_id, c.chunk_ordinal
            """;
        const string processingArtifactsSql = """
            SELECT artifact_id, tenant_id, session_id, candidate_ordinal, artifact_type, ordinal,
                   file_name, media_type, storage_id, object_key, encryption_key_id,
                   plaintext_size_bytes, ciphertext_size_bytes, plaintext_sha256, created_at
            FROM capture_processing_artifacts
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND staging_deleted_at IS NULL
            ORDER BY candidate_ordinal, ordinal, artifact_id
            """;
        var claims = new List<CaptureStagingCleanupClaim>(claimedSessions.Count);
        foreach (var item in claimedSessions)
        {
            var pages = new List<CapturePage>();
            await using var command = new NpgsqlCommand(pagesSql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", item.TenantId);
            command.Parameters.AddWithValue("session_id", item.SessionId);
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken)) pages.Add(ReadPage(reader));
            var uploadChunks = new List<CaptureUploadChunk>();
            await using var chunksCommand = new NpgsqlCommand(uploadChunksSql, connection, transaction);
            chunksCommand.Parameters.AddWithValue("tenant_id", item.TenantId);
            chunksCommand.Parameters.AddWithValue("session_id", item.SessionId);
            await using (var chunksReader = await chunksCommand.ExecuteReaderAsync(cancellationToken))
                while (await chunksReader.ReadAsync(cancellationToken))
                    uploadChunks.Add(new(chunksReader.GetGuid(0), chunksReader.GetInt32(1), chunksReader.GetInt64(2),
                        chunksReader.GetInt32(3), chunksReader.GetString(4), chunksReader.GetString(5),
                        chunksReader.GetString(6), chunksReader.GetInt64(7), chunksReader.GetString(8)));
            var processingArtifacts = new List<CaptureProcessingArtifact>();
            await using var artifactsCommand = new NpgsqlCommand(processingArtifactsSql, connection, transaction);
            artifactsCommand.Parameters.AddWithValue("tenant_id", item.TenantId);
            artifactsCommand.Parameters.AddWithValue("session_id", item.SessionId);
            await using (var artifactsReader = await artifactsCommand.ExecuteReaderAsync(cancellationToken))
                while (await artifactsReader.ReadAsync(cancellationToken))
                    processingArtifacts.Add(new(artifactsReader.GetGuid(0), artifactsReader.GetString(1), artifactsReader.GetGuid(2),
                        artifactsReader.GetInt32(3), artifactsReader.GetString(4), artifactsReader.GetInt32(5),
                        artifactsReader.GetString(6), artifactsReader.GetString(7), artifactsReader.GetString(8),
                        artifactsReader.GetString(9), artifactsReader.GetString(10), artifactsReader.GetInt64(11),
                        artifactsReader.GetInt64(12), artifactsReader.GetString(13),
                        artifactsReader.GetFieldValue<DateTimeOffset>(14)));
            claims.Add(new(claimId, item.SessionId, item.TenantId, item.InitiatedBy,
                item.Status, item.Attempt, pages, uploadChunks, processingArtifacts));
        }
        await transaction.CommitAsync(cancellationToken);
        return new(expired, claims);
    }

    public async ValueTask<bool> CompleteStagingCleanupAsync(
        string tenantId, Guid sessionId, Guid claimId, DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string verifySql = """
            SELECT 1 FROM capture_sessions
            WHERE tenant_id = @tenant_id AND session_id = @session_id
              AND staging_cleanup_claim_id = @claim_id
              AND staging_cleanup_completed_at IS NULL
            FOR UPDATE
            """;
        await using (var verify = new NpgsqlCommand(verifySql, connection, transaction))
        {
            verify.Parameters.AddWithValue("tenant_id", tenantId);
            verify.Parameters.AddWithValue("session_id", sessionId);
            verify.Parameters.AddWithValue("claim_id", claimId);
            if (await verify.ExecuteScalarAsync(cancellationToken) is null) return false;
        }
        const string pagesSql = """
            UPDATE capture_pages SET staging_deleted_at = @completed_at
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND staging_deleted_at IS NULL
            """;
        await using (var pages = new NpgsqlCommand(pagesSql, connection, transaction))
        {
            pages.Parameters.AddWithValue("tenant_id", tenantId);
            pages.Parameters.AddWithValue("session_id", sessionId);
            pages.Parameters.AddWithValue("completed_at", completedAt);
            await pages.ExecuteNonQueryAsync(cancellationToken);
        }
        const string processingSql = """
            UPDATE capture_processing_artifacts SET staging_deleted_at = @completed_at
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND staging_deleted_at IS NULL
            """;
        await using (var processing = new NpgsqlCommand(processingSql, connection, transaction))
        {
            processing.Parameters.AddWithValue("tenant_id", tenantId);
            processing.Parameters.AddWithValue("session_id", sessionId);
            processing.Parameters.AddWithValue("completed_at", completedAt);
            await processing.ExecuteNonQueryAsync(cancellationToken);
        }
        const string uploadsSql = """
            DELETE FROM capture_resumable_uploads
            WHERE tenant_id = @tenant_id AND session_id = @session_id
            """;
        await using (var uploads = new NpgsqlCommand(uploadsSql, connection, transaction))
        {
            uploads.Parameters.AddWithValue("tenant_id", tenantId);
            uploads.Parameters.AddWithValue("session_id", sessionId);
            await uploads.ExecuteNonQueryAsync(cancellationToken);
        }
        const string sessionSql = """
            UPDATE capture_sessions
            SET staging_cleanup_completed_at = @completed_at,
                staging_cleanup_claim_id = NULL, staging_cleanup_lease_expires_at = NULL,
                staging_cleanup_error = NULL
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND staging_cleanup_claim_id = @claim_id
            """;
        await using (var session = new NpgsqlCommand(sessionSql, connection, transaction))
        {
            session.Parameters.AddWithValue("tenant_id", tenantId);
            session.Parameters.AddWithValue("session_id", sessionId);
            session.Parameters.AddWithValue("claim_id", claimId);
            session.Parameters.AddWithValue("completed_at", completedAt);
            await session.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask<bool> FailStagingCleanupAsync(
        string tenantId, Guid sessionId, Guid claimId, string error,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_sessions
            SET staging_cleanup_claim_id = NULL, staging_cleanup_lease_expires_at = NULL,
                staging_cleanup_error = @error
            WHERE tenant_id = @tenant_id AND session_id = @session_id
              AND staging_cleanup_claim_id = @claim_id AND staging_cleanup_completed_at IS NULL
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("claim_id", claimId);
        command.Parameters.AddWithValue("error", error.Length <= 2000 ? error : error[..2000]);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<CaptureOperationsHealth> GetHealthAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH session_health AS (
                SELECT count(*) FILTER (WHERE status = 'Open') AS open_count,
                       count(*) FILTER (WHERE status = 'Queued') AS queued_count,
                       count(*) FILTER (WHERE status = 'Processing') AS processing_count,
                       count(*) FILTER (WHERE status = 'NeedsReview') AS review_count,
                       count(*) FILTER (WHERE status = 'Completed') AS completed_count,
                       count(*) FILTER (WHERE status = 'Failed') AS failed_count,
                       count(*) FILTER (WHERE status = 'Expired') AS expired_count,
                       count(*) FILTER (WHERE status = 'Processing' AND updated_at < now() - interval '2 hours') AS stale_processing_count,
                       count(*) FILTER (WHERE status = 'Open' AND expires_at <= now()) AS overdue_open_count,
                       count(*) FILTER (WHERE staging_cleanup_error IS NOT NULL AND staging_cleanup_completed_at IS NULL) AS cleanup_failure_count,
                       count(*) FILTER (WHERE staging_cleanup_claim_id IS NOT NULL AND staging_cleanup_lease_expires_at > now()) AS active_cleanup_lease_count,
                       COALESCE(sum(page_count), 0) AS page_count,
                       COALESCE(sum(total_bytes), 0) AS captured_bytes
                FROM capture_sessions
                WHERE tenant_id = @tenant_id
            ), staging_health AS (
                SELECT count(*) AS object_count,
                       COALESCE(sum(page.ciphertext_size_bytes), 0) AS staging_bytes,
                       min(COALESCE(session.completed_at, session.updated_at)) AS oldest_staging_at
                FROM capture_pages page
                JOIN capture_sessions session
                  ON session.tenant_id = page.tenant_id AND session.session_id = page.session_id
                WHERE page.tenant_id = @tenant_id AND page.staging_deleted_at IS NULL
                  AND session.status IN ('Completed', 'Failed', 'Expired', 'Duplicate')
            ), watch_health AS (
                SELECT count(*) FILTER (WHERE is_enabled AND last_error IS NOT NULL) AS watch_error_count
                FROM capture_watch_enrollments
                WHERE tenant_id = @tenant_id
            ), alert_health AS (
                SELECT COALESCE(is_active, false) AS is_active, activated_at, last_notification_at
                FROM capture_health_alert_state WHERE tenant_id = @tenant_id
            )
            SELECT session_health.open_count, session_health.queued_count, session_health.processing_count,
                   session_health.review_count, session_health.completed_count, session_health.failed_count,
                   session_health.page_count, session_health.captured_bytes, session_health.expired_count,
                   staging_health.object_count, staging_health.staging_bytes,
                   session_health.cleanup_failure_count, session_health.active_cleanup_lease_count,
                   session_health.stale_processing_count, session_health.overdue_open_count,
                   watch_health.watch_error_count, staging_health.oldest_staging_at,
                   COALESCE(alert_health.is_active, false), alert_health.activated_at, alert_health.last_notification_at
            FROM session_health CROSS JOIN staging_health CROSS JOIN watch_health
            LEFT JOIN alert_health ON true
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7),
            reader.GetInt64(8), reader.GetInt64(9), reader.GetInt64(10), reader.GetInt64(11),
            reader.GetInt64(12), reader.GetInt64(13), reader.GetInt64(14), reader.GetInt64(15),
            reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16), reader.GetBoolean(17),
            reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18),
            reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19), DateTimeOffset.UtcNow);
    }

    private async ValueTask<CaptureSession?> FindSessionCoreAsync(
        string predicate, string? tenantId, Guid sessionId, string? agentTokenHash, CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT session_id, tenant_id, profile_id, source_kind, room_id, folder_id, document_type_id,
                   document_type_row_version, workflow_id, workflow_version_number, document_name_pattern, destination_path_pattern,
                   default_metadata_json, scanner_settings_json, automatic_processing_threshold, initiated_by, status,
                   expected_page_count, page_count, total_bytes, document_id, failure_code, failure_message,
                   automation_confidence, automation_result_json, review_approved,
                   expires_at, created_at, updated_at, completed_at
            FROM capture_sessions
            WHERE {predicate}
            """;
        await using var command = dataSource.CreateCommand(sql);
        if (tenantId is not null) command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        if (agentTokenHash is not null) command.Parameters.AddWithValue("agent_token_hash", agentTokenHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSession(reader) : null;
    }

    private async ValueTask SetTerminalStateAsync(
        string tenantId, Guid sessionId, CaptureSessionStatus status, Guid? documentId,
        string? failureCode, string? failureMessage, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE capture_sessions
            SET status = @status, document_id = @document_id, failure_code = @failure_code,
                failure_message = @failure_message, updated_at = now(), completed_at = now()
            WHERE tenant_id = @tenant_id AND session_id = @session_id AND status = 'Processing'
            RETURNING initiated_by, room_id, page_count
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await AssertOwnedCaptureJobAsync(
            connection, transaction, tenantId, sessionId, processingClaim, cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("status", status.ToString());
        command.Parameters.AddWithValue("document_id", Db(documentId));
        command.Parameters.AddWithValue("failure_code", Db(failureCode));
        command.Parameters.AddWithValue("failure_message", Db(failureMessage));
        string recipient;
        Guid roomId;
        int pageCount;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new CaptureStateException("Capture session is no longer processing.");
            }
            recipient = reader.GetString(0);
            roomId = reader.GetGuid(1);
            pageCount = reader.GetInt32(2);
        }
        if (status == CaptureSessionStatus.Failed)
            await InsertCaptureFailureNotificationAsync(
                connection, transaction, tenantId, sessionId, roomId, recipient,
                failureCode ?? "CaptureProcessingFailed",
                failureMessage ?? "The capture session could not be processed.",
                cancellationToken);
        var documentCount = 0;
        if (status == CaptureSessionStatus.Completed)
        {
            await using var count = new NpgsqlCommand("""
                SELECT count(*)::integer
                FROM capture_document_candidates
                WHERE tenant_id = @tenant AND session_id = @session AND status = 'Completed'
                """, connection, transaction);
            count.Parameters.AddWithValue("tenant", tenantId);
            count.Parameters.AddWithValue("session", sessionId);
            documentCount = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken));
        }
        await InsertCaptureAuditAsync(connection, transaction, tenantId, recipient,
            status == CaptureSessionStatus.Completed
                ? AuditAction.CaptureSessionCompleted
                : AuditAction.CaptureSessionFailed,
            sessionId, status == CaptureSessionStatus.Completed,
            status == CaptureSessionStatus.Failed ? failureMessage : null,
            new Dictionary<string, string>
            {
                ["documentId"] = documentId?.ToString() ?? string.Empty,
                ["documentCount"] = documentCount.ToString(),
                ["pageCount"] = pageCount.ToString(),
                ["failureCode"] = failureCode ?? string.Empty,
                ["attempt"] = processingClaim.Attempt.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async ValueTask InsertCaptureAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string actor,
        string action, Guid sessionId, bool succeeded, string? failureReason,
        IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (
                @id, @tenant, @actor, @action, 'CaptureSession', @entity,
                @succeeded, @failure, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("entity", sessionId.ToString());
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("failure", (object?)failureReason ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertCaptureFailureNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid sessionId,
        Guid roomId,
        string recipientUserId,
        string failureCode,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        await PostgreSqlUserNotificationPublisher.PublishAsync(
            connection, transaction, new(
                tenantId, recipientUserId, roomId, "CaptureFailed", "CaptureSession",
                sessionId.ToString(), UserNotificationSeverity.Urgent,
                "Capture failed and needs your attention", failureMessage,
                $"/capture?filter=Failed&session={sessionId}", true,
                $"CaptureFailed:{sessionId}:{recipientUserId}",
                Payload: new Dictionary<string, string> { ["failureCode"] = failureCode }),
            cancellationToken);
    }

    private static void BindProfile(NpgsqlCommand command, SaveCaptureProfileCommand value, Guid profileId)
    {
        command.Parameters.AddWithValue("profile_id", profileId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("source_kind", value.SourceKind.ToString());
        command.Parameters.AddWithValue("room_id", value.RoomId);
        command.Parameters.AddWithValue("folder_id", Db(value.FolderId));
        command.Parameters.AddWithValue("document_type_id", value.DocumentTypeId);
        command.Parameters.AddWithValue("workflow_id", Db(value.WorkflowId));
        command.Parameters.AddWithValue("document_name_pattern", value.DocumentNamePattern.Trim());
        command.Parameters.AddWithValue("destination_path_pattern", Db(string.IsNullOrWhiteSpace(value.DestinationPathPattern)
            ? null : value.DestinationPathPattern.Trim()));
        command.Parameters.AddWithValue("default_metadata_json", JsonSerializer.Serialize(value.DefaultMetadata ?? new Dictionary<string, string?>(), JsonOptions));
        command.Parameters.AddWithValue("scanner_settings_json", JsonSerializer.Serialize(value.ScannerSettings ?? new Dictionary<string, string>(), JsonOptions));
        command.Parameters.AddWithValue("automatic_processing_threshold", value.AutomaticProcessingThreshold);
        command.Parameters.AddWithValue("is_enabled", value.IsEnabled);
        command.Parameters.AddWithValue("changed_by", value.ChangedBy);
    }

    private static void BindSession(NpgsqlCommand db, CreateCaptureSessionCommand command)
    {
        db.Parameters.AddWithValue("session_id", command.SessionId);
        db.Parameters.AddWithValue("tenant_id", command.TenantId);
        db.Parameters.AddWithValue("profile_id", command.Profile.ProfileId);
        db.Parameters.AddWithValue("source_kind", command.Profile.SourceKind.ToString());
        db.Parameters.AddWithValue("room_id", command.Profile.RoomId);
        db.Parameters.AddWithValue("folder_id", Db(command.Profile.FolderId));
        db.Parameters.AddWithValue("document_type_id", command.Profile.DocumentTypeId);
        db.Parameters.AddWithValue("document_type_row_version", command.DocumentTypeRowVersion);
        db.Parameters.AddWithValue("workflow_id", Db(command.Profile.WorkflowId));
        db.Parameters.AddWithValue("workflow_version_number", Db(command.WorkflowVersionNumber));
        db.Parameters.AddWithValue("document_name_pattern", command.Profile.DocumentNamePattern);
        db.Parameters.AddWithValue("destination_path_pattern", Db(command.Profile.DestinationPathPattern));
        db.Parameters.AddWithValue("default_metadata_json", JsonSerializer.Serialize(command.Profile.DefaultMetadata, JsonOptions));
        db.Parameters.AddWithValue("scanner_settings_json", JsonSerializer.Serialize(command.Profile.ScannerSettings, JsonOptions));
        db.Parameters.AddWithValue("automatic_processing_threshold", command.Profile.AutomaticProcessingThreshold);
        db.Parameters.AddWithValue("initiated_by", command.InitiatedBy);
        db.Parameters.AddWithValue("agent_token_hash", command.AgentTokenHash);
        db.Parameters.AddWithValue("expected_page_count", Db(command.ExpectedPageCount));
        db.Parameters.AddWithValue("expires_at", command.ExpiresAt);
    }

    private static void BindSourceFinalization(
        NpgsqlCommand command, string tenantId, Guid sessionId, string fingerprint,
        string sourceName, string sourceRelativePath)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("fingerprint", fingerprint);
        command.Parameters.AddWithValue("source_name", sourceName.Trim());
        command.Parameters.AddWithValue("source_relative_path", sourceRelativePath.Trim());
    }

    private static void BindPage(NpgsqlCommand command, CommitCapturePageCommand value)
    {
        command.Parameters.AddWithValue("page_id", value.PageId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("session_id", value.SessionId);
        command.Parameters.AddWithValue("ordinal", value.Ordinal);
        command.Parameters.AddWithValue("file_name", value.FileName);
        command.Parameters.AddWithValue("media_type", value.MediaType);
        command.Parameters.AddWithValue("storage_id", value.StorageId);
        command.Parameters.AddWithValue("object_key", value.ObjectKey);
        command.Parameters.AddWithValue("encryption_key_id", value.EncryptionKeyId);
        command.Parameters.AddWithValue("plaintext_size_bytes", value.PlaintextSizeBytes);
        command.Parameters.AddWithValue("ciphertext_size_bytes", value.CiphertextSizeBytes);
        command.Parameters.AddWithValue("plaintext_sha256", value.PlaintextSha256);
        command.Parameters.AddWithValue("captured_at", value.CapturedAt);
    }

    private static CaptureProfile ReadProfile(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), ParseSource(reader.GetString(3)),
        reader.GetGuid(4), NullableGuid(reader, 5), reader.GetGuid(6), NullableGuid(reader, 7), reader.GetString(8),
        NullableString(reader, 9), Deserialize<Dictionary<string, string?>>(reader.GetString(10)),
        Deserialize<Dictionary<string, string>>(reader.GetString(11)), reader.GetDecimal(12), reader.GetBoolean(13),
        reader.GetInt64(14), reader.GetFieldValue<DateTimeOffset>(15), reader.GetFieldValue<DateTimeOffset>(16));

    private static CaptureWatchEnrollment ReadWatchEnrollment(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetBoolean(4),
        NullableDateTimeOffset(reader, 5), NullableString(reader, 6), reader.GetFieldValue<DateTimeOffset>(7),
        reader.GetFieldValue<DateTimeOffset>(8));

    private static CaptureSession ReadSession(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), ParseSource(reader.GetString(3)), reader.GetGuid(4),
        NullableGuid(reader, 5), reader.GetGuid(6), reader.GetInt64(7), NullableGuid(reader, 8), NullableInt(reader, 9),
        reader.GetString(10), NullableString(reader, 11), Deserialize<Dictionary<string, string?>>(reader.GetString(12)),
        Deserialize<Dictionary<string, string>>(reader.GetString(13)), reader.GetDecimal(14),
        reader.GetString(15), ParseStatus(reader.GetString(16)), NullableInt(reader, 17), reader.GetInt32(18),
        reader.GetInt64(19), NullableGuid(reader, 20), NullableString(reader, 21), NullableString(reader, 22),
        NullableDecimal(reader, 23), NullableString(reader, 24), reader.GetBoolean(25),
        reader.GetFieldValue<DateTimeOffset>(26), reader.GetFieldValue<DateTimeOffset>(27),
        reader.GetFieldValue<DateTimeOffset>(28), NullableDateTimeOffset(reader, 29));

    private static CapturePage ReadPage(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3), reader.GetString(4),
        reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetInt64(9),
        reader.GetInt64(10), reader.GetString(11), reader.GetFieldValue<DateTimeOffset>(12));

    private static CaptureDocumentCandidate ReadCandidate(NpgsqlDataReader reader)
    {
        var values = Deserialize<Dictionary<string, string>>(reader.GetString(6));
        values.TryGetValue("DocumentType", out var documentType);
        values.TryGetValue("Profile", out var profile);
        return new CaptureDocumentCandidate(
            reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetInt32(3),
            reader.GetFieldValue<int[]>(4), NullableInt(reader, 5),
            new CaptureSeparatorDirectives(documentType, profile, values), reader.GetDecimal(7),
            Deserialize<Dictionary<string, string?>>(reader.GetString(8)),
            Deserialize<Dictionary<string, string?>>(reader.GetString(9)), NullableDecimal(reader, 10),
            NullableString(reader, 11), NullableGuid(reader, 12), NullableLong(reader, 13),
            NullableDecimal(reader, 14), NullableString(reader, 15), ParseCandidateStatus(reader.GetString(16)),
            NullableGuid(reader, 17), reader.GetFieldValue<DateTimeOffset>(18), reader.GetFieldValue<DateTimeOffset>(19));
    }

    private static void AddCaptureProcessingClaim(
        NpgsqlCommand command, string tenantId, Guid sessionId, DocumentProcessingWriteClaim claim)
    {
        if (!claim.JobType.Equals("BatchScanImport", StringComparison.Ordinal) ||
            !claim.MetadataKey.Equals("captureSessionId", StringComparison.Ordinal) ||
            !Guid.TryParse(claim.MetadataValue, out var claimedSessionId) || claimedSessionId != sessionId)
            throw new ArgumentException("The document-processing claim does not identify this capture session.");
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("job_id", claim.JobId);
        command.Parameters.AddWithValue("lease_id", claim.LeaseId);
        command.Parameters.AddWithValue("attempt", claim.Attempt);
    }

    private static async ValueTask AssertOwnedCaptureJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid sessionId,
        DocumentProcessingWriteClaim claim, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 1 FROM document_processing_jobs
            WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
              AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
              AND job_type = 'BatchScanImport'
              AND metadata_json ->> 'captureSessionId' = @session_id::text
            FOR UPDATE
            """, connection, transaction);
        AddCaptureProcessingClaim(command, tenantId, sessionId, claim);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new CaptureStateException("The capture document-processing lease is no longer owned by this attempt.");
    }

    private static IReadOnlyList<CaptureDocumentCandidate> ValidateCandidates(
        IReadOnlyList<CaptureDocumentCandidate> persisted,
        IReadOnlyList<CaptureCandidateDefinition> detected)
    {
        if (persisted.Count != detected.Count)
            throw new CaptureConcurrencyException("Capture batch candidate count changed between processing attempts.");
        for (var index = 0; index < persisted.Count; index++)
        {
            if (persisted[index].Ordinal != detected[index].Ordinal ||
                !persisted[index].PageOrdinals.SequenceEqual(detected[index].PageOrdinals) ||
                persisted[index].SeparatorPageOrdinal != detected[index].SeparatorPageOrdinal)
                throw new CaptureConcurrencyException("Capture batch page boundaries changed between processing attempts.");
        }
        return persisted;
    }

    private static T Deserialize<T>(string json) where T : new() =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? new T();

    private static CaptureSourceKind ParseSource(string value) =>
        Enum.TryParse<CaptureSourceKind>(value, out var parsed) ? parsed : throw new InvalidDataException($"Unknown capture source '{value}'.");

    private static CaptureSessionStatus ParseStatus(string value) =>
        Enum.TryParse<CaptureSessionStatus>(value, out var parsed) ? parsed : throw new InvalidDataException($"Unknown capture status '{value}'.");

    private static CaptureCandidateStatus ParseCandidateStatus(string value) =>
        Enum.TryParse<CaptureCandidateStatus>(value, out var parsed) ? parsed : throw new InvalidDataException($"Unknown capture candidate status '{value}'.");

    private static object Db<T>(T? value) => value is null ? DBNull.Value : value;
    private static Guid? NullableGuid(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);
    private static int? NullableInt(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    private static long? NullableLong(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
    private static string? NullableString(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    private static decimal? NullableDecimal(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
    private static DateTimeOffset? NullableDateTimeOffset(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);
}
