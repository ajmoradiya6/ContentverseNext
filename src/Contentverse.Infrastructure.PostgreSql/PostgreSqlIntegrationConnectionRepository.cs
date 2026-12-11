using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlIntegrationConnectionRepository(NpgsqlDataSource dataSource)
    : IIntegrationConnectionRepository
{
    private const string Projection = """
        SELECT connection_id, tenant_id, provider_code, display_name, status, authentication_mode,
               endpoint_uri, secret_reference, settings_json, last_tested_at, last_succeeded_at,
               last_error, next_run_at, last_run_at, failure_count, continuation_cursor,
               lease_expires_at, last_execution_id, row_version, created_by, updated_by, created_at, updated_at
        FROM integration_connections
        """;

    public async ValueTask<IReadOnlyList<IntegrationConnection>> ListAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(
            Projection + " WHERE tenant_id = @tenant ORDER BY lower(display_name)");
        command.Parameters.AddWithValue("tenant", tenantId);
        var values = new List<IntegrationConnection>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    public async ValueTask<IntegrationConnection?> FindAsync(
        string tenantId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(
            Projection + " WHERE tenant_id = @tenant AND connection_id = @id");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", connectionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IntegrationConnection?> FindByIdAsync(
        Guid connectionId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Projection + " WHERE connection_id = @id");
        command.Parameters.AddWithValue("id", connectionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IntegrationConnection?> FindActiveByProviderSettingAsync(
        string providerCode, string settingName, string settingValue, CancellationToken cancellationToken = default)
    {
        if (settingName is not ("portalId" or "realmId"))
            throw new ArgumentOutOfRangeException(nameof(settingName), "The integration lookup setting is not allowed.");
        await using var command = dataSource.CreateCommand(Projection +
            " WHERE provider_code = @provider AND status = 'Active'" +
            " AND settings_json ->> @setting = @value ORDER BY connection_id LIMIT 2");
        command.Parameters.AddWithValue("provider", providerCode.Trim().ToLowerInvariant());
        command.Parameters.AddWithValue("setting", settingName);
        command.Parameters.AddWithValue("value", settingValue);
        var matches = new List<IntegrationConnection>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) matches.Add(Read(reader));
        return matches.Count == 1 ? matches[0] : null;
    }

    public async ValueTask<IntegrationConnection> SaveAsync(
        SaveIntegrationConnectionCommand value, CancellationToken cancellationToken = default)
    {
        await ValidateSecretReferenceAsync(value.TenantId, value.SecretReference, cancellationToken);
        const string sql = """
            INSERT INTO integration_connections (
                connection_id, tenant_id, provider_code, display_name, status, authentication_mode,
                endpoint_uri, secret_reference, settings_json, next_run_at, created_by, updated_by)
            VALUES (@id, @tenant, @provider, @name, @status, @auth, @endpoint, @secret, @settings,
                    CASE WHEN @status = 'Active' THEN now() ELSE NULL END, @user, @user)
            ON CONFLICT (connection_id) DO UPDATE SET
                provider_code = EXCLUDED.provider_code,
                display_name = EXCLUDED.display_name,
                status = EXCLUDED.status,
                authentication_mode = EXCLUDED.authentication_mode,
                endpoint_uri = EXCLUDED.endpoint_uri,
                secret_reference = EXCLUDED.secret_reference,
                settings_json = EXCLUDED.settings_json,
                next_run_at = CASE WHEN EXCLUDED.status = 'Active'
                    THEN COALESCE(integration_connections.next_run_at, now()) ELSE NULL END,
                lease_owner = CASE WHEN EXCLUDED.status = 'Active' THEN integration_connections.lease_owner ELSE NULL END,
                lease_expires_at = CASE WHEN EXCLUDED.status = 'Active' THEN integration_connections.lease_expires_at ELSE NULL END,
                row_version = integration_connections.row_version + 1,
                updated_by = EXCLUDED.updated_by,
                updated_at = now()
            WHERE integration_connections.tenant_id = EXCLUDED.tenant_id
              AND integration_connections.row_version = @expected
            RETURNING connection_id, tenant_id, provider_code, display_name, status, authentication_mode,
                      endpoint_uri, secret_reference, settings_json, last_tested_at, last_succeeded_at,
                      last_error, next_run_at, last_run_at, failure_count, continuation_cursor,
                      lease_expires_at, last_execution_id, row_version, created_by, updated_by, created_at, updated_at
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", value.ConnectionId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("provider", value.ProviderCode.Trim().ToLowerInvariant());
        command.Parameters.AddWithValue("name", value.DisplayName.Trim());
        command.Parameters.AddWithValue("status", value.Status.ToString());
        command.Parameters.AddWithValue("auth", value.AuthenticationMode.ToString());
        command.Parameters.AddWithValue("endpoint", NpgsqlDbType.Text,
            (object?)value.EndpointUri?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("secret", NpgsqlDbType.Text,
            (object?)value.SecretReference?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("settings", NpgsqlDbType.Jsonb, value.Settings.GetRawText());
        command.Parameters.AddWithValue("user", value.UserId);
        command.Parameters.AddWithValue("expected", value.ExpectedVersion ?? 0);
        IntegrationConnection saved;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new IntegrationConnectionConcurrencyException(
                    "The integration connection changed or belongs to another tenant.");
            saved = Read(reader);
        }
        await InsertAdministrationAuditAsync(connection, transaction, value.TenantId,
            value.UserId, AuditAction.IntegrationConnectionSaved, saved.ConnectionId, true, null,
            new Dictionary<string, string>
            {
                ["provider"] = saved.ProviderCode,
                ["status"] = saved.Status.ToString(),
                ["authenticationMode"] = saved.AuthenticationMode.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<IntegrationConnection?> ClaimDueAsync(
        string providerCode, string workerId, TimeSpan leaseDuration, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH candidate AS (
                SELECT connection_id
                FROM integration_connections
                WHERE provider_code = @provider AND status = 'Active'
                  AND next_run_at IS NOT NULL AND next_run_at <= @now
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                ORDER BY next_run_at, connection_id
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            UPDATE integration_connections value SET
                lease_owner = @worker,
                lease_expires_at = @now + @lease
            FROM candidate
            WHERE value.connection_id = candidate.connection_id
            RETURNING value.connection_id, value.tenant_id, value.provider_code, value.display_name,
                      value.status, value.authentication_mode, value.endpoint_uri, value.secret_reference,
                      value.settings_json, value.last_tested_at, value.last_succeeded_at, value.last_error,
                      value.next_run_at, value.last_run_at, value.failure_count, value.continuation_cursor,
                      value.lease_expires_at, value.last_execution_id, value.row_version, value.created_by,
                      value.updated_by, value.created_at, value.updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("provider", providerCode);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask CompleteRunAsync(
        string tenantId, Guid connectionId, string workerId, Guid executionId, bool succeeded, bool hasMore,
        string? continuationCursor, string? error, DateTimeOffset nextRunAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE integration_connections SET
                last_run_at = now(),
                last_succeeded_at = CASE WHEN @succeeded THEN now() ELSE last_succeeded_at END,
                failure_count = CASE WHEN @succeeded THEN 0 ELSE failure_count + 1 END,
                last_error = CASE WHEN @succeeded THEN NULL ELSE @error END,
                continuation_cursor = @cursor,
                next_run_at = @next_run,
                last_execution_id = @execution,
                lease_owner = NULL,
                lease_expires_at = NULL,
                status = CASE WHEN NOT @succeeded AND failure_count + 1 >= 5
                    THEN 'NeedsAttention' ELSE status END,
                updated_at = now()
            WHERE tenant_id = @tenant AND connection_id = @connection
              AND lease_owner = @worker AND lease_expires_at > now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("connection", connectionId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("execution", executionId);
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("cursor", NpgsqlDbType.Text,
            (object?)continuationCursor ?? DBNull.Value);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)Trim(error) ?? DBNull.Value);
        command.Parameters.AddWithValue("next_run", nextRunAt);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The integration connection polling lease was lost.");
    }

    public async ValueTask<bool> RequestRunAsync(
        string tenantId, Guid connectionId, string actorUserId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE integration_connections SET status = 'Active', next_run_at = now(),
                failure_count = 0, last_error = NULL, lease_owner = NULL, lease_expires_at = NULL,
                updated_at = now()
            WHERE tenant_id = @tenant AND connection_id = @connection
              AND provider_code IN ('email-ingestion', 'gmail-ingestion', 'microsoft-365',
                  'microsoft-teams', 'power-automate')
            RETURNING provider_code
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("connection", connectionId);
        var provider = await command.ExecuteScalarAsync(cancellationToken) as string;
        if (provider is null) return false;
        await InsertAdministrationAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.IntegrationConnectionRunRequested, connectionId, true, null,
            new Dictionary<string, string> { ["provider"] = provider }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask RecordTestAsync(
        string tenantId, Guid connectionId, bool succeeded, string? error, string actorUserId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE integration_connections SET last_tested_at = now(),
                last_succeeded_at = CASE WHEN @succeeded THEN now() ELSE last_succeeded_at END,
                last_error = CASE WHEN @succeeded THEN NULL ELSE @error END,
                updated_at = now()
            WHERE tenant_id = @tenant AND connection_id = @connection
            RETURNING provider_code
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("connection", connectionId);
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)Trim(error) ?? DBNull.Value);
        var provider = await command.ExecuteScalarAsync(cancellationToken) as string
            ?? throw new KeyNotFoundException("The integration connection was not found for this tenant.");
        await InsertAdministrationAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.IntegrationConnectionTested, connectionId, succeeded, Trim(error),
            new Dictionary<string, string> { ["provider"] = provider }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async ValueTask InsertAdministrationAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, string actorUserId, string action, Guid connectionId,
        bool succeeded, string? failureReason, IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(actorUserId))
            throw new ArgumentException("Tenant and audit actor are required.");
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action, 'IntegrationConnection', @entity,
                @succeeded, @failure, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("actor", actorUserId.Trim());
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("entity", connectionId.ToString("D"));
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("failure", NpgsqlDbType.Text,
            (object?)failureReason ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(metadata));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask ValidateSecretReferenceAsync(
        string tenantId, string? secretReference, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(secretReference)) return;
        const string sql = """
            SELECT EXISTS (
                SELECT 1 FROM secret_references
                WHERE tenant_id = @tenant AND secret_reference = @secret)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("secret", secretReference.Trim());
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
            throw new ArgumentException("The selected secret reference is unavailable for this tenant.");
    }

    private static IntegrationConnection Read(NpgsqlDataReader reader)
    {
        using var settings = JsonDocument.Parse(reader.GetString(8));
        return new IntegrationConnection(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            Enum.Parse<IntegrationConnectionStatus>(reader.GetString(4)),
            Enum.Parse<IntegrationAuthenticationMode>(reader.GetString(5)),
            NullableString(reader, 6), NullableString(reader, 7), settings.RootElement.Clone(),
            NullableDate(reader, 9), NullableDate(reader, 10), NullableString(reader, 11),
            NullableDate(reader, 12), NullableDate(reader, 13), reader.GetInt32(14),
            NullableString(reader, 15), NullableDate(reader, 16),
            reader.IsDBNull(17) ? null : reader.GetGuid(17), reader.GetInt64(18),
            reader.GetString(19), reader.GetString(20), reader.GetFieldValue<DateTimeOffset>(21),
            reader.GetFieldValue<DateTimeOffset>(22));
    }

    private static string? NullableString(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);

    private static DateTimeOffset? NullableDate(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetFieldValue<DateTimeOffset>(index);

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value)
        ? null : value.Trim()[..Math.Min(value.Trim().Length, 4000)];
}
