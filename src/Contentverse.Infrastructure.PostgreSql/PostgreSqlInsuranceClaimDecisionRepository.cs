using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlInsuranceClaimDecisionRepository(NpgsqlDataSource dataSource)
    : IInsuranceClaimDecisionRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private const string PolicyProjection = """
        SELECT policy_id, tenant_id, policy_code, version_number, name, description, status,
               definition_json::text, row_version, created_by, updated_by,
               created_at, updated_at, activated_at
        FROM insurance_claim_decision_policies
        """;

    public async ValueTask<IReadOnlyList<InsuranceClaimDecisionPolicy>> ListPoliciesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(PolicyProjection
            + " WHERE tenant_id=@tenant ORDER BY lower(policy_code), version_number DESC");
        command.Parameters.AddWithValue("tenant", tenantId);
        var values = new List<InsuranceClaimDecisionPolicy>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadPolicy(reader));
        return values;
    }

    public async ValueTask<InsuranceClaimDecisionPolicy?> FindPolicyAsync(
        string tenantId, Guid policyId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(
            PolicyProjection + " WHERE tenant_id=@tenant AND policy_id=@policy");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("policy", policyId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPolicy(reader) : null;
    }

    public async ValueTask<InsuranceClaimDecisionPolicy?> FindActivePolicyAsync(
        string tenantId, string policyCode, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(PolicyProjection
            + " WHERE tenant_id=@tenant AND lower(policy_code)=lower(@code) AND status='Active'");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("code", policyCode.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPolicy(reader) : null;
    }

    public async ValueTask<IReadOnlyList<InsuranceClaimDecisionPolicyEvent>> ListPolicyEventsAsync(
        string tenantId, Guid policyId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT event_id, tenant_id, policy_id, policy_code, version_number,
                   previous_status, current_status, name, definition_json::text,
                   actor_user_id, occurred_at
            FROM insurance_claim_decision_policy_events
            WHERE tenant_id=@tenant AND policy_id=@policy
            ORDER BY occurred_at DESC, event_id DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("policy", policyId);
        var values = new List<InsuranceClaimDecisionPolicyEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetString(3), reader.GetInt32(4), reader.IsDBNull(5) ? null
                    : Enum.Parse<InsuranceClaimDecisionPolicyStatus>(reader.GetString(5)),
                Enum.Parse<InsuranceClaimDecisionPolicyStatus>(reader.GetString(6)),
                reader.GetString(7), JsonSerializer.Deserialize<InsuranceClaimDecisionPolicyDefinition>(
                    reader.GetString(8), JsonOptions)
                    ?? throw new InvalidOperationException("Insurance decision policy event is invalid."),
                reader.GetString(9), reader.GetFieldValue<DateTimeOffset>(10)));
        return values;
    }

    public async ValueTask<InsuranceClaimDecisionPolicy> SaveDraftAsync(
        SaveInsuranceClaimDecisionPolicyCommand value,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO insurance_claim_decision_policies (
                policy_id, tenant_id, policy_code, version_number, name, description,
                status, definition_json, created_by, updated_by)
            VALUES (@policy, @tenant, @code,
                COALESCE((SELECT max(version_number)+1 FROM insurance_claim_decision_policies
                    WHERE tenant_id=@tenant AND lower(policy_code)=lower(@code)), 1),
                @name, @description, 'Draft', @definition, @user, @user)
            ON CONFLICT (policy_id) DO UPDATE SET
                policy_code=EXCLUDED.policy_code, name=EXCLUDED.name,
                description=EXCLUDED.description, definition_json=EXCLUDED.definition_json,
                row_version=insurance_claim_decision_policies.row_version+1,
                updated_by=EXCLUDED.updated_by, updated_at=now()
            WHERE insurance_claim_decision_policies.tenant_id=EXCLUDED.tenant_id
              AND insurance_claim_decision_policies.status='Draft'
              AND insurance_claim_decision_policies.row_version=@expected
            RETURNING policy_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("policy", value.PolicyId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("code", value.PolicyCode.Trim());
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue("description", NpgsqlDbType.Text,
            (object?)Clean(value.Description, 1000) ?? DBNull.Value);
        command.Parameters.AddWithValue("definition", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(value.Definition, JsonOptions));
        command.Parameters.AddWithValue("user", value.UserId);
        command.Parameters.AddWithValue("expected", value.ExpectedVersion ?? 0);
        try
        {
            if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
                throw new IntegrationConnectionConcurrencyException(
                    "The policy changed, is immutable, or belongs to another tenant.");
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new IntegrationConnectionConcurrencyException(
                "A draft already exists for this policy code.");
        }
        return (await FindPolicyAsync(value.TenantId, value.PolicyId, cancellationToken))!;
    }

    public async ValueTask<InsuranceClaimDecisionPolicy> ActivateAsync(
        string tenantId, Guid policyId, long expectedVersion, string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string code;
        await using (var draft = new NpgsqlCommand("""
            SELECT policy_code FROM insurance_claim_decision_policies
            WHERE tenant_id=@tenant AND policy_id=@policy AND status='Draft'
              AND row_version=@expected FOR UPDATE
            """, connection, transaction))
        {
            draft.Parameters.AddWithValue("tenant", tenantId);
            draft.Parameters.AddWithValue("policy", policyId);
            draft.Parameters.AddWithValue("expected", expectedVersion);
            code = await draft.ExecuteScalarAsync(cancellationToken) as string
                ?? throw new IntegrationConnectionConcurrencyException(
                    "The policy changed or is not an activatable draft.");
        }
        await using (var supersede = new NpgsqlCommand("""
            UPDATE insurance_claim_decision_policies SET status='Superseded',
                row_version=row_version+1, updated_by=@user, updated_at=now()
            WHERE tenant_id=@tenant AND lower(policy_code)=lower(@code) AND status='Active'
            """, connection, transaction))
        {
            supersede.Parameters.AddWithValue("tenant", tenantId);
            supersede.Parameters.AddWithValue("code", code);
            supersede.Parameters.AddWithValue("user", userId);
            await supersede.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var activate = new NpgsqlCommand("""
            UPDATE insurance_claim_decision_policies SET status='Active', activated_at=now(),
                row_version=row_version+1, updated_by=@user, updated_at=now()
            WHERE tenant_id=@tenant AND policy_id=@policy AND status='Draft'
              AND row_version=@expected
            """, connection, transaction))
        {
            activate.Parameters.AddWithValue("tenant", tenantId);
            activate.Parameters.AddWithValue("policy", policyId);
            activate.Parameters.AddWithValue("expected", expectedVersion);
            activate.Parameters.AddWithValue("user", userId);
            if (await activate.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new IntegrationConnectionConcurrencyException("Policy activation lost concurrency.");
        }
        await transaction.CommitAsync(cancellationToken);
        return (await FindPolicyAsync(tenantId, policyId, cancellationToken))!;
    }

    public async ValueTask<InsuranceClaimDecisionPolicy> ArchiveAsync(
        string tenantId, Guid policyId, long expectedVersion, string userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE insurance_claim_decision_policies SET status='Archived',
                row_version=row_version+1, updated_by=@user, updated_at=now()
            WHERE tenant_id=@tenant AND policy_id=@policy AND row_version=@expected
              AND status IN ('Draft','Active') RETURNING policy_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("policy", policyId);
        command.Parameters.AddWithValue("expected", expectedVersion);
        command.Parameters.AddWithValue("user", userId);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The policy changed or cannot be archived.");
        return (await FindPolicyAsync(tenantId, policyId, cancellationToken))!;
    }

    public async ValueTask<InsuranceClaimDecision> RecordDecisionAsync(
        RecordInsuranceClaimDecisionCommand value,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO insurance_claim_decisions (
                decision_id, tenant_id, policy_id, policy_code, policy_version_number,
                context_sha256, outcome, dimensions_json, claim_id, document_id,
                workflow_instance_id, evaluated_by)
            SELECT @decision, @tenant, policy_id, policy_code, version_number, @hash,
                @outcome, @dimensions, @claim, @document, @workflow, @user
            FROM insurance_claim_decision_policies
            WHERE tenant_id=@tenant AND policy_id=@policy AND status='Active'
              AND version_number=@version
            RETURNING decision_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("decision", value.DecisionId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("policy", value.Policy.PolicyId);
        command.Parameters.AddWithValue("version", value.Policy.VersionNumber);
        command.Parameters.AddWithValue("hash", InsuranceClaimDecisionEngine.ContextSha256(value.Context));
        command.Parameters.AddWithValue("outcome", value.Outcome.ToString());
        command.Parameters.AddWithValue("dimensions", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(value.Dimensions, JsonOptions));
        command.Parameters.AddWithValue("claim", NpgsqlDbType.Text,
            (object?)Clean(value.Context.ClaimId, 200) ?? DBNull.Value);
        command.Parameters.AddWithValue("document", NpgsqlDbType.Uuid,
            (object?)value.Context.DocumentId ?? DBNull.Value);
        command.Parameters.AddWithValue("workflow", NpgsqlDbType.Uuid,
            (object?)value.Context.WorkflowInstanceId ?? DBNull.Value);
        command.Parameters.AddWithValue("user", value.UserId);
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid)
            throw new IntegrationConnectionConcurrencyException(
                "The active decision policy changed before the decision could be recorded.");
        return await FindDecisionAsync(value.TenantId, value.DecisionId, cancellationToken)
            ?? throw new InvalidOperationException("The recorded decision could not be read.");
    }

    public async ValueTask<IReadOnlyList<InsuranceClaimDecision>> ListDecisionsAsync(
        string tenantId, Guid? documentId, int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT decision_id, tenant_id, policy_id, policy_code, policy_version_number,
                   context_sha256, outcome, dimensions_json::text, claim_id, document_id,
                   workflow_instance_id, evaluated_by, evaluated_at
            FROM insurance_claim_decisions
            WHERE tenant_id=@tenant AND (@document IS NULL OR document_id=@document)
            ORDER BY evaluated_at DESC LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", NpgsqlDbType.Uuid,
            (object?)documentId ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        var values = new List<InsuranceClaimDecision>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetString(3), reader.GetInt32(4), reader.GetString(5),
                Enum.Parse<InsuranceClaimDecisionOutcome>(reader.GetString(6)),
                JsonSerializer.Deserialize<InsuranceClaimDimensionDecision[]>(reader.GetString(7),
                    JsonOptions) ?? [], reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetGuid(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.GetString(11),
                reader.GetFieldValue<DateTimeOffset>(12)));
        return values;
    }

    private static InsuranceClaimDecisionPolicy ReadPolicy(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
        reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
        Enum.Parse<InsuranceClaimDecisionPolicyStatus>(reader.GetString(6)),
        JsonSerializer.Deserialize<InsuranceClaimDecisionPolicyDefinition>(reader.GetString(7),
            JsonOptions) ?? throw new InvalidOperationException("Insurance decision policy is invalid."),
        reader.GetInt64(8), reader.GetString(9), reader.GetString(10),
        reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13));

    private async ValueTask<InsuranceClaimDecision?> FindDecisionAsync(
        string tenantId, Guid decisionId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT decision_id, tenant_id, policy_id, policy_code, policy_version_number,
                   context_sha256, outcome, dimensions_json::text, claim_id, document_id,
                   workflow_instance_id, evaluated_by, evaluated_at
            FROM insurance_claim_decisions
            WHERE tenant_id=@tenant AND decision_id=@decision
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("decision", decisionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadDecision(reader);
    }

    private static InsuranceClaimDecision ReadDecision(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3),
        reader.GetInt32(4), reader.GetString(5),
        Enum.Parse<InsuranceClaimDecisionOutcome>(reader.GetString(6)),
        JsonSerializer.Deserialize<InsuranceClaimDimensionDecision[]>(reader.GetString(7),
            JsonOptions) ?? [], reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetGuid(9),
        reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.GetString(11),
        reader.GetFieldValue<DateTimeOffset>(12));

    private static string? Clean(string? value, int maximum) => string.IsNullOrWhiteSpace(value)
        ? null : value.Trim()[..Math.Min(value.Trim().Length, maximum)];
}
