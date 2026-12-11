using System.Text.Json;
using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlInsuranceConnectorConformanceSessionRepository(NpgsqlDataSource dataSource)
    : IInsuranceConnectorConformanceSessionRepository
{
    private const string SessionProjection = """
        SELECT session_id, tenant_id, adapter_id, connection_id, connection_version, adapter_code, adapter_version,
               customer_system_profile, connector_subject, contract_version, conformance_suite_version, status,
               total_jobs, succeeded_jobs, failed_jobs, attestation_json::text, failure_code,
               row_version, created_by, created_at, updated_at, completed_at
        FROM insurance_connector_conformance_sessions
        """;

    public async ValueTask<InsuranceConnectorConformanceSession> CreateAsync(
        StartInsuranceConnectorConformanceSessionCommand value,
        CancellationToken cancellationToken = default)
    {
        if (value.SessionId == Guid.Empty || value.AdapterId == Guid.Empty
            || string.IsNullOrWhiteSpace(value.TenantId) || string.IsNullOrWhiteSpace(value.UserId)
            || value.MaximumAttempts is < 1 or > 10)
            throw new ArgumentException("Conformance session request is invalid.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid connectionId;
        long connectionVersion;
        string adapterCode;
        string adapterVersion;
        string profile;
        string connectorSubject;
        IReadOnlyList<string> operations;
        await using (var adapter = new NpgsqlCommand("""
            SELECT adapter.connection_id, adapter.adapter_code, adapter.adapter_version,
                   adapter.customer_system_profile, adapter.connector_subject,
                   adapter.supported_operations_json::text,
                   connection.row_version
            FROM insurance_connector_adapters adapter
            JOIN integration_connections connection
              ON connection.tenant_id = adapter.tenant_id
             AND connection.connection_id = adapter.connection_id
             AND connection.status = 'Active'
            WHERE adapter.tenant_id = @tenant AND adapter.adapter_id = @adapter
              AND adapter.row_version = @expected AND adapter.status <> 'Revoked'
            FOR UPDATE OF adapter, connection
            """, connection, transaction))
        {
            adapter.Parameters.AddWithValue("tenant", value.TenantId);
            adapter.Parameters.AddWithValue("adapter", value.AdapterId);
            adapter.Parameters.AddWithValue("expected", value.ExpectedAdapterVersion);
            await using var reader = await adapter.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new IntegrationConnectionConcurrencyException(
                    "The adapter changed, was revoked, or its integration connection is inactive.");
            connectionId = reader.GetGuid(0);
            adapterCode = reader.GetString(1);
            adapterVersion = reader.GetString(2);
            profile = reader.GetString(3);
            if (reader.IsDBNull(4) || string.IsNullOrWhiteSpace(reader.GetString(4)))
                throw new IntegrationConnectionConcurrencyException(
                    "Configure a dedicated connector identity before starting conformance.");
            connectorSubject = reader.GetString(4);
            if (string.Equals(connectorSubject, value.UserId, StringComparison.Ordinal))
                throw new IntegrationConnectionConcurrencyException(
                    "The administrator starting conformance cannot be the connector identity.");
            operations = JsonSerializer.Deserialize<string[]>(reader.GetString(5)) ?? [];
            connectionVersion = reader.GetInt64(6);
        }
        var jobCount = operations.Sum(operation =>
            InsuranceConnectorConformanceRunner.RequiresIdempotency(operation) ? 2 : 1);
        await using (var session = new NpgsqlCommand("""
            INSERT INTO insurance_connector_conformance_sessions (
                session_id, tenant_id, adapter_id, connection_id, connection_version,
                adapter_code, adapter_version,
                customer_system_profile, connector_subject, contract_version, conformance_suite_version,
                status, total_jobs, created_by, updated_by)
            VALUES (@session, @tenant, @adapter, @connection, @connection_version,
                @code, @version, @profile, @connector_subject,
                @contract, @suite, 'Pending', @total, @user, @user)
            """, connection, transaction))
        {
            session.Parameters.AddWithValue("session", value.SessionId);
            session.Parameters.AddWithValue("tenant", value.TenantId);
            session.Parameters.AddWithValue("adapter", value.AdapterId);
            session.Parameters.AddWithValue("connection", connectionId);
            session.Parameters.AddWithValue("connection_version", connectionVersion);
            session.Parameters.AddWithValue("code", adapterCode);
            session.Parameters.AddWithValue("version", adapterVersion);
            session.Parameters.AddWithValue("profile", profile);
            session.Parameters.AddWithValue("connector_subject", connectorSubject);
            session.Parameters.AddWithValue("contract", InsuranceConnectorContract.ContractVersion);
            session.Parameters.AddWithValue("suite", InsuranceConnectorContract.ConformanceSuiteVersion);
            session.Parameters.AddWithValue("total", jobCount);
            session.Parameters.AddWithValue("user", value.UserId);
            try { await session.ExecuteNonQueryAsync(cancellationToken); }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                throw new IntegrationConnectionConcurrencyException(
                    "This adapter already has an active conformance session.");
            }
        }
        foreach (var operation in operations.OrderBy(item => item, StringComparer.Ordinal))
        {
            await InsertJobAsync(connection, transaction, value, operation,
                InsuranceConnectorConformanceExecutionKind.Initial, cancellationToken);
            if (InsuranceConnectorConformanceRunner.RequiresIdempotency(operation))
                await InsertJobAsync(connection, transaction, value, operation,
                    InsuranceConnectorConformanceExecutionKind.IdempotencyReplay, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(value.TenantId, value.SessionId, cancellationToken))!;
    }

    public async ValueTask<IReadOnlyList<InsuranceConnectorConformanceSession>> ListAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(SessionProjection
            + " WHERE tenant_id=@tenant ORDER BY created_at DESC LIMIT @limit");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        var values = new List<InsuranceConnectorConformanceSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadSession(reader));
        return values;
    }

    public async ValueTask<InsuranceConnectorConformanceSession?> FindAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(
            SessionProjection + " WHERE tenant_id=@tenant AND session_id=@session");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSession(reader) : null;
    }

    public async ValueTask<IReadOnlyList<InsuranceConnectorConformanceJobLease>> ClaimAsync(
        string tenantId, string workerId, string userId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(workerId)
            || string.IsNullOrWhiteSpace(userId) || take is < 1 or > 25
            || lease < TimeSpan.FromSeconds(30) || lease > TimeSpan.FromMinutes(30))
            throw new ArgumentException("Conformance job claim is invalid.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var changedConnections = new NpgsqlCommand("""
            UPDATE insurance_connector_conformance_sessions session SET
                status='NeedsAttention', failure_code='ConformanceConnectionChanged',
                row_version=row_version+1, updated_at=now(),
                updated_by='system:connection-version-guard'
            WHERE session.tenant_id=@tenant AND session.status IN ('Pending','Running')
              AND NOT EXISTS (
                  SELECT 1 FROM integration_connections connection
                  WHERE connection.tenant_id=session.tenant_id
                    AND connection.connection_id=session.connection_id
                    AND connection.status='Active'
                    AND connection.row_version=session.connection_version)
            """, connection, transaction))
        {
            changedConnections.Parameters.AddWithValue("tenant", tenantId);
            await changedConnections.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var reconcile = new NpgsqlCommand("""
            UPDATE insurance_connector_conformance_jobs job SET
                status = CASE WHEN attempt_count >= maximum_attempts THEN 'Failed' ELSE 'Pending' END,
                available_at = now(), error_code = CASE WHEN attempt_count >= maximum_attempts
                    THEN 'ConformanceAttemptsExhausted' ELSE error_code END,
                lease_id = NULL, lease_owner = NULL, lease_expires_at = NULL, updated_at = now(),
                updated_by = 'system:lease-reconciler',
                completed_at = CASE WHEN attempt_count >= maximum_attempts THEN now() ELSE NULL END
            WHERE tenant_id=@tenant AND status='Processing' AND lease_expires_at <= now()
            """, connection, transaction))
        {
            reconcile.Parameters.AddWithValue("tenant", tenantId);
            await reconcile.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var failedSessions = new NpgsqlCommand("""
            UPDATE insurance_connector_conformance_sessions session SET
                status='Failed', failure_code='ConformanceAttemptsExhausted',
                failed_jobs=(SELECT count(*)::integer
                    FROM insurance_connector_conformance_jobs job
                    WHERE job.tenant_id=session.tenant_id AND job.session_id=session.session_id
                      AND job.status='Failed'),
                succeeded_jobs=(SELECT count(*)::integer
                    FROM insurance_connector_conformance_jobs job
                    WHERE job.tenant_id=session.tenant_id AND job.session_id=session.session_id
                      AND job.status='Succeeded'),
                row_version=row_version+1, updated_at=now(), completed_at=now()
                , updated_by='system:lease-reconciler'
            WHERE session.tenant_id=@tenant AND session.status IN ('Pending','Running')
              AND EXISTS (SELECT 1 FROM insurance_connector_conformance_jobs job
                  WHERE job.tenant_id=session.tenant_id AND job.session_id=session.session_id
                    AND job.status='Failed')
            """, connection, transaction))
        {
            failedSessions.Parameters.AddWithValue("tenant", tenantId);
            await failedSessions.ExecuteNonQueryAsync(cancellationToken);
        }
        const string sql = """
            WITH candidates AS (
                SELECT job.job_id
                FROM insurance_connector_conformance_jobs job
                JOIN insurance_connector_conformance_sessions session
                  ON session.tenant_id=job.tenant_id AND session.session_id=job.session_id
                 AND session.status IN ('Pending','Running')
                JOIN integration_connections connection
                  ON connection.tenant_id=session.tenant_id
                 AND connection.connection_id=session.connection_id
                 AND connection.status='Active'
                 AND connection.row_version=session.connection_version
                WHERE job.tenant_id=@tenant AND job.status='Pending'
                  AND session.connector_subject=@user
                  AND job.available_at <= now() AND job.attempt_count < job.maximum_attempts
                  AND (job.execution_kind='Initial' OR EXISTS (
                      SELECT 1 FROM insurance_connector_conformance_jobs initial
                      WHERE initial.tenant_id=job.tenant_id AND initial.session_id=job.session_id
                        AND initial.operation_code=job.operation_code
                        AND initial.execution_kind='Initial' AND initial.status='Succeeded'))
                ORDER BY job.available_at, job.created_at
                LIMIT @take FOR UPDATE OF job SKIP LOCKED
            ), claimed AS (
                UPDATE insurance_connector_conformance_jobs job SET
                    status='Processing', attempt_count=attempt_count+1,
                    lease_id=gen_random_uuid(), lease_owner=@worker,
                    lease_expires_at=now()+@lease, error_code=NULL, updated_at=now(),
                    updated_by=@user
                FROM candidates WHERE job.job_id=candidates.job_id
                RETURNING job.job_id, job.session_id, job.operation_code, job.execution_kind,
                    job.request_json::text, job.attempt_count, job.maximum_attempts,
                    job.lease_id, job.lease_expires_at
            )
            SELECT claimed.job_id, claimed.session_id, session.adapter_id, session.connection_id,
                   session.adapter_code, session.adapter_version, session.customer_system_profile,
                   claimed.operation_code, claimed.execution_kind, claimed.request_json,
                   claimed.attempt_count, claimed.maximum_attempts, claimed.lease_id,
                   claimed.lease_expires_at
            FROM claimed JOIN insurance_connector_conformance_sessions session
              ON session.tenant_id=@tenant AND session.session_id=claimed.session_id
            """;
        var values = new List<InsuranceConnectorConformanceJobLease>();
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("take", take);
            command.Parameters.AddWithValue("worker", workerId);
            command.Parameters.AddWithValue("user", userId);
            command.Parameters.AddWithValue("lease", lease);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                using var request = JsonDocument.Parse(reader.GetString(9));
                values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                    reader.GetGuid(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                    reader.GetString(7), Enum.Parse<InsuranceConnectorConformanceExecutionKind>(
                        reader.GetString(8)), request.RootElement.Clone(), reader.GetInt32(10),
                    reader.GetInt32(11), reader.GetGuid(12),
                    reader.GetFieldValue<DateTimeOffset>(13)));
            }
        }
        if (values.Count > 0)
        {
            await using var update = new NpgsqlCommand("""
                UPDATE insurance_connector_conformance_sessions SET status='Running',
                    row_version=row_version+1, updated_at=now()
                    , updated_by=@user
                WHERE tenant_id=@tenant AND status='Pending'
                  AND session_id=ANY(@sessions)
                """, connection, transaction);
            update.Parameters.AddWithValue("tenant", tenantId);
            update.Parameters.AddWithValue("user", userId);
            update.Parameters.AddWithValue("sessions", values.Select(item => item.SessionId).Distinct().ToArray());
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return values;
    }

    public async ValueTask<Guid?> CompleteJobAsync(
        CompleteInsuranceConnectorConformanceJobCommand value,
        CancellationToken cancellationToken = default)
    {
        if (value.JobId == Guid.Empty || value.LeaseId == Guid.Empty || value.ExpectedAttempt < 1
            || string.IsNullOrWhiteSpace(value.WorkerId) || string.IsNullOrWhiteSpace(value.UserId)
            || !value.Succeeded && string.IsNullOrWhiteSpace(value.ErrorCode)
            || value.ErrorCode?.Length > 120
            || value.Response?.GetRawText().Length > 65_536)
            throw new ArgumentException("Conformance job completion is invalid.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid sessionId;
        await using (var complete = new NpgsqlCommand("""
            UPDATE insurance_connector_conformance_jobs SET
                status = CASE WHEN @succeeded THEN 'Succeeded'
                    WHEN attempt_count >= maximum_attempts THEN 'Failed' ELSE 'Pending' END,
                response_json = CASE WHEN @succeeded THEN @response ELSE NULL END,
                error_code = CASE WHEN @succeeded THEN NULL ELSE @error END,
                available_at = CASE WHEN @succeeded OR attempt_count >= maximum_attempts THEN available_at
                    ELSE now() + make_interval(secs => LEAST(300, power(2, attempt_count)::integer)) END,
                completed_at = CASE WHEN @succeeded OR attempt_count >= maximum_attempts THEN now() ELSE NULL END,
                lease_id=NULL, lease_owner=NULL, lease_expires_at=NULL, updated_at=now()
                , updated_by=@user
            WHERE tenant_id=@tenant AND job_id=@job AND status='Processing'
              AND lease_owner=@worker AND lease_id=@lease_id
              AND attempt_count=@attempt AND lease_expires_at > now()
              AND EXISTS (SELECT 1 FROM insurance_connector_conformance_sessions session
                  WHERE session.tenant_id=insurance_connector_conformance_jobs.tenant_id
                    AND session.session_id=insurance_connector_conformance_jobs.session_id
                    AND session.status IN ('Pending','Running')
                    AND session.connector_subject=@user
                    AND EXISTS (SELECT 1 FROM integration_connections connection
                        WHERE connection.tenant_id=session.tenant_id
                          AND connection.connection_id=session.connection_id
                          AND connection.status='Active'
                          AND connection.row_version=session.connection_version))
            RETURNING session_id, attempt_count, maximum_attempts
            """, connection, transaction))
        {
            complete.Parameters.AddWithValue("tenant", value.TenantId);
            complete.Parameters.AddWithValue("job", value.JobId);
            complete.Parameters.AddWithValue("worker", value.WorkerId);
            complete.Parameters.AddWithValue("user", value.UserId);
            complete.Parameters.AddWithValue("lease_id", value.LeaseId);
            complete.Parameters.AddWithValue("attempt", value.ExpectedAttempt);
            complete.Parameters.AddWithValue("succeeded", value.Succeeded);
            complete.Parameters.AddWithValue("response", NpgsqlDbType.Jsonb,
                value.Succeeded ? value.Response!.Value.GetRawText() : "null");
            complete.Parameters.AddWithValue("error", NpgsqlDbType.Text,
                (object?)value.ErrorCode?.Trim() ?? DBNull.Value);
            await using var reader = await complete.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("The conformance job lease is no longer owned by this worker.");
            sessionId = reader.GetGuid(0);
        }
        await using (var sessionLock = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@session, 0))",
            connection, transaction))
        {
            sessionLock.Parameters.AddWithValue("session", sessionId.ToString("D"));
            await sessionLock.ExecuteNonQueryAsync(cancellationToken);
        }
        int total;
        int succeeded;
        int failed;
        await using (var aggregate = new NpgsqlCommand("""
            SELECT count(*)::integer,
                   count(*) FILTER (WHERE status='Succeeded')::integer,
                   count(*) FILTER (WHERE status='Failed')::integer
            FROM insurance_connector_conformance_jobs
            WHERE tenant_id=@tenant AND session_id=@session
            """, connection, transaction))
        {
            aggregate.Parameters.AddWithValue("tenant", value.TenantId);
            aggregate.Parameters.AddWithValue("session", sessionId);
            await using var reader = await aggregate.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            total = reader.GetInt32(0); succeeded = reader.GetInt32(1); failed = reader.GetInt32(2);
        }
        await using (var session = new NpgsqlCommand("""
            UPDATE insurance_connector_conformance_sessions SET
                succeeded_jobs=@succeeded, failed_jobs=@failed,
                status=CASE WHEN @failed>0 THEN 'Failed' ELSE status END,
                failure_code=CASE WHEN @failed>0 THEN 'ConformanceJobFailed' ELSE failure_code END,
                completed_at=CASE WHEN @failed>0 THEN now() ELSE completed_at END,
                row_version=row_version+1, updated_at=now()
                , updated_by=@user
            WHERE tenant_id=@tenant AND session_id=@session AND status IN ('Pending','Running')
            """, connection, transaction))
        {
            session.Parameters.AddWithValue("tenant", value.TenantId);
            session.Parameters.AddWithValue("user", value.UserId);
            session.Parameters.AddWithValue("session", sessionId);
            session.Parameters.AddWithValue("succeeded", succeeded);
            session.Parameters.AddWithValue("failed", failed);
            await session.ExecuteNonQueryAsync(cancellationToken);
        }
        if (failed > 0 && succeeded + failed == total)
        {
            await using var redact = new NpgsqlCommand("""
                UPDATE insurance_connector_conformance_jobs SET
                    request_json='{}'::jsonb,
                    response_json=CASE WHEN response_json IS NULL THEN NULL ELSE '{}'::jsonb END,
                    updated_at=now(), updated_by=@user
                WHERE tenant_id=@tenant AND session_id=@session
                """, connection, transaction);
            redact.Parameters.AddWithValue("tenant", value.TenantId);
            redact.Parameters.AddWithValue("session", sessionId);
            redact.Parameters.AddWithValue("user", value.UserId);
            await redact.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return succeeded + failed == total ? sessionId : null;
    }

    public async ValueTask<IReadOnlyList<InsuranceConnectorConformanceJobResult>> ListResultsAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT job_id, session_id, operation_code, execution_kind, status,
                   request_json::text, response_json::text, attempt_count, maximum_attempts, error_code
            FROM insurance_connector_conformance_jobs
            WHERE tenant_id=@tenant AND session_id=@session
            ORDER BY operation_code, execution_kind
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        var values = new List<InsuranceConnectorConformanceJobResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            using var request = JsonDocument.Parse(reader.GetString(5));
            JsonElement? response = null;
            if (!reader.IsDBNull(6))
            {
                using var document = JsonDocument.Parse(reader.GetString(6));
                response = document.RootElement.Clone();
            }
            values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                Enum.Parse<InsuranceConnectorConformanceExecutionKind>(reader.GetString(3)),
                Enum.Parse<InsuranceConnectorConformanceJobStatus>(reader.GetString(4)),
                request.RootElement.Clone(), response, reader.GetInt32(7), reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<InsuranceConnectorConformanceEvent>> ListEventsAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT event_id, session_id, entity_type, entity_id, operation_code,
                   previous_status, current_status, attempt, actor_user_id, occurred_at
            FROM insurance_connector_conformance_events
            WHERE tenant_id=@tenant AND session_id=@session
            ORDER BY occurred_at, event_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        var values = new List<InsuranceConnectorConformanceEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.GetString(8),
                reader.GetFieldValue<DateTimeOffset>(9)));
        return values;
    }

    public async ValueTask<InsuranceConnectorConformanceSession> FinalizeAsync(
        string tenantId, Guid sessionId, InsuranceConnectorConformanceAttestation? attestation,
        string? failureCode, string userId, CancellationToken cancellationToken = default)
    {
        var succeeded = attestation is not null;
        const string sql = """
            WITH changed AS (
                UPDATE insurance_connector_conformance_sessions changed_session SET
                    status='NeedsAttention', failure_code='ConformanceConnectionChanged',
                    row_version=row_version+1, updated_at=now(),
                    updated_by='system:connection-version-guard'
                WHERE changed_session.tenant_id=@tenant
                  AND changed_session.session_id=@session
                  AND changed_session.status IN ('Pending','Running')
                  AND NOT EXISTS (
                      SELECT 1 FROM integration_connections connection
                      WHERE connection.tenant_id=changed_session.tenant_id
                        AND connection.connection_id=changed_session.connection_id
                        AND connection.status='Active'
                        AND connection.row_version=changed_session.connection_version)
                RETURNING session_id
            ), finalized AS (
            UPDATE insurance_connector_conformance_sessions session SET
                status=CASE WHEN @succeeded THEN 'Succeeded' ELSE 'Failed' END,
                attestation_json=@attestation,
                failure_code=CASE WHEN @succeeded THEN NULL ELSE @failure END,
                row_version=row_version+1, updated_at=now(), completed_at=now()
                , updated_by=@user
            WHERE tenant_id=@tenant AND session_id=@session
              AND status IN ('Running','NeedsAttention')
              AND EXISTS (SELECT 1 FROM integration_connections connection
                  WHERE connection.tenant_id=session.tenant_id
                    AND connection.connection_id=session.connection_id
                    AND connection.status='Active'
                    AND connection.row_version=session.connection_version)
              AND NOT EXISTS (SELECT 1 FROM insurance_connector_conformance_jobs job
                  WHERE job.tenant_id=session.tenant_id AND job.session_id=session.session_id
                    AND job.status NOT IN ('Succeeded','Failed'))
              AND (NOT @succeeded OR NOT EXISTS (
                  SELECT 1 FROM insurance_connector_conformance_jobs job
                  WHERE job.tenant_id=session.tenant_id AND job.session_id=session.session_id
                    AND job.status='Failed'))
            RETURNING session_id), redacted AS (
                UPDATE insurance_connector_conformance_jobs job SET
                    request_json='{}'::jsonb,
                    response_json=CASE WHEN response_json IS NULL THEN NULL ELSE '{}'::jsonb END,
                    updated_at=now(), updated_by=@user
                WHERE job.tenant_id=@tenant AND job.session_id=@session
                  AND EXISTS (SELECT 1 FROM finalized)
                RETURNING job_id)
            SELECT session_id FROM finalized
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("attestation", NpgsqlDbType.Jsonb,
            attestation is null ? (object)DBNull.Value : JsonSerializer.Serialize(attestation));
        command.Parameters.AddWithValue("failure", NpgsqlDbType.Text,
            (object?)failureCode ?? DBNull.Value);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The conformance session is incomplete or was finalized by another worker.");
        return (await FindAsync(tenantId, sessionId, cancellationToken))!;
    }

    public async ValueTask<InsuranceConnectorConformanceSession> CancelAsync(
        string tenantId, Guid sessionId, long expectedVersion, string userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE insurance_connector_conformance_sessions SET status='Cancelled',
                failure_code='CancelledByAdministrator', row_version=row_version+1,
                updated_at=now(), completed_at=now()
                , updated_by=@user
            WHERE tenant_id=@tenant AND session_id=@session AND row_version=@expected
              AND status IN ('Pending','Running','NeedsAttention')
            RETURNING session_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("session", sessionId);
        command.Parameters.AddWithValue("expected", expectedVersion);
        command.Parameters.AddWithValue("user", userId);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The conformance session changed or cannot be cancelled.");
        return (await FindAsync(tenantId, sessionId, cancellationToken))!;
    }

    private static async ValueTask InsertJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        StartInsuranceConnectorConformanceSessionCommand session, string operation,
        InsuranceConnectorConformanceExecutionKind kind, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO insurance_connector_conformance_jobs (
                job_id, tenant_id, session_id, operation_code, execution_kind,
                request_json, maximum_attempts, updated_by)
            VALUES (@job, @tenant, @session, @operation, @kind, @request, @maximum, @user)
            """, connection, transaction);
        command.Parameters.AddWithValue("job", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", session.TenantId);
        command.Parameters.AddWithValue("session", session.SessionId);
        command.Parameters.AddWithValue("operation", operation);
        command.Parameters.AddWithValue("kind", kind.ToString());
        command.Parameters.AddWithValue("request", NpgsqlDbType.Jsonb,
            InsuranceConnectorConformanceRunner.RequestFor(operation, session.SessionId).GetRawText());
        command.Parameters.AddWithValue("maximum", session.MaximumAttempts);
        command.Parameters.AddWithValue("user", session.UserId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static InsuranceConnectorConformanceSession ReadSession(NpgsqlDataReader reader)
    {
        InsuranceConnectorConformanceAttestation? attestation = null;
        if (!reader.IsDBNull(15))
            attestation = JsonSerializer.Deserialize<InsuranceConnectorConformanceAttestation>(
                reader.GetString(15));
        return new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3),
            reader.GetInt64(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
            reader.GetString(8), reader.GetString(9), reader.GetString(10),
            Enum.Parse<InsuranceConnectorConformanceSessionStatus>(reader.GetString(11)),
            reader.GetInt32(12), reader.GetInt32(13), reader.GetInt32(14),
            attestation, reader.IsDBNull(16) ? null : reader.GetString(16), reader.GetInt64(17),
            reader.GetString(18), reader.GetFieldValue<DateTimeOffset>(19),
            reader.GetFieldValue<DateTimeOffset>(20), reader.IsDBNull(21) ? null
                : reader.GetFieldValue<DateTimeOffset>(21));
    }
}
