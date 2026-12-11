using Contentverse.Modules.Identity;
using Contentverse.Platform.Deployment;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCanonicalIdentityAccessRepository(NpgsqlDataSource dataSource)
    : ICanonicalIdentityAccessRepository
{
    public async ValueTask<CanonicalIdentityAccess> ProvisionAndResolveAsync(
        ApplicationUser externalUser,
        CancellationToken cancellationToken = default)
    {
        Validate(externalUser);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var deploymentMode = await ReadDeploymentModeAsync(
            connection, transaction, externalUser.TenantId, cancellationToken);

        await ValidateProvidersAsync(connection, transaction, externalUser, cancellationToken);
        var canonical = await FindExistingUserAsync(connection, transaction, externalUser, cancellationToken);
        var created = false;
        if (canonical is null)
        {
            canonical = await FindUserByEmailAsync(connection, transaction, externalUser, cancellationToken);
            if (canonical is null)
            {
                canonical = new CanonicalUser(Guid.NewGuid(), true);
                created = true;
            }
        }

        canonical = await SaveUserAsync(connection, transaction, externalUser, canonical, cancellationToken);
        await LinkExternalIdentitiesAsync(connection, transaction, externalUser, canonical.UserId, cancellationToken);
        await SaveExternalGroupSnapshotAsync(
            connection, transaction, externalUser.TenantId, canonical.UserId,
            externalUser.ExternalGroups, cancellationToken);
        var membershipActive = deploymentMode is not DeploymentMode.Saas
            || await HasActiveSaasMembershipAsync(
                connection, transaction, externalUser.TenantId, canonical.UserId, cancellationToken);
        var effectiveActive = canonical.IsActive && membershipActive;
        var profiles = effectiveActive
            ? await ResolveProfilesAsync(
                connection, transaction, externalUser, canonical.UserId, deploymentMode, cancellationToken)
            : [];
        var permissions = effectiveActive
            ? await ResolvePermissionsAsync(
                connection, transaction, externalUser.TenantId, canonical.UserId, profiles, cancellationToken)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accessConfigurationExists = await AccessConfigurationExistsAsync(
            connection, transaction, externalUser.TenantId, cancellationToken);

        if (created)
        {
            await RecordProvisioningAuditAsync(
                connection, transaction, externalUser.TenantId, canonical.UserId, externalUser, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new CanonicalIdentityAccess(
            canonical.UserId, effectiveActive, accessConfigurationExists, permissions, profiles);
    }

    private static async ValueTask<DeploymentMode> ReadDeploymentModeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        CancellationToken cancellationToken)
    {
        const string sql = "SELECT deployment_mode FROM tenants WHERE tenant_id = @tenant_id";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var value = await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Tenant '{tenantId}' was not found.");
        return Enum.Parse<DeploymentMode>((string)value, true);
    }

    private static async ValueTask<CanonicalUser?> FindExistingUserAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT users.user_id, users.is_active
            FROM external_user_identities identity
            JOIN users
              ON users.tenant_id = identity.tenant_id
             AND users.user_id = identity.user_id
            WHERE identity.tenant_id = @tenant_id
              AND identity.provider_id = @provider_id
              AND identity.provider_subject = @subject
            FOR UPDATE OF users
            """;
        CanonicalUser? found = null;
        foreach (var identity in user.ExternalIdentities)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", user.TenantId);
            command.Parameters.AddWithValue("provider_id", identity.ProviderId);
            command.Parameters.AddWithValue("subject", identity.Subject);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) continue;
            var current = new CanonicalUser(reader.GetGuid(0), reader.GetBoolean(1));
            if (found is not null && found.UserId != current.UserId)
            {
                throw new InvalidOperationException("External identities resolve to different canonical users.");
            }
            found = current;
        }
        return found;
    }

    private static async ValueTask<CanonicalUser?> FindUserByEmailAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT user_id, is_active
            FROM users
            WHERE tenant_id = @tenant_id AND lower(email) = @email
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", user.TenantId);
        command.Parameters.AddWithValue("email", NormalizeEmail(user.Email));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CanonicalUser(reader.GetGuid(0), reader.GetBoolean(1))
            : null;
    }

    private static async ValueTask<CanonicalUser> SaveUserAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser externalUser,
        CanonicalUser canonical,
        CancellationToken cancellationToken)
    {
        const string insertSql = """
            INSERT INTO users (user_id, tenant_id, display_name, email, is_active, created_at, updated_at)
            VALUES (@user_id, @tenant_id, @display_name, @email, true, now(), now())
            ON CONFLICT (user_id) DO NOTHING
            """;
        await using (var insert = new NpgsqlCommand(insertSql, connection, transaction))
        {
            AddUserParameters(insert, externalUser, canonical.UserId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        const string updateSql = """
            UPDATE users
            SET display_name = @display_name, email = @email, updated_at = now()
            WHERE tenant_id = @tenant_id AND user_id = @user_id
              AND (display_name IS DISTINCT FROM @display_name OR email IS DISTINCT FROM @email)
            """;
        await using (var update = new NpgsqlCommand(updateSql, connection, transaction))
        {
            AddUserParameters(update, externalUser, canonical.UserId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var read = new NpgsqlCommand(
            "SELECT user_id, is_active FROM users WHERE tenant_id = @tenant_id AND user_id = @user_id",
            connection, transaction);
        read.Parameters.AddWithValue("tenant_id", externalUser.TenantId);
        read.Parameters.AddWithValue("user_id", canonical.UserId);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CanonicalUser(reader.GetGuid(0), reader.GetBoolean(1))
            : throw new InvalidOperationException("Canonical user could not be saved.");
    }

    private static async ValueTask ValidateProvidersAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1 FROM external_identity_providers
                WHERE tenant_id = @tenant_id AND provider_id = @provider_id AND is_enabled)
            """;
        foreach (var providerId in user.ExternalIdentities.Select(value => value.ProviderId).Distinct())
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", user.TenantId);
            command.Parameters.AddWithValue("provider_id", providerId);
            if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
            {
                throw new IdentityProviderUnavailableException(user.TenantId, providerId);
            }
        }
    }

    private static async ValueTask SaveExternalGroupSnapshotAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        IReadOnlySet<string> externalGroups,
        CancellationToken cancellationToken)
    {
        await using (var clear = new NpgsqlCommand("""
            DELETE FROM repository_user_external_groups
            WHERE tenant_id = @tenant_id AND user_id = @user_id
            """, connection, transaction))
        {
            clear.Parameters.AddWithValue("tenant_id", tenantId);
            clear.Parameters.AddWithValue("user_id", userId);
            await clear.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var groupId in externalGroups
                     .Select(value => value.Trim())
                     .Where(value => value.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO repository_user_external_groups (
                    tenant_id, user_id, external_group_id, observed_at)
                VALUES (@tenant_id, @user_id, @external_group_id, now())
                """, connection, transaction);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            insert.Parameters.AddWithValue("user_id", userId);
            insert.Parameters.AddWithValue("external_group_id", groupId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async ValueTask LinkExternalIdentitiesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser user,
        Guid userId,
        CancellationToken cancellationToken)
    {
        const string insertSql = """
            INSERT INTO external_user_identities (
                external_identity_id, user_id, tenant_id, provider_id, provider_subject,
                user_principal_name, email, created_at)
            VALUES (@identity_id, @user_id, @tenant_id, @provider_id, @subject, @upn, @email, now())
            ON CONFLICT (tenant_id, provider_id, provider_subject) DO NOTHING
            """;
        foreach (var identity in user.ExternalIdentities)
        {
            await using (var insert = new NpgsqlCommand(insertSql, connection, transaction))
            {
                AddIdentityParameters(insert, user.TenantId, userId, identity, includeIdentityId: true);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            const string updateSql = """
                UPDATE external_user_identities
                SET user_principal_name = @upn, email = @email
                WHERE tenant_id = @tenant_id AND provider_id = @provider_id AND provider_subject = @subject
                  AND (user_principal_name IS DISTINCT FROM @upn OR email IS DISTINCT FROM @email)
                """;
            await using (var update = new NpgsqlCommand(updateSql, connection, transaction))
            {
                AddIdentityParameters(update, user.TenantId, userId, identity, includeIdentityId: false);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var read = new NpgsqlCommand(
                "SELECT user_id FROM external_user_identities WHERE tenant_id = @tenant_id AND provider_id = @provider_id AND provider_subject = @subject",
                connection, transaction);
            read.Parameters.AddWithValue("tenant_id", user.TenantId);
            read.Parameters.AddWithValue("provider_id", identity.ProviderId);
            read.Parameters.AddWithValue("subject", identity.Subject);
            var linkedUserId = (Guid)(await read.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("External identity could not be linked."));
            if (linkedUserId != userId)
            {
                throw new InvalidOperationException("External identity is already linked to another canonical user.");
            }
        }
    }

    private static async ValueTask<IReadOnlyList<ResolvedAccessProfile>> ResolveProfilesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser user,
        Guid userId,
        DeploymentMode deploymentMode,
        CancellationToken cancellationToken)
    {
        var profiles = new Dictionary<Guid, ResolvedAccessProfile>();
        if (deploymentMode is DeploymentMode.OnPremises && user.ExternalGroups.Count > 0)
        {
            const string groupSql = """
            SELECT DISTINCT profile.access_profile_id, profile.profile_code, profile.display_name,
                   profile.seat_pool_id, pool.pool_code, profile.priority
            FROM external_group_access_profile_mappings mapping
            JOIN access_profiles profile
              ON profile.tenant_id = mapping.tenant_id
             AND profile.access_profile_id = mapping.access_profile_id
            LEFT JOIN license_seat_pools pool
              ON pool.tenant_id = profile.tenant_id
             AND pool.seat_pool_id = profile.seat_pool_id
            WHERE mapping.tenant_id = @tenant_id
              AND mapping.provider_id = ANY(@provider_ids)
              AND mapping.external_group_id = ANY(@group_ids)
              AND mapping.is_active
              AND profile.is_active
            ORDER BY profile.priority DESC, profile.profile_code
            """;
            await using var groupCommand = new NpgsqlCommand(groupSql, connection, transaction);
            groupCommand.Parameters.AddWithValue("tenant_id", user.TenantId);
            groupCommand.Parameters.AddWithValue(
                "provider_ids", NpgsqlDbType.Array | NpgsqlDbType.Text,
                user.ExternalIdentities.Select(value => value.ProviderId).Distinct().ToArray());
            groupCommand.Parameters.AddWithValue(
                "group_ids", NpgsqlDbType.Array | NpgsqlDbType.Text,
                user.ExternalGroups.ToArray());
            await using var groupReader = await groupCommand.ExecuteReaderAsync(cancellationToken);
            while (await groupReader.ReadAsync(cancellationToken))
            {
                var profile = ReadResolvedProfile(groupReader);
                profiles[profile.AccessProfileId] = profile;
            }
        }

        if (deploymentMode is DeploymentMode.Saas)
        {
            const string saasSql = """
            SELECT DISTINCT profile.access_profile_id, profile.profile_code, profile.display_name,
                   profile.seat_pool_id, pool.pool_code, profile.priority
            FROM saas_memberships membership
            JOIN saas_subscriptions subscription
              ON subscription.tenant_id = membership.tenant_id
            JOIN access_profiles profile
              ON profile.tenant_id = membership.tenant_id
             AND profile.access_profile_id IN (
                  CASE WHEN membership.is_tenant_administrator
                       THEN subscription.administrator_profile_id END,
                  CASE WHEN subscription.status IN ('Active', 'Trialing', 'PastDue')
                       THEN (SELECT role.access_profile_id
                             FROM saas_access_roles role
                             WHERE role.tenant_id = membership.tenant_id
                               AND role.role_code = membership.content_role)
                  END)
            LEFT JOIN license_seat_pools pool
              ON pool.tenant_id = profile.tenant_id
             AND pool.seat_pool_id = profile.seat_pool_id
            WHERE membership.tenant_id = @tenant_id
              AND membership.user_id = @user_id
              AND membership.status = 'Active'
              AND profile.is_active
            ORDER BY profile.priority DESC, profile.profile_code
            """;
            await using var saasCommand = new NpgsqlCommand(saasSql, connection, transaction);
            saasCommand.Parameters.AddWithValue("tenant_id", user.TenantId);
            saasCommand.Parameters.AddWithValue("user_id", userId);
            await using var saasReader = await saasCommand.ExecuteReaderAsync(cancellationToken);
            while (await saasReader.ReadAsync(cancellationToken))
            {
                var profile = ReadResolvedProfile(saasReader);
                profiles[profile.AccessProfileId] = profile;
            }
        }
        return profiles.Values
            .OrderByDescending(value => value.Priority)
            .ThenBy(value => value.ProfileCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static ResolvedAccessProfile ReadResolvedProfile(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt32(5));

    private static async ValueTask<bool> HasActiveSaasMembershipAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1 FROM saas_memberships
                WHERE tenant_id = @tenant_id AND user_id = @user_id AND status = 'Active')
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async ValueTask<IReadOnlySet<string>> ResolvePermissionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        IReadOnlyList<ResolvedAccessProfile> profiles,
        CancellationToken cancellationToken)
    {
        var permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (profiles.Count > 0)
        {
            const string profileSql = """
                SELECT DISTINCT assignment.permission_code
                FROM access_profile_permissions assignment
                JOIN permissions permission ON permission.permission_code = assignment.permission_code
                WHERE assignment.access_profile_id = ANY(@profile_ids)
                  AND permission.is_active
                """;
            await using var profileCommand = new NpgsqlCommand(profileSql, connection, transaction);
            profileCommand.Parameters.AddWithValue(
                "profile_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid,
                profiles.Select(value => value.AccessProfileId).ToArray());
            await using var profileReader = await profileCommand.ExecuteReaderAsync(cancellationToken);
            while (await profileReader.ReadAsync(cancellationToken)) permissions.Add(profileReader.GetString(0));
        }

        // Forms are tenant-wide product capabilities. A Forms permission included in a
        // repository role becomes effective only from an Allow assignment at room level;
        // folder assignments continue to affect repository content only.
        const string roleSql = """
            SELECT DISTINCT role_permission.permission_code
            FROM repository_access_assignments assignment
            JOIN repository_security_scopes scope
              ON scope.security_scope_id = assignment.security_scope_id
             AND scope.tenant_id = assignment.tenant_id
             AND scope.folder_id IS NULL
            JOIN repository_roles role
              ON role.repository_role_id = assignment.repository_role_id
             AND role.tenant_id = assignment.tenant_id
             AND role.is_active
            JOIN repository_role_permissions role_permission
              ON role_permission.repository_role_id = role.repository_role_id
             AND role_permission.permission_code LIKE 'forms.%'
            JOIN permissions permission
              ON permission.permission_code = role_permission.permission_code
             AND permission.is_active
            LEFT JOIN repository_groups groups
              ON groups.tenant_id = assignment.tenant_id
             AND groups.group_id = assignment.group_id
             AND groups.is_active
            WHERE assignment.tenant_id = @tenant_id
              AND assignment.effect = 'Allow'
              AND (
                  (assignment.subject_type = 'User' AND assignment.user_id = @user_id)
                  OR (assignment.subject_type = 'Group' AND groups.group_id IS NOT NULL AND (
                      (groups.source = 'Native' AND EXISTS (
                          SELECT 1 FROM repository_group_memberships membership
                          WHERE membership.tenant_id = assignment.tenant_id
                            AND membership.group_id = assignment.group_id
                            AND membership.user_id = @user_id))
                      OR (groups.source = 'External' AND EXISTS (
                          SELECT 1 FROM repository_user_external_groups snapshot
                          WHERE snapshot.tenant_id = assignment.tenant_id
                            AND snapshot.user_id = @user_id
                            AND snapshot.external_group_id = groups.external_group_id)))))
            """;
        await using var roleCommand = new NpgsqlCommand(roleSql, connection, transaction);
        roleCommand.Parameters.AddWithValue("tenant_id", tenantId);
        roleCommand.Parameters.AddWithValue("user_id", userId);
        await using var roleReader = await roleCommand.ExecuteReaderAsync(cancellationToken);
        while (await roleReader.ReadAsync(cancellationToken)) permissions.Add(roleReader.GetString(0));
        return permissions;
    }

    private static async ValueTask<bool> AccessConfigurationExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                EXISTS (
                    SELECT 1 FROM external_group_access_profile_mappings
                    WHERE tenant_id = @tenant_id AND is_active)
                OR EXISTS (
                    SELECT 1 FROM saas_subscriptions
                    WHERE tenant_id = @tenant_id)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async ValueTask RecordProvisioningAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        ApplicationUser externalUser,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (
                @audit_event_id, @tenant_id, @user_id, 'identity.provisioned', 'User', @entity_id,
                true, NULL, jsonb_build_object('providerCount', @provider_count), now())
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("audit_event_id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId.ToString());
        command.Parameters.AddWithValue("entity_id", userId.ToString());
        command.Parameters.AddWithValue("provider_count", externalUser.ExternalIdentities.Count);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void Validate(ApplicationUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(user.TenantId)) throw new ArgumentException("Tenant is required.");
        if (string.IsNullOrWhiteSpace(user.DisplayName)) throw new ArgumentException("Display name is required.");
        if (string.IsNullOrWhiteSpace(user.Email)) throw new ArgumentException("Email is required.");
        if (user.ExternalIdentities.Count == 0) throw new ArgumentException("At least one external identity is required.");
        if (user.ExternalIdentities.Any(value =>
                string.IsNullOrWhiteSpace(value.ProviderId) || string.IsNullOrWhiteSpace(value.Subject)))
        {
            throw new ArgumentException("External identity provider and subject are required.");
        }
    }

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static void AddUserParameters(NpgsqlCommand command, ApplicationUser user, Guid userId)
    {
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("tenant_id", user.TenantId);
        command.Parameters.AddWithValue("display_name", user.DisplayName.Trim());
        command.Parameters.AddWithValue("email", NormalizeEmail(user.Email));
    }

    private static void AddIdentityParameters(
        NpgsqlCommand command,
        string tenantId,
        Guid userId,
        ExternalIdentity identity,
        bool includeIdentityId)
    {
        if (includeIdentityId) command.Parameters.AddWithValue("identity_id", Guid.NewGuid());
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("provider_id", identity.ProviderId);
        command.Parameters.AddWithValue("subject", identity.Subject);
        command.Parameters.AddWithValue("upn", (object?)identity.UserPrincipalName ?? DBNull.Value);
        command.Parameters.AddWithValue("email", (object?)identity.Email ?? DBNull.Value);
    }

    private sealed record CanonicalUser(Guid UserId, bool IsActive);
}
