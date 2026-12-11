using System.Text.Json;
using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlInsuranceConnectorCertificationRepository(NpgsqlDataSource dataSource)
    : IInsuranceConnectorCertificationRepository
{
    private const string Projection = """
        SELECT adapter_id, tenant_id, connection_id, adapter_code, adapter_version,
               contract_version, customer_system_profile, connector_subject, status, supported_operations_json,
               certified_operations_json, conformance_suite_version, evidence_sha256,
                evidence_signature, evidence_signing_key_id, certified_by, certified_at,
                certification_expires_at, certified_connection_version,
                financial_actions_enabled, business_approval_reference,
               activated_by, activated_at, row_version, created_by, updated_by, created_at, updated_at
        FROM insurance_connector_adapters
        """;

    public async ValueTask<IReadOnlyList<InsuranceConnectorAdapter>> ListAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Projection
            + " WHERE tenant_id = @tenant ORDER BY lower(adapter_code), adapter_version");
        command.Parameters.AddWithValue("tenant", tenantId);
        var values = new List<InsuranceConnectorAdapter>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    public async ValueTask<InsuranceConnectorAdapter?> FindAsync(
        string tenantId, Guid adapterId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(
            Projection + " WHERE tenant_id = @tenant AND adapter_id = @adapter");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("adapter", adapterId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<InsuranceConnectorCertificationEvent>> ListEventsAsync(
        string tenantId, Guid adapterId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT event_id, tenant_id, adapter_id, connection_id, event_type,
                   adapter_code, adapter_version, contract_version,
                   customer_system_profile, conformance_suite_version,
                    operation_codes_json::text, evidence_sha256,
                    evidence_signing_key_id, certification_expires_at,
                    certified_connection_version,
                   financial_actions_enabled,
                   business_approval_reference, reason, actor_user_id, occurred_at
            FROM insurance_connector_certification_events
            WHERE tenant_id = @tenant AND adapter_id = @adapter
            ORDER BY occurred_at DESC, event_id DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("adapter", adapterId);
        var values = new List<InsuranceConnectorCertificationEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetGuid(3),
                Enum.Parse<InsuranceConnectorCertificationEventType>(reader.GetString(4)),
                reader.GetString(5), reader.GetString(6), reader.GetString(7),
                reader.GetString(8), NullableString(reader, 9),
                DeserializeOperations(reader.GetString(10)), NullableString(reader, 11),
                NullableString(reader, 12), NullableDate(reader, 13),
                reader.IsDBNull(14) ? null : reader.GetInt64(14), reader.GetBoolean(15),
                NullableString(reader, 16), NullableString(reader, 17), reader.GetString(18),
                reader.GetFieldValue<DateTimeOffset>(19)));
        return values;
    }

    public async ValueTask<IReadOnlyList<InsuranceConnectorComplianceAssessment>>
        AssessComplianceAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT adapter.adapter_id, adapter.connection_id, adapter.adapter_code,
                   adapter.adapter_version, adapter.customer_system_profile, adapter.status,
                   adapter.supported_operations_json::text,
                   adapter.certified_operations_json::text, adapter.contract_version,
                   adapter.conformance_suite_version, adapter.evidence_sha256,
                   adapter.evidence_signature, adapter.evidence_signing_key_id,
                   adapter.certification_expires_at, adapter.certified_connection_version,
                   adapter.financial_actions_enabled, adapter.business_approval_reference,
                   connection.status, connection.row_version, adapter.connector_subject
            FROM insurance_connector_adapters adapter
            LEFT JOIN integration_connections connection
              ON connection.tenant_id=adapter.tenant_id
             AND connection.connection_id=adapter.connection_id
            WHERE adapter.tenant_id=@tenant
            ORDER BY lower(adapter.adapter_code), adapter.adapter_version
            """;
        var assessedAt = DateTimeOffset.UtcNow;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        var values = new List<InsuranceConnectorComplianceAssessment>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var status = Enum.Parse<InsuranceConnectorCertificationStatus>(reader.GetString(5));
            var supported = DeserializeOperations(reader.GetString(6));
            var certified = DeserializeOperations(reader.GetString(7));
            var contract = reader.GetString(8);
            var suite = NullableString(reader, 9);
            var evidenceHash = NullableString(reader, 10);
            var evidenceSignature = NullableString(reader, 11);
            var evidenceSigningKey = NullableString(reader, 12);
            var expiresAt = NullableDate(reader, 13);
            long? certifiedConnectionVersion = reader.IsDBNull(14) ? null : reader.GetInt64(14);
            var financialEnabled = reader.GetBoolean(15);
            var approvalReference = NullableString(reader, 16);
            var connectionStatus = NullableString(reader, 17);
            long? currentConnectionVersion = reader.IsDBNull(18) ? null : reader.GetInt64(18);
            var connectorSubject = NullableString(reader, 19);
            var issues = new List<string>();
            if (status != InsuranceConnectorCertificationStatus.Active)
                issues.Add("AdapterNotActive");
            if (!string.Equals(connectionStatus, "Active", StringComparison.Ordinal))
                issues.Add("ConnectionInactive");
            if (string.IsNullOrWhiteSpace(connectorSubject))
                issues.Add("ConnectorIdentityUnbound");
            if (certifiedConnectionVersion is null || currentConnectionVersion is null
                || certifiedConnectionVersion != currentConnectionVersion)
                issues.Add("ConnectionConfigurationChanged");
            if (expiresAt is null)
                issues.Add("CertificationMissing");
            else if (expiresAt <= assessedAt)
                issues.Add("CertificationExpired");
            else if (expiresAt <= assessedAt.AddDays(30))
                issues.Add("CertificationExpiring");
            if (!string.Equals(contract, InsuranceConnectorContract.ContractVersion,
                    StringComparison.Ordinal)
                || !string.Equals(suite, InsuranceConnectorContract.ConformanceSuiteVersion,
                    StringComparison.Ordinal))
                issues.Add("CanonicalContractOutdated");
            if (string.IsNullOrWhiteSpace(evidenceHash)
                || string.IsNullOrWhiteSpace(evidenceSignature)
                || string.IsNullOrWhiteSpace(evidenceSigningKey))
                issues.Add("CertificationEvidenceMissing");
            if (!supported.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(certified))
                issues.Add("OperationCoverageIncomplete");
            var runtimeEligible = issues.All(value => value == "CertificationExpiring");
            var supportsFinancial = supported.Any(InsuranceConnectorContract.IsFinancial);
            var financialEligible = runtimeEligible && supportsFinancial && financialEnabled
                && !string.IsNullOrWhiteSpace(approvalReference);
            values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), status,
                ComplianceState(issues, runtimeEligible), runtimeEligible, supportsFinancial,
                financialEligible, issues, contract, suite, certified, expiresAt,
                certifiedConnectionVersion, currentConnectionVersion, assessedAt));
        }
        return values;
    }

    public async ValueTask<InsuranceConnectorAdapter> SaveDraftAsync(
        SaveInsuranceConnectorAdapterCommand value, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO insurance_connector_adapters (
                adapter_id, tenant_id, connection_id, adapter_code, adapter_version,
                contract_version, customer_system_profile, connector_subject, status, supported_operations_json,
                created_by, updated_by)
            SELECT @adapter, @tenant, connection_id, @code, @version, @contract, @profile, @connector_subject,
                   'Draft', @operations, @user, @user
            FROM integration_connections
            WHERE tenant_id = @tenant AND connection_id = @connection
            ON CONFLICT (adapter_id) DO UPDATE SET
                connection_id = EXCLUDED.connection_id,
                adapter_code = EXCLUDED.adapter_code,
                adapter_version = EXCLUDED.adapter_version,
                contract_version = EXCLUDED.contract_version,
                customer_system_profile = EXCLUDED.customer_system_profile,
                connector_subject = EXCLUDED.connector_subject,
                status = 'Draft',
                supported_operations_json = EXCLUDED.supported_operations_json,
                certified_operations_json = '[]'::jsonb,
                conformance_suite_version = NULL,
                evidence_sha256 = NULL,
                evidence_signature = NULL,
                evidence_signing_key_id = NULL,
                certified_by = NULL,
                certified_at = NULL,
                certification_expires_at = NULL,
                certified_connection_version = NULL,
                financial_actions_enabled = false,
                business_approval_reference = NULL,
                activated_by = NULL,
                activated_at = NULL,
                row_version = insurance_connector_adapters.row_version + 1,
                updated_by = EXCLUDED.updated_by,
                updated_at = now()
            WHERE insurance_connector_adapters.tenant_id = EXCLUDED.tenant_id
              AND insurance_connector_adapters.row_version = @expected
            RETURNING adapter_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("adapter", value.AdapterId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connection", value.ConnectionId);
        command.Parameters.AddWithValue("code", value.AdapterCode.Trim());
        command.Parameters.AddWithValue("version", value.AdapterVersion.Trim());
        command.Parameters.AddWithValue("contract", InsuranceConnectorContract.ContractVersion);
        command.Parameters.AddWithValue("profile", value.CustomerSystemProfile.Trim());
        command.Parameters.AddWithValue("connector_subject", value.ConnectorSubject.Trim());
        command.Parameters.AddWithValue("operations", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(Normalize(value.SupportedOperations)));
        command.Parameters.AddWithValue("user", value.UserId);
        command.Parameters.AddWithValue("expected", value.ExpectedVersion ?? 0);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The adapter changed, belongs to another tenant, or references an unavailable connection.");
        await RecordEventAsync(connection, transaction, value.TenantId, value.AdapterId,
            "DraftSaved", null, value.UserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(value.TenantId, value.AdapterId, cancellationToken))!;
    }

    public async ValueTask<InsuranceConnectorAdapter> CertifyAsync(
        CertifyInsuranceConnectorAdapterCommand value,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE insurance_connector_adapters adapter SET
                status = 'Certified',
                certified_operations_json = @operations,
                conformance_suite_version = @suite,
                evidence_sha256 = lower(@evidence),
                evidence_signature = @signature,
                evidence_signing_key_id = @key_id,
                certified_by = @user,
                certified_at = now(),
                certification_expires_at = @expires,
                certified_connection_version = @connection_version,
                financial_actions_enabled = false,
                business_approval_reference = NULL,
                activated_by = NULL,
                activated_at = NULL,
                row_version = adapter.row_version + 1,
                updated_by = @user,
                updated_at = now()
            WHERE adapter.tenant_id = @tenant AND adapter.adapter_id = @adapter
              AND adapter.row_version = @expected
              AND adapter.status IN ('Draft', 'Certified', 'Active', 'Suspended', 'Expired')
              AND EXISTS (
                  SELECT 1 FROM integration_connections connection
                  WHERE connection.tenant_id=adapter.tenant_id
                    AND connection.connection_id=adapter.connection_id
                    AND connection.status='Active'
                    AND connection.row_version=@connection_version)
            RETURNING adapter.adapter_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("adapter", value.AdapterId);
        command.Parameters.AddWithValue("expected", value.ExpectedVersion);
        command.Parameters.AddWithValue("operations", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(Normalize(value.PassedOperations)));
        command.Parameters.AddWithValue("suite", value.ConformanceSuiteVersion);
        command.Parameters.AddWithValue("evidence", value.EvidenceSha256.Trim());
        command.Parameters.AddWithValue("signature", value.EvidenceSignature.Trim());
        command.Parameters.AddWithValue("key_id", value.EvidenceSigningKeyId.Trim());
        command.Parameters.AddWithValue("connection_version", value.ConnectionVersion);
        command.Parameters.AddWithValue("expires", value.ExpiresAt);
        command.Parameters.AddWithValue("user", value.UserId);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The adapter or tested integration connection configuration changed, or the adapter is not eligible for certification.");
        await RecordEventAsync(connection, transaction, value.TenantId, value.AdapterId,
            "Certified", null, value.UserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(value.TenantId, value.AdapterId, cancellationToken))!;
    }

    public async ValueTask<InsuranceConnectorAdapter> ActivateAsync(
        ActivateInsuranceConnectorAdapterCommand value,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE insurance_connector_adapters adapter SET
                status = 'Active',
                financial_actions_enabled = @financial,
                business_approval_reference = @approval,
                activated_by = @user,
                activated_at = now(),
                row_version = row_version + 1,
                updated_by = @user,
                updated_at = now()
            WHERE adapter.tenant_id = @tenant AND adapter.adapter_id = @adapter
              AND adapter.row_version = @expected AND adapter.status = 'Certified'
              AND adapter.certification_expires_at > now()
              AND adapter.evidence_signature IS NOT NULL
              AND adapter.evidence_signing_key_id IS NOT NULL
              AND EXISTS (
                  SELECT 1 FROM integration_connections connection
                  WHERE connection.tenant_id = adapter.tenant_id
                    AND connection.connection_id = adapter.connection_id
                    AND connection.status = 'Active'
                    AND connection.row_version = adapter.certified_connection_version)
              AND NOT EXISTS (
                  SELECT 1 FROM insurance_connector_adapters active_adapter
                  WHERE active_adapter.tenant_id = adapter.tenant_id
                    AND active_adapter.connection_id = adapter.connection_id
                    AND active_adapter.adapter_id <> adapter.adapter_id
                    AND active_adapter.status = 'Active')
            RETURNING adapter.adapter_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var lockConnection = new NpgsqlCommand("""
            SELECT connection.connection_id
            FROM insurance_connector_adapters adapter
            JOIN integration_connections connection
              ON connection.tenant_id = adapter.tenant_id
             AND connection.connection_id = adapter.connection_id
            WHERE adapter.tenant_id = @tenant AND adapter.adapter_id = @adapter
              AND adapter.row_version = @expected AND adapter.status = 'Certified'
              AND connection.status = 'Active'
              AND connection.row_version = adapter.certified_connection_version
            FOR UPDATE OF connection
            """, connection, transaction))
        {
            lockConnection.Parameters.AddWithValue("tenant", value.TenantId);
            lockConnection.Parameters.AddWithValue("adapter", value.AdapterId);
            lockConnection.Parameters.AddWithValue("expected", value.ExpectedVersion);
            if (await lockConnection.ExecuteScalarAsync(cancellationToken) is not Guid)
                throw new IntegrationConnectionConcurrencyException(
                    "The adapter changed, its integration connection is inactive, or its tested connection configuration is no longer current.");
        }
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("adapter", value.AdapterId);
        command.Parameters.AddWithValue("expected", value.ExpectedVersion);
        command.Parameters.AddWithValue("financial", value.EnableFinancialActions);
        command.Parameters.AddWithValue("approval", NpgsqlDbType.Text,
            (object?)Clean(value.BusinessApprovalReference) ?? DBNull.Value);
        command.Parameters.AddWithValue("user", value.UserId);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The adapter changed, its certification expired, its tested connection configuration is no longer current, its connection is inactive, or another adapter is already active for that connection.");
        await RecordEventAsync(connection, transaction, value.TenantId, value.AdapterId,
            "Activated", null, value.UserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(value.TenantId, value.AdapterId, cancellationToken))!;
    }

    public async ValueTask<InsuranceConnectorAdapter> SuspendAsync(
        string tenantId, Guid adapterId, long expectedVersion, string reason, string userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE insurance_connector_adapters SET
                status = 'Suspended', financial_actions_enabled = false,
                business_approval_reference = NULL, row_version = row_version + 1,
                updated_by = @user, updated_at = now()
            WHERE tenant_id = @tenant AND adapter_id = @adapter AND row_version = @expected
              AND status IN ('Certified', 'Active')
            RETURNING adapter_id
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("adapter", adapterId);
        command.Parameters.AddWithValue("expected", expectedVersion);
        command.Parameters.AddWithValue("user", userId);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The adapter changed or cannot be suspended from its current state.");
        await RecordEventAsync(connection, transaction, tenantId, adapterId, "Suspended",
            Clean(reason), userId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(tenantId, adapterId, cancellationToken))!;
    }

    private static async ValueTask RecordEventAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid adapterId, string eventType, string? reason, string userId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO insurance_connector_certification_events (
                event_id, tenant_id, adapter_id, connection_id, event_type, adapter_code,
                adapter_version, contract_version, customer_system_profile,
                conformance_suite_version, operation_codes_json, evidence_sha256,
                evidence_signature, evidence_signing_key_id, financial_actions_enabled,
                business_approval_reference, certification_expires_at,
                certified_connection_version, reason,
                actor_user_id)
            SELECT @id, adapter.tenant_id, adapter.adapter_id, adapter.connection_id,
                @type, adapter.adapter_code, adapter.adapter_version,
                adapter.contract_version, adapter.customer_system_profile,
                adapter.conformance_suite_version,
                CASE WHEN @type = 'DraftSaved' THEN adapter.supported_operations_json
                     ELSE adapter.certified_operations_json END,
                adapter.evidence_sha256, adapter.evidence_signature,
                adapter.evidence_signing_key_id, adapter.financial_actions_enabled,
                adapter.business_approval_reference, adapter.certification_expires_at,
                adapter.certified_connection_version, @reason, @user
            FROM insurance_connector_adapters adapter
            WHERE adapter.tenant_id = @tenant AND adapter.adapter_id = @adapter
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("adapter", adapterId);
        command.Parameters.AddWithValue("type", eventType);
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)reason ?? DBNull.Value);
        command.Parameters.AddWithValue("user", userId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The insurance connector adapter event snapshot could not be recorded.");
    }

    private static InsuranceConnectorAdapter Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6), NullableString(reader, 7),
        Enum.Parse<InsuranceConnectorCertificationStatus>(reader.GetString(8)),
        DeserializeOperations(reader.GetString(9)), DeserializeOperations(reader.GetString(10)),
        NullableString(reader, 11), NullableString(reader, 12), NullableString(reader, 13),
        NullableString(reader, 14), NullableString(reader, 15), NullableDate(reader, 16),
        NullableDate(reader, 17), reader.IsDBNull(18) ? null : reader.GetInt64(18),
        reader.GetBoolean(19), NullableString(reader, 20), NullableString(reader, 21),
        NullableDate(reader, 22), reader.GetInt64(23), reader.GetString(24),
        reader.GetString(25), reader.GetFieldValue<DateTimeOffset>(26),
        reader.GetFieldValue<DateTimeOffset>(27));

    private static IReadOnlyList<string> DeserializeOperations(string json) =>
        JsonSerializer.Deserialize<string[]>(json) ?? [];

    private static InsuranceConnectorComplianceState ComplianceState(
        IReadOnlyCollection<string> issues, bool runtimeEligible)
    {
        if (runtimeEligible)
            return issues.Contains("CertificationExpiring")
                ? InsuranceConnectorComplianceState.Expiring
                : InsuranceConnectorComplianceState.Eligible;
        if (issues.Contains("AdapterNotActive")) return InsuranceConnectorComplianceState.Inactive;
        if (issues.Contains("CertificationMissing"))
            return InsuranceConnectorComplianceState.CertificationMissing;
        if (issues.Contains("ConnectorIdentityUnbound"))
            return InsuranceConnectorComplianceState.ConnectorIdentityUnbound;
        if (issues.Contains("CertificationExpired")) return InsuranceConnectorComplianceState.Expired;
        if (issues.Contains("ConnectionInactive")
            || issues.Contains("ConnectionConfigurationChanged"))
            return InsuranceConnectorComplianceState.ConfigurationChanged;
        if (issues.Contains("CanonicalContractOutdated"))
            return InsuranceConnectorComplianceState.ContractOutdated;
        if (issues.Contains("CertificationEvidenceMissing"))
            return InsuranceConnectorComplianceState.EvidenceInvalid;
        return InsuranceConnectorComplianceState.OperationCoverageIncomplete;
    }

    private static string[] Normalize(IReadOnlyList<string> values) => values
        .Select(value => value.Trim()).Distinct(StringComparer.Ordinal)
        .OrderBy(value => value, StringComparer.Ordinal).ToArray();

    private static string? NullableString(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
    private static DateTimeOffset? NullableDate(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetFieldValue<DateTimeOffset>(index);
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value)
        ? null : value.Trim()[..Math.Min(value.Trim().Length, 2000)];
}
