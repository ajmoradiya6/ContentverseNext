using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSaasOrganizationRepository(NpgsqlDataSource dataSource)
    : ISaasOrganizationRepository
{
    public async ValueTask<IReadOnlyList<SaasOrganizationMembership>> ListForExternalIdentityAsync(
        string providerId,
        string providerSubject,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant.tenant_id, tenant.display_name, subscription.status,
                   membership.content_role, membership.is_tenant_administrator,
                   membership.is_tenant_owner, tenant.status, tenant.created_at,
                   tenant.scheduled_deletion_at
            FROM external_user_identities identity
            JOIN saas_memberships membership
              ON membership.tenant_id = identity.tenant_id
             AND membership.user_id = identity.user_id
             AND membership.status = 'Active'
            JOIN tenants tenant
              ON tenant.tenant_id = membership.tenant_id
             AND tenant.status IN ('Active', 'PendingDeletion')
            JOIN saas_subscriptions subscription
              ON subscription.tenant_id = tenant.tenant_id
            WHERE identity.provider_id = @provider_id
              AND identity.provider_subject = @provider_subject
            ORDER BY
                CASE WHEN tenant.status = 'Active' THEN 0 ELSE 1 END,
                tenant.display_name,
                tenant.tenant_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("provider_id", providerId);
        command.Parameters.AddWithValue("provider_subject", providerSubject);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<SaasOrganizationMembership>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new SaasOrganizationMembership(
                reader.GetString(0),
                reader.GetString(1),
                Enum.Parse<SaasSubscriptionStatus>(reader.GetString(2), true),
                reader.IsDBNull(3)
                    ? null
                    : Enum.Parse<SaasContentRole>(reader.GetString(3), true),
                reader.GetBoolean(4),
                reader.GetBoolean(5),
                Enum.Parse<TenantStatus>(reader.GetString(6), true),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return values;
    }

    public async ValueTask<SaasOrganizationDetails?> FindForExternalIdentityAsync(
        string providerId,
        string providerSubject,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant.tenant_id, tenant.display_name, subscription.status,
                   tenant.status, membership.is_tenant_administrator,
                   membership.is_tenant_owner, membership.user_id,
                   subscription.purchased_seats,
                   (SELECT count(*)::int FROM saas_memberships value
                    WHERE value.tenant_id = tenant.tenant_id AND value.status = 'Active'),
                   (SELECT count(*)::int FROM rooms room
                    WHERE room.tenant_id = tenant.tenant_id AND room.status = 'Active'),
                   (SELECT count(*)::bigint FROM documents document
                    WHERE document.tenant_id = tenant.tenant_id),
                   tenant.created_at, tenant.deletion_requested_at,
                   tenant.scheduled_deletion_at
            FROM external_user_identities identity
            JOIN saas_memberships membership
              ON membership.tenant_id = identity.tenant_id
             AND membership.user_id = identity.user_id
             AND membership.status = 'Active'
            JOIN tenants tenant ON tenant.tenant_id = membership.tenant_id
            JOIN saas_subscriptions subscription ON subscription.tenant_id = tenant.tenant_id
            WHERE identity.provider_id = @provider_id
              AND identity.provider_subject = @provider_subject
              AND tenant.tenant_id = @tenant_id
              AND tenant.status IN ('Active', 'PendingDeletion')
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("provider_id", providerId);
        command.Parameters.AddWithValue("provider_subject", providerSubject);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new SaasOrganizationDetails(
            reader.GetString(0),
            reader.GetString(1),
            Enum.Parse<SaasSubscriptionStatus>(reader.GetString(2), true),
            Enum.Parse<TenantStatus>(reader.GetString(3), true),
            reader.GetBoolean(4),
            reader.GetBoolean(5),
            reader.GetGuid(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetInt64(10),
            reader.GetFieldValue<DateTimeOffset>(11),
            reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13));
    }

    public async ValueTask RegisterDirectSignupAsync(
        string providerId,
        string providerSubject,
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO saas_direct_signup_organizations (
                provider_id, provider_subject, tenant_id, created_at)
            VALUES (@provider_id, @provider_subject, @tenant_id, @at)
            ON CONFLICT (provider_id, provider_subject, tenant_id) DO NOTHING
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("provider_id", providerId);
        command.Parameters.AddWithValue("provider_subject", providerSubject);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask RenameAsync(
        string tenantId,
        string displayName,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE tenants
            SET display_name = @display_name, updated_at = @at
            WHERE tenant_id = @tenant_id AND status = 'Active'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("display_name", displayName);
        command.Parameters.AddWithValue("at", at);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new KeyNotFoundException("Active organization was not found.");
    }

    public async ValueTask RequestClosureAsync(
        string tenantId,
        Guid requestedByUserId,
        DateTimeOffset requestedAt,
        DateTimeOffset scheduledDeletionAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE tenants tenant
            SET status = 'PendingDeletion',
                deletion_requested_at = @requested_at,
                scheduled_deletion_at = @scheduled_at,
                deletion_requested_by_user_id = @requested_by,
                updated_at = @requested_at
            WHERE tenant.tenant_id = @tenant_id
              AND tenant.status = 'Active'
              AND EXISTS (
                  SELECT 1 FROM saas_memberships membership
                  WHERE membership.tenant_id = tenant.tenant_id
                    AND membership.user_id = @requested_by
                    AND membership.is_tenant_owner
                    AND membership.status = 'Active')
              AND NOT EXISTS (
                  SELECT 1 FROM saas_subscriptions subscription
                  WHERE subscription.tenant_id = tenant.tenant_id
                    AND subscription.status NOT IN ('Setup', 'Cancelled'))
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("requested_by", requestedByUserId);
        command.Parameters.AddWithValue("requested_at", requestedAt);
        command.Parameters.AddWithValue("scheduled_at", scheduledDeletionAt);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException(
                "The organization could not be closed. Verify ownership and cancel active billing first.");
    }

    public async ValueTask RestoreAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE tenants
            SET status = 'Active',
                deletion_requested_at = NULL,
                scheduled_deletion_at = NULL,
                deletion_requested_by_user_id = NULL,
                updated_at = @at
            WHERE tenant_id = @tenant_id AND status = 'PendingDeletion'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new KeyNotFoundException("Closing organization was not found.");
    }
}
