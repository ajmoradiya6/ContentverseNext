using Contentverse.Modules.Capture;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCloudImportRepository(NpgsqlDataSource dataSource) : ICloudImportRepository
{
    private const string ConnectorProjection = """
        SELECT connector_id, tenant_id, name, provider_type, catalog_uri, root_prefix,
               authentication_mode, authentication_header, secret_reference, default_capture_profile_id,
               is_enabled, last_tested_at, last_succeeded_at, last_error, row_version,
               created_by, updated_by, created_at, updated_at
        FROM cloud_import_connectors
        """;
    private const string WatchProjection = """
        SELECT watch_id, tenant_id, connector_id, name, prefix, capture_profile_id, interval_minutes,
               is_enabled, next_run_at, last_run_at, last_error, failure_count, last_succeeded_at,
               continuation_cursor, lease_expires_at, last_execution_id, row_version, created_by,
               updated_by, created_at, updated_at
        FROM cloud_import_watches
        """;

    public async ValueTask<IReadOnlyList<CloudImportConnector>> ListConnectorsAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        var sql = ConnectorProjection + " WHERE tenant_id = @tenant ORDER BY lower(name)";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        var result = new List<CloudImportConnector>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadConnector(reader));
        return result;
    }

    public async ValueTask<CloudImportConnector?> FindConnectorAsync(
        string tenantId, Guid connectorId, CancellationToken cancellationToken = default)
    {
        var sql = ConnectorProjection + " WHERE tenant_id = @tenant AND connector_id = @id";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", connectorId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadConnector(reader) : null;
    }

    public async ValueTask<CloudImportConnector> SaveConnectorAsync(
        SaveCloudImportConnectorCommand value, CancellationToken cancellationToken = default)
    {
        await ValidateReferencesAsync(value.TenantId, value.SecretReference, value.DefaultCaptureProfileId, cancellationToken);
        const string sql = """
            INSERT INTO cloud_import_connectors (
                connector_id, tenant_id, name, provider_type, catalog_uri, root_prefix,
                authentication_mode, authentication_header, secret_reference, default_capture_profile_id,
                is_enabled, created_by, updated_by)
            VALUES (@id, @tenant, @name, @provider, @uri, @prefix, @auth_mode, @auth_header,
                    @secret, @profile, @enabled, @user, @user)
            ON CONFLICT (connector_id) DO UPDATE SET
                name = EXCLUDED.name, provider_type = EXCLUDED.provider_type, catalog_uri = EXCLUDED.catalog_uri,
                root_prefix = EXCLUDED.root_prefix, authentication_mode = EXCLUDED.authentication_mode,
                authentication_header = EXCLUDED.authentication_header, secret_reference = EXCLUDED.secret_reference,
                default_capture_profile_id = EXCLUDED.default_capture_profile_id, is_enabled = EXCLUDED.is_enabled,
                row_version = cloud_import_connectors.row_version + 1, updated_by = EXCLUDED.updated_by, updated_at = now()
            WHERE cloud_import_connectors.tenant_id = EXCLUDED.tenant_id
              AND cloud_import_connectors.row_version = @expected
            RETURNING connector_id, tenant_id, name, provider_type, catalog_uri, root_prefix,
                      authentication_mode, authentication_header, secret_reference, default_capture_profile_id,
                      is_enabled, last_tested_at, last_succeeded_at, last_error, row_version,
                      created_by, updated_by, created_at, updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.ConnectorId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("provider", value.ProviderType);
        command.Parameters.AddWithValue("uri", value.CatalogUri.Trim());
        command.Parameters.AddWithValue("prefix", value.RootPrefix.Trim());
        command.Parameters.AddWithValue("auth_mode", value.AuthenticationMode);
        command.Parameters.AddWithValue("auth_header", NpgsqlDbType.Text, (object?)value.AuthenticationHeader ?? DBNull.Value);
        command.Parameters.AddWithValue("secret", NpgsqlDbType.Text, (object?)value.SecretReference ?? DBNull.Value);
        command.Parameters.AddWithValue("profile", NpgsqlDbType.Uuid, (object?)value.DefaultCaptureProfileId ?? DBNull.Value);
        command.Parameters.AddWithValue("enabled", value.IsEnabled);
        command.Parameters.AddWithValue("user", value.UserId);
        command.Parameters.AddWithValue("expected", value.ExpectedRowVersion ?? 0);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new CaptureConcurrencyException("Cloud connector changed or belongs to another tenant.");
        return ReadConnector(reader);
    }

    public async ValueTask RecordConnectorTestAsync(
        string tenantId, Guid connectorId, bool succeeded, string? error,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE cloud_import_connectors SET
                last_tested_at = now(),
                last_succeeded_at = CASE WHEN @succeeded THEN now() ELSE last_succeeded_at END,
                last_error = CASE WHEN @succeeded THEN NULL ELSE @error END,
                updated_at = now()
            WHERE tenant_id = @tenant AND connector_id = @connector
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("connector", connectorId);
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)TrimError(error) ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<CloudImportWatch>> ListWatchesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        var sql = WatchProjection + " WHERE tenant_id = @tenant ORDER BY lower(name)";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        var result = new List<CloudImportWatch>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadWatch(reader));
        return result;
    }

    public async ValueTask<CloudImportWatch?> FindWatchAsync(
        string tenantId, Guid watchId, CancellationToken cancellationToken = default)
    {
        var sql = WatchProjection + " WHERE tenant_id = @tenant AND watch_id = @id";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", watchId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWatch(reader) : null;
    }

    public async ValueTask<CloudImportWatch> SaveWatchAsync(
        SaveCloudImportWatchCommand value, CancellationToken cancellationToken = default)
    {
        await ValidateReferencesAsync(value.TenantId, null, value.CaptureProfileId, cancellationToken);
        if (await FindConnectorAsync(value.TenantId, value.ConnectorId, cancellationToken) is null)
            throw new CaptureNotFoundException("Cloud connector was not found.");
        const string sql = """
            INSERT INTO cloud_import_watches (
                watch_id, tenant_id, connector_id, name, prefix, capture_profile_id, interval_minutes,
                is_enabled, next_run_at, created_by, updated_by)
            VALUES (@id, @tenant, @connector, @name, @prefix, @profile, @interval, @enabled, now(), @user, @user)
            ON CONFLICT (watch_id) DO UPDATE SET
                connector_id = EXCLUDED.connector_id, name = EXCLUDED.name, prefix = EXCLUDED.prefix,
                capture_profile_id = EXCLUDED.capture_profile_id, interval_minutes = EXCLUDED.interval_minutes,
                is_enabled = EXCLUDED.is_enabled, row_version = cloud_import_watches.row_version + 1,
                next_run_at = CASE WHEN EXCLUDED.is_enabled THEN LEAST(cloud_import_watches.next_run_at, now()) ELSE cloud_import_watches.next_run_at END,
                failure_count = CASE WHEN EXCLUDED.is_enabled THEN 0 ELSE cloud_import_watches.failure_count END,
                last_error = CASE WHEN EXCLUDED.is_enabled THEN NULL ELSE cloud_import_watches.last_error END,
                lease_owner = NULL, lease_expires_at = NULL,
                updated_by = EXCLUDED.updated_by, updated_at = now()
            WHERE cloud_import_watches.tenant_id = EXCLUDED.tenant_id
              AND cloud_import_watches.row_version = @expected
            RETURNING watch_id, tenant_id, connector_id, name, prefix, capture_profile_id, interval_minutes,
                      is_enabled, next_run_at, last_run_at, last_error, failure_count, last_succeeded_at,
                      continuation_cursor, lease_expires_at, last_execution_id, row_version, created_by,
                      updated_by, created_at, updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.WatchId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connector", value.ConnectorId);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("prefix", value.Prefix.Trim());
        command.Parameters.AddWithValue("profile", value.CaptureProfileId);
        command.Parameters.AddWithValue("interval", value.IntervalMinutes);
        command.Parameters.AddWithValue("enabled", value.IsEnabled);
        command.Parameters.AddWithValue("user", value.UserId);
        command.Parameters.AddWithValue("expected", value.ExpectedRowVersion ?? 0);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new CaptureConcurrencyException("Cloud watch changed or belongs to another tenant.");
        return ReadWatch(reader);
    }

    public async ValueTask<CloudImportWatch?> ClaimDueWatchAsync(
        string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH candidate AS (
                SELECT watch.watch_id, watch.tenant_id
                FROM cloud_import_watches watch
                JOIN cloud_import_connectors connector
                  ON connector.tenant_id = watch.tenant_id AND connector.connector_id = watch.connector_id
                WHERE watch.is_enabled AND connector.is_enabled AND watch.next_run_at <= now()
                  AND (watch.lease_expires_at IS NULL OR watch.lease_expires_at < now())
                ORDER BY watch.next_run_at, watch.created_at
                FOR UPDATE OF watch SKIP LOCKED
                LIMIT 1
            )
            UPDATE cloud_import_watches watch SET
                lease_owner = @worker,
                lease_expires_at = now() + @lease,
                last_run_at = now()
            FROM candidate
            WHERE watch.watch_id = candidate.watch_id AND watch.tenant_id = candidate.tenant_id
            RETURNING watch.watch_id, watch.tenant_id, watch.connector_id, watch.name, watch.prefix,
                      watch.capture_profile_id, watch.interval_minutes, watch.is_enabled, watch.next_run_at,
                      watch.last_run_at, watch.last_error, watch.failure_count, watch.last_succeeded_at,
                      watch.continuation_cursor, watch.lease_expires_at, watch.last_execution_id,
                      watch.row_version, watch.created_by, watch.updated_by, watch.created_at, watch.updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWatch(reader) : null;
    }

    public async ValueTask CompleteWatchRunAsync(
        string tenantId, Guid watchId, string workerId, Guid executionId, bool succeeded, bool hasMore,
        string? continuationCursor, string? error, DateTimeOffset nextRunAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE cloud_import_watches SET
                failure_count = CASE WHEN @succeeded THEN 0 ELSE failure_count + 1 END,
                is_enabled = CASE WHEN NOT @succeeded AND failure_count + 1 >= 5 THEN false ELSE is_enabled END,
                last_succeeded_at = CASE WHEN @succeeded THEN now() ELSE last_succeeded_at END,
                last_error = CASE WHEN @succeeded THEN NULL ELSE @error END,
                continuation_cursor = CASE WHEN @succeeded THEN @cursor ELSE continuation_cursor END,
                next_run_at = @next_run,
                last_execution_id = @execution,
                lease_owner = NULL,
                lease_expires_at = NULL,
                updated_at = now()
            WHERE tenant_id = @tenant AND watch_id = @watch
              AND lease_owner = @worker AND lease_expires_at > now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("watch", watchId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("execution", executionId);
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("cursor", NpgsqlDbType.Text,
            (object?)continuationCursor ?? DBNull.Value);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text,
            (object?)TrimError(error) ?? DBNull.Value);
        command.Parameters.AddWithValue("next_run", nextRunAt);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new CaptureConcurrencyException("Cloud watch lease expired before execution completed.");
    }

    public async ValueTask<bool> RequestWatchRunAsync(
        string tenantId, Guid watchId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE cloud_import_watches SET
                is_enabled = true, failure_count = 0, last_error = NULL, next_run_at = now(),
                lease_owner = NULL, lease_expires_at = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND watch_id = @watch
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("watch", watchId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async ValueTask ValidateReferencesAsync(string tenantId, string? secretReference, Guid? profileId, CancellationToken ct)
    {
        const string sql = """
            SELECT (@secret IS NULL OR EXISTS (SELECT 1 FROM secret_references WHERE tenant_id = @tenant AND secret_reference = @secret))
               AND (@profile IS NULL OR EXISTS (SELECT 1 FROM capture_profiles WHERE tenant_id = @tenant AND profile_id = @profile AND is_enabled AND deleted_at IS NULL))
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("secret", NpgsqlDbType.Text, (object?)secretReference ?? DBNull.Value);
        command.Parameters.AddWithValue("profile", NpgsqlDbType.Uuid, (object?)profileId ?? DBNull.Value);
        if (await command.ExecuteScalarAsync(ct) is not true)
            throw new CaptureStateException("The connector secret reference or capture profile is unavailable.");
    }

    private static CloudImportConnector ReadConnector(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
        r.GetString(6), NullableString(r, 7), NullableString(r, 8), NullableGuid(r, 9), r.GetBoolean(10),
        NullableDate(r, 11), NullableDate(r, 12), NullableString(r, 13), r.GetInt64(14),
        r.GetString(15), r.GetString(16), r.GetFieldValue<DateTimeOffset>(17), r.GetFieldValue<DateTimeOffset>(18));
    private static CloudImportWatch ReadWatch(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetString(4), r.GetGuid(5),
        r.GetInt32(6), r.GetBoolean(7), r.GetFieldValue<DateTimeOffset>(8), NullableDate(r, 9),
        NullableString(r, 10), r.GetInt32(11), NullableDate(r, 12), NullableString(r, 13),
        NullableDate(r, 14), NullableGuid(r, 15), r.GetInt64(16), r.GetString(17), r.GetString(18),
        r.GetFieldValue<DateTimeOffset>(19), r.GetFieldValue<DateTimeOffset>(20));
    private static string? TrimError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed[..Math.Min(trimmed.Length, 4000)];
    }
    private static string? NullableString(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static Guid? NullableGuid(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
    private static DateTimeOffset? NullableDate(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
}
