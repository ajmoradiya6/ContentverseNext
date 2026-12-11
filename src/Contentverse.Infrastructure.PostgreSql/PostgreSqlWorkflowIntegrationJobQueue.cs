using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlWorkflowIntegrationJobQueue(NpgsqlDataSource dataSource)
    : IWorkflowIntegrationJobQueue
{
    public ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimAsync(
        string workerId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default) =>
        ClaimCoreAsync(null, null, workerId, workerId, take, lease, cancellationToken);

    public ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimForTenantAsync(
        string tenantId, string workerId, string actorUserId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default) =>
        ClaimCoreAsync(tenantId, null, workerId, actorUserId, take, lease, cancellationToken);

    public ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimForTenantProviderAsync(
        string tenantId, string providerCode, string workerId, string actorUserId,
        int take, TimeSpan lease, CancellationToken cancellationToken = default) =>
        ClaimCoreAsync(tenantId, providerCode, workerId, actorUserId, take, lease, cancellationToken);

    private async ValueTask<IReadOnlyList<WorkflowIntegrationJobLease>> ClaimCoreAsync(
        string? tenantId, string? providerCode, string workerId, string actorUserId, int take,
        TimeSpan lease,
        CancellationToken cancellationToken)
    {
        if ((tenantId is not null && (string.IsNullOrWhiteSpace(tenantId)
                || tenantId.Trim().Length > 200))
            || (providerCode is not null && (tenantId is null
                || string.IsNullOrWhiteSpace(providerCode) || providerCode.Trim().Length > 80))
            || string.IsNullOrWhiteSpace(workerId) || workerId.Trim().Length > 200
            || string.IsNullOrWhiteSpace(actorUserId) || actorUserId.Trim().Length > 200
            || take is < 1 or > 100 || lease < TimeSpan.FromSeconds(30)
            || lease > TimeSpan.FromMinutes(30))
            throw new ArgumentException("Workflow integration claims require a bounded worker, batch, and lease.");
        await using (var reconcile = dataSource.CreateCommand("""
            WITH terminal AS (
                UPDATE workflow_integration_jobs job
                SET status = 'NeedsResolution',
                    last_error_code = CASE
                        WHEN EXISTS (SELECT 1 FROM integration_connections connection
                            WHERE connection.tenant_id = job.tenant_id
                              AND connection.connection_id = job.connection_id
                              AND connection.row_version <> job.connection_version)
                            THEN CASE WHEN job.operation_key LIKE 'insurance.%'
                                THEN 'InsuranceConnectionConfigurationChanged'
                                ELSE 'IntegrationConnectionConfigurationChanged' END
                        WHEN job.attempt_count >= job.maximum_attempts
                            THEN 'IntegrationAttemptsExhausted'
                        WHEN job.operation_key LIKE 'insurance.%'
                            AND EXISTS (SELECT 1 FROM integration_connections connection
                                WHERE connection.tenant_id = job.tenant_id
                                  AND connection.connection_id = job.connection_id
                                  AND connection.status = 'Active'
                                  AND connection.settings_json -> 'workflowOperations'
                                      ? job.operation_key)
                            THEN 'InsuranceConnectorCertificationUnavailable'
                        WHEN EXISTS (SELECT 1 FROM integration_connections connection
                            WHERE connection.tenant_id = job.tenant_id
                              AND connection.connection_id = job.connection_id
                              AND connection.status = 'Active')
                            THEN 'IntegrationOperationUnavailable'
                        ELSE 'IntegrationConnectionUnavailable' END,
                    last_error_message = NULL, completed_at = now(),
                    callback_capability_hash = NULL, callback_expires_at = NULL,
                    locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
                WHERE (((job.status IN ('Pending','RetryScheduled')
                              AND job.available_at <= now())
                          OR (job.status = 'Processing' AND job.lease_expires_at <= now())
                          OR (job.status = 'AwaitingCallback'
                              AND job.callback_expires_at <= now()))
                        OR (job.status IN ('Pending','RetryScheduled','Processing','AwaitingCallback')
                            AND EXISTS (SELECT 1 FROM integration_connections connection
                                WHERE connection.tenant_id=job.tenant_id
                                  AND connection.connection_id=job.connection_id
                                  AND connection.row_version<>job.connection_version)))
                  AND (@tenant IS NULL OR job.tenant_id = @tenant)
                  AND (@provider IS NULL OR EXISTS (
                      SELECT 1 FROM integration_connections provider_connection
                      WHERE provider_connection.tenant_id = job.tenant_id
                        AND provider_connection.connection_id = job.connection_id
                        AND provider_connection.provider_code = @provider))
                  AND (job.attempt_count >= job.maximum_attempts
                    OR NOT EXISTS (SELECT 1 FROM integration_connections connection
                        WHERE connection.tenant_id = job.tenant_id
                          AND connection.connection_id = job.connection_id
                          AND connection.status = 'Active'
                          AND connection.row_version = job.connection_version
                          AND connection.settings_json -> 'workflowOperations'
                              ? job.operation_key)
                    OR (job.operation_key LIKE 'insurance.%'
                        AND NOT EXISTS (
                            SELECT 1 FROM insurance_connector_adapters adapter
                            WHERE adapter.tenant_id = job.tenant_id
                              AND adapter.connection_id = job.connection_id
                              AND adapter.status = 'Active'
                              AND adapter.connector_subject IS NOT NULL
                              AND adapter.contract_version = @insurance_contract
                              AND adapter.conformance_suite_version = @insurance_suite
                              AND adapter.certification_expires_at > now()
                              AND adapter.evidence_signature IS NOT NULL
                              AND adapter.evidence_signing_key_id IS NOT NULL
                              AND adapter.certified_connection_version = job.connection_version
                              AND adapter.certified_operations_json ? job.operation_key
                              AND (job.operation_key <> 'insurance.payment.approved.submit'
                                  OR (adapter.financial_actions_enabled
                                      AND length(btrim(adapter.business_approval_reference))
                                          BETWEEN 1 AND 200)))))
                RETURNING job.tenant_id, job.document_id,
                    job.workflow_instance_id, job.node_id,
                    job.workflow_integration_job_id, job.last_error_code,
                    job.attempt_count, job.maximum_attempts)
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, failure_reason, metadata_json, occurred_at)
            SELECT gen_random_uuid(), tenant_id, @worker, @action,
                'WorkflowIntegrationJob',
                CAST(workflow_integration_job_id AS text), false,
                last_error_code, jsonb_build_object(
                    'documentId', CAST(document_id AS text),
                    'workflowInstanceId', CAST(workflow_instance_id AS text),
                    'nodeId', CAST(node_id AS text),
                    'status', 'NeedsResolution',
                    'attemptCount', attempt_count,
                    'maximumAttempts', maximum_attempts), now()
            FROM terminal
            """))
        {
            reconcile.Parameters.AddWithValue("worker", actorUserId.Trim());
            reconcile.Parameters.Add("tenant", NpgsqlDbType.Text).Value =
                (object?)tenantId?.Trim() ?? DBNull.Value;
            reconcile.Parameters.Add("provider", NpgsqlDbType.Text).Value =
                (object?)providerCode?.Trim() ?? DBNull.Value;
            reconcile.Parameters.AddWithValue("action", AuditAction.WorkflowIntegrationFailed);
            reconcile.Parameters.AddWithValue("insurance_contract",
                InsuranceConnectorContract.ContractVersion);
            reconcile.Parameters.AddWithValue("insurance_suite",
                InsuranceConnectorContract.ConformanceSuiteVersion);
            await reconcile.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var command = dataSource.CreateCommand("""
            WITH candidates AS (
                SELECT tenant_id, workflow_integration_job_id
                FROM workflow_integration_jobs
                WHERE ((status IN ('Pending', 'RetryScheduled') AND available_at <= now())
                   OR (status = 'Processing' AND lease_expires_at <= now())
                   OR (status = 'AwaitingCallback' AND callback_expires_at <= now()))
                  AND (@tenant IS NULL OR tenant_id = @tenant)
                  AND attempt_count < maximum_attempts
                  AND EXISTS (SELECT 1 FROM integration_connections connection
                      WHERE connection.tenant_id = workflow_integration_jobs.tenant_id
                        AND connection.connection_id = workflow_integration_jobs.connection_id
                        AND (@provider IS NULL OR connection.provider_code = @provider)
                        AND connection.status = 'Active'
                        AND connection.row_version = workflow_integration_jobs.connection_version
                        AND connection.settings_json -> 'workflowOperations'
                            ? workflow_integration_jobs.operation_key)
                  AND (workflow_integration_jobs.operation_key NOT LIKE 'insurance.%'
                    OR EXISTS (
                        SELECT 1 FROM insurance_connector_adapters adapter
                        WHERE adapter.tenant_id = workflow_integration_jobs.tenant_id
                          AND adapter.connection_id = workflow_integration_jobs.connection_id
                          AND adapter.status = 'Active'
                          AND adapter.connector_subject IS NOT NULL
                          AND adapter.contract_version = @insurance_contract
                          AND adapter.conformance_suite_version = @insurance_suite
                          AND adapter.certification_expires_at > now()
                          AND adapter.evidence_signature IS NOT NULL
                          AND adapter.evidence_signing_key_id IS NOT NULL
                          AND adapter.certified_connection_version = workflow_integration_jobs.connection_version
                          AND adapter.certified_operations_json
                              ? workflow_integration_jobs.operation_key
                          AND (workflow_integration_jobs.operation_key
                                  <> 'insurance.payment.approved.submit'
                              OR (adapter.financial_actions_enabled
                                  AND length(btrim(adapter.business_approval_reference))
                                      BETWEEN 1 AND 200))))
                ORDER BY available_at, created_at
                LIMIT @take FOR UPDATE SKIP LOCKED)
            UPDATE workflow_integration_jobs job
            SET status = 'Processing', locked_by = @worker, locked_at = now(),lease_expires_at=now()+@lease,
                attempt_count = attempt_count + 1,
                last_error_code = NULL, last_error_message = NULL,
                callback_capability_hash = NULL, callback_expires_at = NULL
            FROM candidates
            WHERE job.tenant_id = candidates.tenant_id
              AND job.workflow_integration_job_id = candidates.workflow_integration_job_id
            RETURNING job.workflow_integration_job_id, job.tenant_id, job.document_id,
                job.workflow_instance_id, job.node_id, job.connection_id,
                job.connection_version, job.job_kind, job.operation_key, job.request_json::text,
                job.attempt_count, job.maximum_attempts, job.lease_expires_at, job.iteration_number
            """);
        command.Parameters.AddWithValue("worker", workerId.Trim());
        command.Parameters.Add("tenant", NpgsqlDbType.Text).Value =
            (object?)tenantId?.Trim() ?? DBNull.Value;
        command.Parameters.Add("provider", NpgsqlDbType.Text).Value =
            (object?)providerCode?.Trim() ?? DBNull.Value;
        command.Parameters.AddWithValue("take", take);
        command.Parameters.AddWithValue("lease", lease);
        command.Parameters.AddWithValue("insurance_contract",
            InsuranceConnectorContract.ContractVersion);
        command.Parameters.AddWithValue("insurance_suite",
            InsuranceConnectorContract.ConformanceSuiteVersion);
        var values = new List<WorkflowIntegrationJobLease>();
        var invalid = new List<WorkflowIntegrationJobLease>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var claimed = new WorkflowIntegrationJobLease(
                    reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                    reader.GetGuid(3), reader.GetGuid(4), reader.GetGuid(5), reader.GetInt64(6),
                    reader.GetString(7), reader.GetString(8), reader.GetString(9),
                    reader.GetInt32(10), reader.GetInt32(11),
                    reader.GetFieldValue<DateTimeOffset>(12), reader.GetInt32(13));
                if (claimed.OperationKey.StartsWith("insurance.", StringComparison.Ordinal))
                {
                    try
                    {
                        using var request = JsonDocument.Parse(claimed.RequestJson);
                        if (!InsuranceConnectorConformanceRunner.ValidateRuntimeRequest(
                                claimed.OperationKey, request.RootElement, out _))
                        {
                            invalid.Add(claimed);
                            continue;
                        }
                    }
                    catch (JsonException)
                    {
                        invalid.Add(claimed);
                        continue;
                    }
                }
                values.Add(claimed);
            }
        }
        foreach (var claimed in invalid)
            await CompleteCoreAsync(claimed.TenantId, claimed.WorkflowIntegrationJobId,
                workerId, actorUserId, claimed.Attempt, false, null,
                "InsuranceCanonicalRequestInvalid", null, cancellationToken);
        return values;
    }

    public ValueTask CompleteAsync(string tenantId,Guid jobId,string workerId,int expectedAttempt,bool succeeded,
        string? responseJson, string? errorCode, string? errorMessage,
        CancellationToken cancellationToken = default) =>
        CompleteCoreAsync(tenantId,jobId,workerId,workerId,expectedAttempt,succeeded,responseJson,
            errorCode, errorMessage, cancellationToken);

    public ValueTask CompleteForTenantAsync(string tenantId, Guid jobId, string workerId,
        string actorUserId,int expectedAttempt,bool succeeded,string? responseJson,string? errorCode,string? errorMessage,
        CancellationToken cancellationToken = default) =>
        CompleteCoreAsync(tenantId,jobId,workerId,actorUserId,expectedAttempt,succeeded,responseJson,
            errorCode, errorMessage, cancellationToken);

    private async ValueTask CompleteCoreAsync(string tenantId, Guid jobId,
        string workerId,string actorUserId,int expectedAttempt,bool succeeded,string? responseJson,string? errorCode,
        string? errorMessage,CancellationToken cancellationToken,bool callbackMode=false,string? callbackHash=null)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Trim().Length > 200
            || jobId==Guid.Empty||expectedAttempt<1||string.IsNullOrWhiteSpace(workerId)
            || string.IsNullOrWhiteSpace(actorUserId) || actorUserId.Trim().Length > 200
            || responseJson?.Length > 65_536 || errorCode?.Length > 120
            || errorMessage?.Length > 2_000
            || errorCode is not null && !ValidErrorCode(errorCode)
            || !succeeded && string.IsNullOrWhiteSpace(errorCode))
            throw new ArgumentException("Workflow integration completion is invalid or exceeds its bounds.");
        if (!succeeded) errorMessage = "Integration operation failed.";
        if (!string.IsNullOrWhiteSpace(responseJson))
        {
            try { using var _ = JsonDocument.Parse(responseJson); }
            catch (JsonException exception)
            {
                throw new ArgumentException("Workflow integration response must be valid JSON.", exception);
            }
        }
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string resolvedTenantId;
        Guid documentId;
        Guid workflowInstanceId;
        Guid nodeId;
        int attemptCount;
        int maximumAttempts;
        string operationSettings;
        string operationKey;
        string requestJson;
        await using (var lease = new NpgsqlCommand("""
            SELECT job.tenant_id, job.document_id, job.workflow_instance_id,
                   job.node_id, job.attempt_count, job.maximum_attempts,
                   COALESCE((connection.settings_json -> 'workflowOperations'
                        -> job.operation_key)::text, '{}'), job.operation_key,
                   job.request_json::text
            FROM workflow_integration_jobs job
            JOIN integration_connections connection
              ON connection.tenant_id = job.tenant_id
             AND connection.connection_id = job.connection_id
             AND connection.status = 'Active'
             AND connection.row_version = job.connection_version
             AND connection.settings_json -> 'workflowOperations' ? job.operation_key
             AND (job.operation_key NOT LIKE 'insurance.%'
                OR EXISTS (
                    SELECT 1 FROM insurance_connector_adapters adapter
                    WHERE adapter.tenant_id = job.tenant_id
                      AND adapter.connection_id = job.connection_id
                      AND adapter.status = 'Active'
                      AND adapter.connector_subject IS NOT NULL
                      AND adapter.contract_version = @insurance_contract
                      AND adapter.conformance_suite_version = @insurance_suite
                      AND adapter.certification_expires_at > now()
                      AND adapter.evidence_signature IS NOT NULL
                      AND adapter.evidence_signing_key_id IS NOT NULL
                      AND adapter.certified_connection_version = job.connection_version
                      AND adapter.certified_operations_json ? job.operation_key
                      AND (job.operation_key <> 'insurance.payment.approved.submit'
                          OR (adapter.financial_actions_enabled
                              AND length(btrim(adapter.business_approval_reference))
                                  BETWEEN 1 AND 200))))
            WHERE job.workflow_integration_job_id = @id
              AND job.tenant_id = @tenant
              AND ((NOT @callback_mode AND job.status='Processing' AND job.locked_by=@worker
                    AND job.attempt_count=@attempt AND job.lease_expires_at>=now())
                OR (@callback_mode AND job.status='AwaitingCallback'
                    AND job.callback_capability_hash=@callback_hash AND job.callback_expires_at>now()))
            FOR UPDATE OF job
            FOR SHARE OF connection
            """, connection, transaction))
        {
            lease.Parameters.AddWithValue("id", jobId);
            lease.Parameters.AddWithValue("worker", workerId.Trim());
            lease.Parameters.AddWithValue("callback_mode",callbackMode);
            lease.Parameters.AddWithValue("attempt",expectedAttempt);
            lease.Parameters.Add("callback_hash",NpgsqlDbType.Text).Value=(object?)callbackHash??DBNull.Value;
            lease.Parameters.Add("tenant", NpgsqlDbType.Text).Value =
                tenantId.Trim();
            lease.Parameters.AddWithValue("insurance_contract",
                InsuranceConnectorContract.ContractVersion);
            lease.Parameters.AddWithValue("insurance_suite",
                InsuranceConnectorContract.ConformanceSuiteVersion);
            await using var reader = await lease.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException(
                    "Workflow integration lease is no longer owned by this worker.");
            resolvedTenantId = reader.GetString(0);
            documentId = reader.GetGuid(1);
            workflowInstanceId = reader.GetGuid(2);
            nodeId = reader.GetGuid(3);
            attemptCount = reader.GetInt32(4);
            maximumAttempts = reader.GetInt32(5);
            operationSettings = reader.GetString(6);
            operationKey = reader.GetString(7);
            requestJson = reader.GetString(8);
        }
        var mappedFields = 0;
        var mappedParticipants = 0;
        string? businessSnapshot = null;
        if (succeeded)
        {
            await using var mapping = new NpgsqlCommand("""
                SELECT n->'configuration'->>'businessResultMappingJson'
                FROM workflow_instances i JOIN workflow_versions v
                  ON v.workflow_id=i.workflow_id AND v.version_number=i.workflow_version_number,
                  jsonb_array_elements(v.graph_json->'nodes') n
                WHERE i.tenant_id=@tenant AND i.workflow_instance_id=@instance AND n->>'nodeId'=@node
                """, connection, transaction);
            mapping.Parameters.AddWithValue("tenant", resolvedTenantId);
            mapping.Parameters.AddWithValue("instance", workflowInstanceId);
            mapping.Parameters.AddWithValue("node", nodeId.ToString());
            if (await mapping.ExecuteScalarAsync(cancellationToken) is string configuredMapping)
                businessSnapshot = WorkflowBusinessResultPolicy.TryRead(configuredMapping, out var parsedMapping)
                    ? WorkflowBusinessResultPolicy.Snapshot(parsedMapping!, responseJson)
                    : "{\"version\":1,\"businessOutcome\":\"Unknown\"}";
        }
        if (succeeded && operationKey.StartsWith("insurance.", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(responseJson))
            {
                succeeded = false;
                errorCode = "InsuranceCanonicalResponseInvalid";
            }
            else
            {
                using var canonicalRequest = JsonDocument.Parse(requestJson);
                using var canonicalResponse = JsonDocument.Parse(responseJson);
                if (!InsuranceConnectorConformanceRunner.ValidateRuntimeRequest(
                        operationKey, canonicalRequest.RootElement, out var validationFailure)
                    || !InsuranceConnectorConformanceRunner.ValidateRuntimeResponse(
                        operationKey, canonicalResponse.RootElement, out validationFailure))
                {
                    succeeded = false;
                    errorCode = validationFailure;
                }
                else if (!InsuranceConnectorConformanceRunner.ValidateRuntimeCorrelation(
                             operationKey, canonicalRequest.RootElement,
                             canonicalResponse.RootElement, out validationFailure))
                {
                    succeeded = false;
                    errorCode = validationFailure;
                }
            }
            if (!succeeded)
            {
                errorMessage = "The insurer adapter response did not satisfy the certified canonical contract.";
                responseJson = null;
            }
        }
        if (succeeded)
        {
            await using (var savepoint = new NpgsqlCommand(
                "SAVEPOINT workflow_response_mappings", connection, transaction))
                await savepoint.ExecuteNonQueryAsync(cancellationToken);
            try
            {
                if (string.IsNullOrWhiteSpace(responseJson))
                {
                    using var configured = JsonDocument.Parse(operationSettings);
                    if (HasResponseMappings(configured.RootElement))
                        throw new InvalidOperationException(
                            "The integration operation requires a response payload for its mappings.");
                }
                else
                {
                    (mappedFields, mappedParticipants) = await ApplyResponseMappingsAsync(
                        connection, transaction, resolvedTenantId, documentId, operationSettings,
                        responseJson, actorUserId.Trim(), cancellationToken);
                }
                await using var release = new NpgsqlCommand(
                    "RELEASE SAVEPOINT workflow_response_mappings", connection, transaction);
                await release.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (Exception error) when (error is JsonException
                or DocumentMetadataValidationException or InvalidOperationException
                or ArgumentException)
            {
                await using (var rollbackMappings = new NpgsqlCommand(
                    "ROLLBACK TO SAVEPOINT workflow_response_mappings", connection, transaction))
                    await rollbackMappings.ExecuteNonQueryAsync(cancellationToken);
                await using (var release = new NpgsqlCommand(
                    "RELEASE SAVEPOINT workflow_response_mappings", connection, transaction))
                    await release.ExecuteNonQueryAsync(cancellationToken);
                succeeded = false;
                errorCode = "IntegrationResponseMappingInvalid";
                errorMessage = "Integration response mapping failed.";
                responseJson = null;
            }
        }
        var terminalContractFailure = errorCode is "InsuranceCanonicalRequestInvalid"
            or "InsuranceCanonicalResponseInvalid" or "InsuranceSensitiveOutputDetected"
            or "InsuranceResponseCorrelationInvalid";
        await using var command = new NpgsqlCommand("""
            UPDATE workflow_integration_jobs
            SET status = CASE WHEN @succeeded THEN 'Succeeded'
                    WHEN @terminal_contract_failure THEN 'NeedsResolution'
                    WHEN attempt_count >= maximum_attempts THEN 'NeedsResolution'
                    ELSE 'RetryScheduled' END,
                request_json = CASE WHEN @succeeded THEN '{}'::jsonb ELSE request_json END,
                response_json = CASE WHEN @succeeded THEN @business_snapshot ELSE NULL END,
                last_error_code = CASE WHEN @succeeded THEN NULL ELSE @error_code END,
                last_error_message = CASE WHEN @succeeded THEN NULL ELSE @error_message END,
                available_at = CASE WHEN @succeeded OR @terminal_contract_failure
                    OR attempt_count >= maximum_attempts
                    THEN available_at ELSE now() + make_interval(secs =>
                        LEAST(3600, (power(2, LEAST(attempt_count, 9)) * 5)::integer)) END,
                completed_at = CASE WHEN @succeeded OR @terminal_contract_failure
                    OR attempt_count >= maximum_attempts
                    THEN now() ELSE NULL END,
                callback_capability_hash = NULL, callback_expires_at = NULL,
                locked_by = NULL, locked_at = NULL,lease_expires_at=NULL
            WHERE workflow_integration_job_id=@id
              AND tenant_id=@tenant
              AND ((NOT @callback_mode AND status='Processing' AND locked_by=@worker
                    AND attempt_count=@attempt AND lease_expires_at>=now())
                OR (@callback_mode AND status='AwaitingCallback'
                    AND callback_capability_hash=@callback_hash AND callback_expires_at>now()))
            """, connection, transaction);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("worker", workerId.Trim());
        command.Parameters.AddWithValue("callback_mode",callbackMode);
        command.Parameters.AddWithValue("attempt",expectedAttempt);
        command.Parameters.Add("callback_hash",NpgsqlDbType.Text).Value=(object?)callbackHash??DBNull.Value;
        command.Parameters.AddWithValue("tenant",tenantId.Trim());
        command.Parameters.AddWithValue("succeeded", succeeded);
        command.Parameters.Add("business_snapshot", NpgsqlDbType.Jsonb).Value = (object?)businessSnapshot ?? DBNull.Value;
        command.Parameters.AddWithValue("terminal_contract_failure", terminalContractFailure);
        command.Parameters.Add("error_code", NpgsqlDbType.Text).Value =
            (object?)errorCode?.Trim() ?? DBNull.Value;
        command.Parameters.Add("error_message", NpgsqlDbType.Text).Value =
            (object?)errorMessage?.Trim() ?? DBNull.Value;
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Workflow integration lease is no longer owned by this worker.");
        var finalStatus = succeeded ? "Succeeded"
            : terminalContractFailure ? "NeedsResolution"
            : attemptCount >= maximumAttempts ? "NeedsResolution" : "RetryScheduled";
        await using (var completionAudit = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (gen_random_uuid(), @tenant, @worker, @action,
                'WorkflowIntegrationJob', CAST(@id AS text), @succeeded,
                @failure, jsonb_build_object(
                    'documentId', CAST(@document AS text),
                    'workflowInstanceId', CAST(@instance AS text),
                    'nodeId', CAST(@node AS text), 'status', @status,
                    'attemptCount', @attempt,
                    'maximumAttempts', @maximum, 'businessResult', CAST(@business_snapshot AS jsonb)), now())
            """, connection, transaction))
        {
            completionAudit.Parameters.AddWithValue("tenant", resolvedTenantId);
            completionAudit.Parameters.AddWithValue("worker", actorUserId.Trim());
            completionAudit.Parameters.AddWithValue("action", succeeded
                ? AuditAction.WorkflowIntegrationSucceeded
                : AuditAction.WorkflowIntegrationFailed);
            completionAudit.Parameters.AddWithValue("id", jobId);
            completionAudit.Parameters.AddWithValue("succeeded", succeeded);
            completionAudit.Parameters.Add("failure", NpgsqlDbType.Text).Value =
                succeeded ? DBNull.Value : (object?)errorCode?.Trim() ?? DBNull.Value;
            completionAudit.Parameters.AddWithValue("document", documentId);
            completionAudit.Parameters.AddWithValue("instance", workflowInstanceId);
            completionAudit.Parameters.AddWithValue("node", nodeId);
            completionAudit.Parameters.AddWithValue("status", finalStatus);
            completionAudit.Parameters.AddWithValue("attempt", attemptCount);
            completionAudit.Parameters.AddWithValue("maximum", maximumAttempts);
            completionAudit.Parameters.Add("business_snapshot", NpgsqlDbType.Jsonb).Value = succeeded ? (object?)businessSnapshot ?? DBNull.Value : DBNull.Value;
            await completionAudit.ExecuteNonQueryAsync(cancellationToken);
        }
        if (succeeded && (mappedFields > 0 || mappedParticipants > 0))
        {
            await using var audit = new NpgsqlCommand("""
                INSERT INTO audit_events (
                    audit_event_id, tenant_id, user_id, action, entity_type,
                    entity_id, succeeded, metadata_json, occurred_at)
                VALUES (gen_random_uuid(), @tenant, @worker,
                    @action, 'WorkflowIntegrationJob',
                    CAST(@id AS text), true, jsonb_build_object(
                        'documentId', CAST(@document AS text),
                        'mappedFieldCount', @fields,
                        'mappedParticipantCount', @participants), now())
                """, connection, transaction);
            audit.Parameters.AddWithValue("tenant", resolvedTenantId);
            audit.Parameters.AddWithValue("worker", actorUserId.Trim());
            audit.Parameters.AddWithValue("action", AuditAction.WorkflowIntegrationResponseMapped);
            audit.Parameters.AddWithValue("id", jobId);
            audit.Parameters.AddWithValue("document", documentId);
            audit.Parameters.AddWithValue("fields", mappedFields);
            audit.Parameters.AddWithValue("participants", mappedParticipants);
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }
        if (callbackMode)
        {
            await using var callbackAudit = new NpgsqlCommand("""
                INSERT INTO audit_events (
                    audit_event_id, tenant_id, user_id, action, entity_type,
                    entity_id, succeeded, failure_reason, metadata_json, occurred_at)
                VALUES (gen_random_uuid(), @tenant, @actor, @action,
                    'WorkflowIntegrationJob', CAST(@id AS text), @succeeded,
                    @error, jsonb_build_object(
                        'deliveryMode', 'Callback', 'finalStatus', @status,
                        'documentId', CAST(@document AS text),
                        'workflowInstanceId', CAST(@instance AS text),
                        'nodeId', CAST(@node AS text)), now())
                """, connection, transaction);
            callbackAudit.Parameters.AddWithValue("tenant", resolvedTenantId);
            callbackAudit.Parameters.AddWithValue("actor", actorUserId.Trim());
            callbackAudit.Parameters.AddWithValue("action", AuditAction.WorkflowIntegrationCallbackCompleted);
            callbackAudit.Parameters.AddWithValue("id", jobId);
            callbackAudit.Parameters.AddWithValue("succeeded", succeeded);
            callbackAudit.Parameters.AddWithValue("status", finalStatus);
            callbackAudit.Parameters.AddWithValue("document", documentId);
            callbackAudit.Parameters.AddWithValue("instance", workflowInstanceId);
            callbackAudit.Parameters.AddWithValue("node", nodeId);
            callbackAudit.Parameters.Add("error", NpgsqlDbType.Text).Value =
                succeeded ? DBNull.Value : (object?)errorCode?.Trim() ?? DBNull.Value;
            await callbackAudit.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public ValueTask<WorkflowIntegrationCallbackRegistration> AwaitCallbackAsync(
        string tenantId,Guid jobId,string workerId,int expectedAttempt,DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) =>
        AwaitCallbackCoreAsync(tenantId,jobId,workerId,workerId,expectedAttempt,expiresAt,cancellationToken);

    public ValueTask<WorkflowIntegrationCallbackRegistration> AwaitCallbackForTenantAsync(
        string tenantId,Guid jobId,string workerId,string actorUserId,int expectedAttempt,DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default) =>
        AwaitCallbackCoreAsync(tenantId,jobId,workerId,actorUserId,expectedAttempt,expiresAt,cancellationToken);

    private async ValueTask<WorkflowIntegrationCallbackRegistration> AwaitCallbackCoreAsync(
        string tenantId,Guid jobId,string workerId,string actorUserId,int expectedAttempt,DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Trim().Length > 200
            || jobId==Guid.Empty||expectedAttempt<1||string.IsNullOrWhiteSpace(workerId)
            || string.IsNullOrWhiteSpace(actorUserId) || actorUserId.Trim().Length > 200
            || expiresAt <= DateTimeOffset.UtcNow.AddMinutes(1)
            || expiresAt > DateTimeOffset.UtcNow.AddDays(7))
            throw new ArgumentException(
                "Workflow integration callbacks require an owned job and an expiry between one minute and seven days.");
        var capability = WorkflowExternalCapability.Create();
        await using var command = dataSource.CreateCommand("""
            WITH updated AS (
                UPDATE workflow_integration_jobs
                SET status = 'AwaitingCallback', callback_capability_hash = @hash,
                    callback_expires_at = @expires, locked_by = NULL, locked_at = NULL,lease_expires_at=NULL
                WHERE workflow_integration_job_id = @id AND status = 'Processing'
                  AND iteration_number = 0
                  AND locked_by=@worker AND attempt_count=@attempt AND lease_expires_at>=now()
                  AND tenant_id = @tenant
                  AND EXISTS (SELECT 1 FROM integration_connections connection
                      WHERE connection.tenant_id=workflow_integration_jobs.tenant_id
                        AND connection.connection_id=workflow_integration_jobs.connection_id
                        AND connection.status='Active'
                        AND connection.row_version=workflow_integration_jobs.connection_version)
                RETURNING tenant_id)
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, metadata_json, occurred_at)
            SELECT gen_random_uuid(), tenant_id, @actor, @action,
                'WorkflowIntegrationJob', CAST(@id AS text), true,
                jsonb_build_object('callbackExpiresAt', @expires), now()
            FROM updated
            """);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("worker", workerId.Trim());
        command.Parameters.AddWithValue("attempt",expectedAttempt);
        command.Parameters.Add("tenant", NpgsqlDbType.Text).Value =
            tenantId.Trim();
        command.Parameters.AddWithValue("hash", capability.Hash);
        command.Parameters.AddWithValue("expires", expiresAt.ToUniversalTime());
        command.Parameters.AddWithValue("action", AuditAction.WorkflowIntegrationCallbackAwaiting);
        command.Parameters.AddWithValue("actor", actorUserId.Trim());
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException(
                "Workflow integration lease is no longer owned by this worker.");
        return new(capability.Token, expiresAt.ToUniversalTime());
    }

    public async ValueTask<bool> CompleteCallbackAsync(
        string capabilityToken, bool succeeded, string? responseJson,
        string? errorCode, string? errorMessage,
        CancellationToken cancellationToken = default)
    {
        if (responseJson?.Length > 65_536 || errorCode?.Length > 120
            || errorMessage?.Length > 2_000
            || errorCode is not null && !ValidErrorCode(errorCode)
            || !succeeded && string.IsNullOrWhiteSpace(errorCode))
            throw new ArgumentException("Workflow integration callback exceeds its bounds.");
        if (!string.IsNullOrWhiteSpace(responseJson))
        {
            try { using var _ = JsonDocument.Parse(responseJson); }
            catch (JsonException exception)
            {
                throw new ArgumentException(
                    "Workflow integration callback response must be valid JSON.", exception);
            }
        }
        var hash=WorkflowExternalCapability.Hash(capabilityToken);var callbackWorker=$"callback:{hash[..24]}";
        Guid jobId;string tenantId;int attempt;
        await using(var command=dataSource.CreateCommand("""
            SELECT workflow_integration_job_id,tenant_id,attempt_count FROM workflow_integration_jobs
            WHERE callback_capability_hash=@hash AND callback_expires_at>now() AND status='AwaitingCallback'
            """))
        {
            command.Parameters.AddWithValue("hash",hash);await using var reader=await command.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))return false;jobId=reader.GetGuid(0);tenantId=reader.GetString(1);
            attempt=reader.GetInt32(2);
        }
        try
        {
            await CompleteCoreAsync(tenantId,jobId,callbackWorker,callbackWorker,attempt,succeeded,responseJson,
                errorCode,errorMessage,cancellationToken,callbackMode:true,callbackHash:hash);
            return true;
        }
        catch(InvalidOperationException error)when(error.Message.Contains("lease is no longer owned",StringComparison.Ordinal))
        {return false;}
    }

    private static bool HasResponseMappings(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object
        && ((settings.TryGetProperty("responseFieldMappings", out var fields)
                && fields.ValueKind == JsonValueKind.Object
                && fields.EnumerateObject().Any())
            || (settings.TryGetProperty("responseParticipantMappings", out var participants)
                && participants.ValueKind == JsonValueKind.Object
                && participants.EnumerateObject().Any())
            || (settings.TryGetProperty("responseFieldReductions", out var reductions)
                && reductions.ValueKind == JsonValueKind.Array
                && reductions.EnumerateArray().Any()));

    private static bool ValidErrorCode(string value)
    {
        var code = value.Trim();
        return code.Length is > 0 and <= 120
            && char.IsLetter(code[0])
            && code.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-');
    }

    private async ValueTask<(int Fields, int Participants)> ApplyResponseMappingsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, string operationSettings, string responseJson, string workerId,
        CancellationToken cancellationToken)
    {
        using var settings = JsonDocument.Parse(operationSettings);
        using var response = JsonDocument.Parse(responseJson);
        if (settings.RootElement.ValueKind != JsonValueKind.Object
            || response.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Integration mapping requires object payloads.");
        var fields = await ApplyFieldMappingsAsync(connection, transaction, tenantId,
            documentId, settings.RootElement, response.RootElement, cancellationToken);
        var participants = await ApplyParticipantMappingsAsync(connection, transaction,
            tenantId, documentId, settings.RootElement, response.RootElement, workerId,
            cancellationToken);
        return (fields, participants);
    }

    private async ValueTask<int> ApplyFieldMappingsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, JsonElement settings, JsonElement response,
        CancellationToken cancellationToken)
    {
        var mappings = settings.TryGetProperty("responseFieldMappings", out var configured)
            && configured.ValueKind == JsonValueKind.Object
                ? configured.EnumerateObject().Take(51).ToArray() : [];
        if (mappings.Length > 50)
            throw new InvalidOperationException("At most 50 Document field mappings are allowed.");
        var reductions = settings.TryGetProperty("responseFieldReductions", out var configuredReductions)
            && configuredReductions.ValueKind == JsonValueKind.Array
                ? configuredReductions.EnumerateArray().Take(21).ToArray() : [];
        if (reductions.Length > 20)
            throw new InvalidOperationException("At most 20 Document field reductions are allowed.");
        if (mappings.Length == 0 && reductions.Length == 0) return 0;
        var allowSensitiveMappings = settings.TryGetProperty(
            "allowSensitiveFieldMappings", out var allowSensitive)
            && allowSensitive.ValueKind == JsonValueKind.True;
        var inputs = new List<DocumentMetadataInput>(mappings.Length + reductions.Length);
        foreach (var mapping in mappings)
        {
            var fieldKey = mapping.Value.ValueKind == JsonValueKind.String
                ? mapping.Value.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(fieldKey)
                || !WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                    response, mapping.Name, out var source))
                throw new InvalidOperationException("A governed response field mapping is incomplete.");
            inputs.Add(new(fieldKey, ScalarJson(source)));
        }
        foreach (var reduction in reductions)
        {
            if (reduction.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("A governed response field reduction is invalid.");
            var arrayPath = reduction.TryGetProperty("arrayPath", out var configuredArrayPath)
                && configuredArrayPath.ValueKind == JsonValueKind.String
                    ? configuredArrayPath.GetString()?.Trim() : null;
            var valuePath = reduction.TryGetProperty("valuePath", out var configuredValuePath)
                && configuredValuePath.ValueKind == JsonValueKind.String
                    ? configuredValuePath.GetString()?.Trim() : null;
            var targetFieldKey = reduction.TryGetProperty("targetFieldKey", out var configuredTarget)
                && configuredTarget.ValueKind == JsonValueKind.String
                    ? configuredTarget.GetString()?.Trim() : null;
            var reductionOperator = reduction.TryGetProperty("operator", out var configuredOperator)
                && configuredOperator.ValueKind == JsonValueKind.String
                    ? configuredOperator.GetString()?.Trim() : null;
            var hasEmptyValue = reduction.TryGetProperty("emptyValue", out var emptyValue);
            if (string.IsNullOrWhiteSpace(arrayPath) || string.IsNullOrWhiteSpace(targetFieldKey)
                || string.IsNullOrWhiteSpace(reductionOperator)
                || hasEmptyValue && !WorkflowIntegrationOperationSettings
                    .IsValidReductionEmptyValue(reductionOperator, emptyValue)
                || !WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                    response, arrayPath, out var array)
                || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 1_000)
                throw new InvalidOperationException("A governed response field reduction is incomplete.");
            inputs.Add(new(targetFieldKey,
                ReduceResponseArray(array, valuePath, reductionOperator,
                    hasEmptyValue, emptyValue)));
        }
        if (inputs.Select(item => item.FieldKey).Distinct(
                StringComparer.OrdinalIgnoreCase).Count() != inputs.Count)
            throw new InvalidOperationException("Response field mappings must target unique fields.");
        Guid documentTypeId;
        Guid roomId;
        await using (var type = new NpgsqlCommand("""
            SELECT document_type_id, room_id FROM documents
            WHERE tenant_id = @tenant AND document_id = @document
              AND document_type_id IS NOT NULL
            FOR UPDATE
            """, connection, transaction))
        {
            type.Parameters.AddWithValue("tenant", tenantId);
            type.Parameters.AddWithValue("document", documentId);
            await using var reader = await type.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
                throw new InvalidOperationException("The mapped Document Type is unavailable.");
            documentTypeId = reader.GetGuid(0);
            roomId = reader.GetGuid(1);
        }
        var definition = await new PostgreSqlDocumentTypeRepository(dataSource).FindAsync(
            tenantId, documentTypeId, cancellationToken)
            ?? throw new InvalidOperationException("The mapped Document Type is unavailable.");
        var validated = DocumentMetadataValueValidator.Validate(
            definition, inputs, requireRequiredFields: false);
        if (validated.Count != inputs.Count || validated.Any(item =>
                item.UniquenessScope != DocumentFieldUniquenessScope.None)
            || !allowSensitiveMappings && validated.Any(item => item.IsSensitive))
            throw new InvalidOperationException(
                "Integration mappings cannot automatically update unique fields or sensitive fields without explicit policy.");
        foreach (var field in validated)
        {
            if (field.ValueJson is null)
            {
                await using var clear = new NpgsqlCommand("""
                    DELETE FROM document_metadata_values
                    WHERE tenant_id = @tenant AND document_id = @document
                      AND field_id = @field AND lower(field_key) = lower(@key)
                    """, connection, transaction);
                clear.Parameters.AddWithValue("tenant", tenantId);
                clear.Parameters.AddWithValue("document", documentId);
                clear.Parameters.AddWithValue("field", field.FieldId);
                clear.Parameters.AddWithValue("key", field.FieldKey);
                await clear.ExecuteNonQueryAsync(cancellationToken);
                continue;
            }

            await using var upsert = new NpgsqlCommand("""
                INSERT INTO document_metadata_values (
                    document_id, tenant_id, room_id, document_type_id, field_id,
                    field_key, field_label, field_type, value_json, is_searchable,
                    is_sensitive, uniqueness_scope, normalized_value_hash)
                VALUES (@document, @tenant, @room, @document_type, @field,
                    @key, @label, @type, @value, @searchable, @sensitive,
                    @uniqueness, NULL)
                ON CONFLICT (document_id, field_id) DO UPDATE SET
                    field_key = EXCLUDED.field_key,
                    field_label = EXCLUDED.field_label,
                    field_type = EXCLUDED.field_type,
                    value_json = EXCLUDED.value_json,
                    is_searchable = EXCLUDED.is_searchable,
                    is_sensitive = EXCLUDED.is_sensitive,
                    uniqueness_scope = EXCLUDED.uniqueness_scope,
                    normalized_value_hash = NULL
                """, connection, transaction);
            upsert.Parameters.AddWithValue("document", documentId);
            upsert.Parameters.AddWithValue("tenant", tenantId);
            upsert.Parameters.AddWithValue("room", roomId);
            upsert.Parameters.AddWithValue("document_type", documentTypeId);
            upsert.Parameters.AddWithValue("field", field.FieldId);
            upsert.Parameters.AddWithValue("key", field.FieldKey);
            upsert.Parameters.AddWithValue("label", field.Label);
            upsert.Parameters.AddWithValue("type", field.FieldType.ToString());
            upsert.Parameters.AddWithValue("value", NpgsqlDbType.Jsonb, field.ValueJson);
            upsert.Parameters.AddWithValue("searchable", field.IsSearchable);
            upsert.Parameters.AddWithValue("sensitive", field.IsSensitive);
            upsert.Parameters.AddWithValue("uniqueness", field.UniquenessScope.ToString());
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var updateDocument = new NpgsqlCommand("""
            UPDATE documents SET row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND document_id = @document
            """, connection, transaction))
        {
            updateDocument.Parameters.AddWithValue("tenant", tenantId);
            updateDocument.Parameters.AddWithValue("document", documentId);
            if (await updateDocument.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException(
                    "The mapped Document changed during integration completion.");
        }
        return validated.Count;
    }

    private static async ValueTask<int> ApplyParticipantMappingsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, JsonElement settings, JsonElement response, string workerId,
        CancellationToken cancellationToken)
    {
        if (!settings.TryGetProperty("responseParticipantMappings", out var configured)
            || configured.ValueKind != JsonValueKind.Object) return 0;
        var count = 0;
        var roles = configured.EnumerateObject().Take(21).ToArray();
        if (roles.Length > 20)
            throw new InvalidOperationException("At most 20 participant role mappings are allowed.");
        foreach (var role in roles)
        {
            if (role.Value.ValueKind != JsonValueKind.Object
                || string.IsNullOrWhiteSpace(role.Name) || role.Name.Length > 80)
                throw new InvalidOperationException("A participant response mapping is invalid.");
            var configuredMappings = role.Value.EnumerateObject().Take(11).ToArray();
            if (configuredMappings.Length > 10)
                throw new InvalidOperationException(
                    "At most 10 participant attributes may be mapped for a role.");
            var mappings = configuredMappings.ToDictionary(
                item => item.Name, item => item.Value.ValueKind == JsonValueKind.String
                    ? item.Value.GetString() ?? string.Empty : string.Empty,
                StringComparer.OrdinalIgnoreCase);
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "displayName", "organizationName", "languageCode", "timeZoneId" };
            if (mappings.Count == 0 || mappings.Keys.Any(key => !allowed.Contains(key)))
                throw new InvalidOperationException(
                    "Participant mappings may update only non-sensitive profile attributes.");
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var mapping in mappings)
            {
                if (string.IsNullOrWhiteSpace(mapping.Value)
                    || !WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                        response, mapping.Value, out var source))
                    throw new InvalidOperationException(
                        "A governed participant response mapping is incomplete.");
                values[mapping.Key] = source.ValueKind == JsonValueKind.Null
                    ? null : ScalarText(source);
            }
            await using var select = new NpgsqlCommand("""
                SELECT participant_id, display_name, organization_name,
                       language_code, time_zone_id, row_version,
                       workflow_instance_id
                FROM workflow_document_participants
                WHERE tenant_id = @tenant AND document_id = @document
                  AND lower(role_code) = lower(@role) AND is_active
                FOR UPDATE
                """, connection, transaction);
            select.Parameters.AddWithValue("tenant", tenantId);
            select.Parameters.AddWithValue("document", documentId);
            select.Parameters.AddWithValue("role", role.Name);
            Guid participantId;
            string displayName;
            string? organizationName;
            string? languageCode;
            string? timeZoneId;
            long rowVersion;
            Guid? workflowInstanceId;
            object before;
            await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
            {
                if (!await reader.ReadAsync(cancellationToken))
                    throw new InvalidOperationException(
                        "Participant mappings require exactly one active participant for the role.");
                participantId = reader.GetGuid(0);
                var previousDisplayName = reader.GetString(1);
                var previousOrganizationName = reader.IsDBNull(2) ? null : reader.GetString(2);
                var previousLanguageCode = reader.IsDBNull(3) ? null : reader.GetString(3);
                var previousTimeZoneId = reader.IsDBNull(4) ? null : reader.GetString(4);
                if (values.ContainsKey("displayName")
                    && string.IsNullOrWhiteSpace(values["displayName"]))
                    throw new InvalidOperationException("A participant display name cannot be empty.");
                displayName = values.ContainsKey("displayName")
                    ? values["displayName"]! : previousDisplayName;
                organizationName = values.ContainsKey("organizationName")
                    ? values["organizationName"] : previousOrganizationName;
                languageCode = values.ContainsKey("languageCode")
                    ? values["languageCode"] : previousLanguageCode;
                timeZoneId = values.ContainsKey("timeZoneId")
                    ? values["timeZoneId"] : previousTimeZoneId;
                rowVersion = reader.GetInt64(5);
                workflowInstanceId = reader.IsDBNull(6) ? null : reader.GetGuid(6);
                before = new
                {
                    displayName = previousDisplayName,
                    organizationName = previousOrganizationName,
                    languageCode = previousLanguageCode,
                    timeZoneId = previousTimeZoneId,
                    rowVersion
                };
                if (await reader.ReadAsync(cancellationToken))
                    throw new InvalidOperationException(
                        "Participant mappings require exactly one active participant for the role.");
            }
            if (displayName.Trim().Length is < 1 or > 240
                || organizationName?.Length > 240 || languageCode?.Length > 20
                || timeZoneId?.Length > 100)
                throw new InvalidOperationException(
                    "A mapped participant attribute exceeds its governed bounds.");
            await using var update = new NpgsqlCommand("""
                UPDATE workflow_document_participants
                SET display_name = @display, organization_name = @organization,
                    language_code = @language, time_zone_id = @timezone,
                    updated_by = @worker, updated_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND participant_id = @participant
                  AND row_version = @version
                """, connection, transaction);
            update.Parameters.AddWithValue("display", displayName.Trim());
            update.Parameters.Add("organization", NpgsqlDbType.Text).Value =
                (object?)organizationName?.Trim() ?? DBNull.Value;
            update.Parameters.Add("language", NpgsqlDbType.Text).Value =
                (object?)languageCode?.Trim() ?? DBNull.Value;
            update.Parameters.Add("timezone", NpgsqlDbType.Text).Value =
                (object?)timeZoneId?.Trim() ?? DBNull.Value;
            update.Parameters.AddWithValue("worker", workerId);
            update.Parameters.AddWithValue("tenant", tenantId);
            update.Parameters.AddWithValue("participant", participantId);
            update.Parameters.AddWithValue("version", rowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("The mapped participant changed concurrently.");
            await using var history = new NpgsqlCommand("""
                INSERT INTO workflow_participant_history (
                    participant_history_id, tenant_id, participant_id,
                    workflow_instance_id, node_id, actor_id, before_json, after_json)
                VALUES (@id, @tenant, @participant, @instance, NULL, @actor, @before, @after)
                """, connection, transaction);
            history.Parameters.AddWithValue("id", Guid.NewGuid());
            history.Parameters.AddWithValue("tenant", tenantId);
            history.Parameters.AddWithValue("participant", participantId);
            history.Parameters.Add("instance", NpgsqlDbType.Uuid).Value =
                (object?)workflowInstanceId ?? DBNull.Value;
            history.Parameters.AddWithValue("actor", workerId);
            history.Parameters.Add("before", NpgsqlDbType.Jsonb).Value =
                JsonSerializer.Serialize(before);
            history.Parameters.Add("after", NpgsqlDbType.Jsonb).Value =
                JsonSerializer.Serialize(new
                {
                    displayName = displayName.Trim(),
                    organizationName = organizationName?.Trim(),
                    languageCode = languageCode?.Trim(),
                    timeZoneId = timeZoneId?.Trim(),
                    rowVersion = rowVersion + 1
                });
            await history.ExecuteNonQueryAsync(cancellationToken);
            await using var projection = new NpgsqlCommand("""
                INSERT INTO workflow_search_projection_events (
                    projection_event_id, tenant_id, document_id, event_type,
                    source_id, source_version, available_at)
                VALUES (@id, @tenant, @document, 'ParticipantChanged',
                    @participant, @version, now())
                ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING
                """, connection, transaction);
            projection.Parameters.AddWithValue("id", Guid.NewGuid());
            projection.Parameters.AddWithValue("tenant", tenantId);
            projection.Parameters.AddWithValue("document", documentId);
            projection.Parameters.AddWithValue("participant", participantId);
            projection.Parameters.AddWithValue("version", rowVersion + 1);
            await projection.ExecuteNonQueryAsync(cancellationToken);
            count++;
        }
        return count;
    }

    private static string? ScalarJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String or JsonValueKind.Number
            or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        JsonValueKind.Null => null,
        _ => throw new InvalidOperationException(
            "Only scalar integration response values may be mapped.")
    };

    private static string? ReduceResponseArray(
        JsonElement array, string? valuePath, string reductionOperator,
        bool hasEmptyValue, JsonElement emptyValue)
    {
        var items = array.EnumerateArray().ToArray();
        if (reductionOperator == "Count") return items.Length.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        if (reductionOperator == "SingleOrDefault")
        {
            if (!hasEmptyValue || string.IsNullOrWhiteSpace(valuePath))
                throw new InvalidOperationException(
                    "A governed single-value response reduction is incomplete.");
            if (items.Length != 1) return ScalarJson(emptyValue);
            if (!WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                    items[0], valuePath, out var onlyValue))
                throw new InvalidOperationException(
                    "A governed single-value response reduction has no mapped value.");
            return ScalarJson(onlyValue);
        }
        if (reductionOperator == "SingleDistinct")
        {
            if (!hasEmptyValue || string.IsNullOrWhiteSpace(valuePath))
                throw new InvalidOperationException(
                    "A governed distinct-value response reduction is incomplete.");
            var distinct = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (!WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                        item, valuePath, out var candidate)
                    || candidate.ValueKind == JsonValueKind.Null) continue;
                var scalar = candidate.ValueKind switch
                {
                    JsonValueKind.Number when candidate.TryGetDecimal(out var number) =>
                        number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    JsonValueKind.String or JsonValueKind.True or JsonValueKind.False =>
                        candidate.GetRawText(),
                    _ => throw new InvalidOperationException(
                        "A governed distinct-value response reduction contains a non-scalar value.")
                };
                distinct.Add(scalar);
                if (distinct.Count > 1)
                    throw new InvalidOperationException(
                        "A governed distinct-value response reduction contains conflicting values.");
            }
            return distinct.Count == 0 ? ScalarJson(emptyValue) : distinct.Single();
        }
        if (items.Length == 0)
        {
            if (!hasEmptyValue)
                throw new InvalidOperationException(
                    "A governed response field reduction has no values.");
            return ScalarJson(emptyValue);
        }
        if (string.IsNullOrWhiteSpace(valuePath))
            throw new InvalidOperationException("A governed response field reduction has no values.");
        if (reductionOperator is "Any" or "All")
        {
            var result = reductionOperator == "All";
            foreach (var item in items)
            {
                if (!WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                        item, valuePath, out var value)
                    || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException(
                        "A governed response boolean reduction contains a non-boolean value.");
                var current = value.ValueKind == JsonValueKind.True;
                result = reductionOperator == "Any" ? result || current : result && current;
            }
            return result ? "true" : "false";
        }
        decimal? aggregate = null;
        foreach (var item in items)
        {
            if (!WorkflowIntegrationOperationSettings.TryResolveResponsePath(
                    item, valuePath, out var value)
                || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var current))
                throw new InvalidOperationException(
                    "A governed response numeric reduction contains a non-numeric value.");
            try
            {
                aggregate = reductionOperator switch
                {
                    "Maximum" => aggregate is null || current > aggregate.Value ? current : aggregate,
                    "Minimum" => aggregate is null || current < aggregate.Value ? current : aggregate,
                    "Sum" => checked((aggregate ?? 0m) + current),
                    _ => throw new InvalidOperationException(
                        "A governed response field reduction operator is invalid.")
                };
            }
            catch (OverflowException)
            {
                throw new InvalidOperationException(
                    "A governed response numeric reduction exceeds the supported range.");
            }
        }
        return aggregate!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? ScalarText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        JsonValueKind.Null => null,
        _ => throw new InvalidOperationException(
            "Only scalar integration response values may be mapped.")
    };
}
