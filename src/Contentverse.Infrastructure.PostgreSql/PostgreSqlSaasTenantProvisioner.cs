using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Licensing;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSaasTenantProvisioner(NpgsqlDataSource dataSource)
    : ISaasTenantProvisioner
{
    public async ValueTask<SaasTenantProvisioningResult> ProvisionAsync(
        ProvisionSaasTenantCommand value,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        SaasProvisioningRules.Validate(value);
        var command = Normalize(value);
        var requestHash = ComputeRequestHash(command);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable,
            cancellationToken);
        await AcquireLockAsync(connection, transaction, $"saas-tenant:{command.TenantId}", cancellationToken);

        var previous = await FindPreviousOperationAsync(
            connection, transaction, command, requestHash, cancellationToken);
        if (previous is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return previous;
        }

        if (await TenantExistsAsync(connection, transaction, command.TenantId, cancellationToken))
        {
            throw new SaasProvisioningConflictException(
                "TenantAlreadyExists",
                "The tenant ID already exists and was not created by this provisioning operation.");
        }

        await ValidateFeaturesAsync(
            connection, transaction, command.FeatureCodes, cancellationToken);
        await EnsurePlanAsync(connection, transaction, command, cancellationToken);

        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO tenants (
                tenant_id, display_name, deployment_mode, status, created_at, updated_at)
            VALUES (@tenant_id, @tenant_name, 'Saas', 'Active', @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("tenant_name", command.TenantName);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);

        var deploymentId = $"saas-{command.TenantId}";
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO deployments (
                deployment_id, tenant_id, display_name, deployment_mode,
                status, created_at, updated_at)
            VALUES (@deployment_id, @tenant_id, @display_name, 'Saas', 'Active', @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("deployment_id", deploymentId);
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("display_name", $"{command.TenantName} SaaS");
                parameters.AddWithValue("at", at);
            },
            cancellationToken);

        await ProvisionIdentityProviderAsync(
            connection, transaction, command, at, cancellationToken);

        var ownerUserId = Guid.NewGuid();
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO users (
                user_id, tenant_id, display_name, email, is_active, created_at, updated_at)
            VALUES (@user_id, @tenant_id, @display_name, @email, true, @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("user_id", ownerUserId);
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("display_name", command.OwnerDisplayName);
                parameters.AddWithValue("email", command.OwnerEmail);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);

        var administratorProfileId = await CreateProfileAsync(
            connection, transaction, command.TenantId,
            "tenant-administrator", "Tenant Administrator",
            "Manage the tenant, subscription, and members without document access.",
            10_000, ["platform.tenant-admin"], at, cancellationToken);
        var memberPermissions = await FindMemberPermissionsAsync(
            connection, transaction, command.FeatureCodes, cancellationToken);
        var memberProfileId = await CreateProfileAsync(
            connection, transaction, command.TenantId,
            "saas-member", "Member",
            "Create, manage, and use content features included in the subscription.",
            100, memberPermissions, at, cancellationToken);
        var viewerProfileId = await CreateProfileAsync(
            connection, transaction, command.TenantId,
            "saas-viewer", "Viewer",
            "View and open documents without document-management access.",
            50, ["documents.view"], at, cancellationToken);

        await ProvisionEntitlementsAsync(
            connection, transaction, command, at, cancellationToken);
        await ProvisionSubscriptionAsync(
            connection, transaction, command, administratorProfileId, at, cancellationToken);
        await ProvisionSaasRolesAsync(
            connection, transaction, command.TenantId,
            memberProfileId, viewerProfileId, at, cancellationToken);
        await ProvisionOwnerMembershipAsync(
            connection, transaction, command, ownerUserId, at, cancellationToken);

        Guid? starterRoomId = null;
        if (command.CreateStarterRoom)
        {
            starterRoomId = Guid.NewGuid();
            await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO rooms (
                    room_id, tenant_id, deployment_id, room_code, display_name,
                    data_isolation_mode, status, created_at, updated_at)
                VALUES (
                    @room_id, @tenant_id, @deployment_id, 'main', 'Main Room',
                    'SharedDatabase', 'Active', @at, @at)
                """,
                parameters =>
                {
                    parameters.AddWithValue("room_id", starterRoomId.Value);
                    parameters.AddWithValue("tenant_id", command.TenantId);
                    parameters.AddWithValue("deployment_id", deploymentId);
                    parameters.AddWithValue("at", at);
                },
                cancellationToken);
        }

        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO saas_tenant_provisioning_operations (
                tenant_id, request_hash, owner_user_id, administrator_profile_id,
                member_profile_id, viewer_profile_id, deployment_id, starter_room_id, created_at)
            VALUES (
                @tenant_id, @request_hash, @owner_user_id, @administrator_profile_id,
                @member_profile_id, @viewer_profile_id, @deployment_id, @starter_room_id, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("request_hash", requestHash);
                parameters.AddWithValue("owner_user_id", ownerUserId);
                parameters.AddWithValue("administrator_profile_id", administratorProfileId);
                parameters.AddWithValue("member_profile_id", memberProfileId);
                parameters.AddWithValue("viewer_profile_id", viewerProfileId);
                parameters.AddWithValue("deployment_id", deploymentId);
                parameters.AddWithValue(
                    "starter_room_id",
                    NpgsqlDbType.Uuid,
                    (object?)starterRoomId ?? DBNull.Value);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);

        await RecordAuditAsync(
            connection, transaction, command, ownerUserId, at, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Result(
            command, ownerUserId, administratorProfileId, memberProfileId,
            viewerProfileId, deploymentId, starterRoomId, wasCreated: true);
    }

    private static async ValueTask<SaasTenantProvisioningResult?> FindPreviousOperationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        string requestHash,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT request_hash, owner_user_id, administrator_profile_id,
                   member_profile_id, viewer_profile_id, deployment_id, starter_room_id
            FROM saas_tenant_provisioning_operations
            WHERE tenant_id = @tenant_id
            """;
        await using var query = new NpgsqlCommand(sql, connection, transaction);
        query.Parameters.AddWithValue("tenant_id", command.TenantId);
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        if (!string.Equals(reader.GetString(0), requestHash, StringComparison.Ordinal))
        {
            throw new SaasProvisioningConflictException(
                "ProvisioningRequestMismatch",
                "This tenant ID was already provisioned with different commercial or owner settings.");
        }
        return Result(
            command,
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetGuid(3),
            reader.GetGuid(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetGuid(6),
            wasCreated: false);
    }

    private static async ValueTask EnsurePlanAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        CancellationToken cancellationToken)
    {
        await AcquireLockAsync(connection, transaction, $"saas-plan:{command.PlanCode}", cancellationToken);
        const string findSql = """
            SELECT display_name, deployment_scope, is_active
            FROM product_plans
            WHERE plan_code = @plan_code
            """;
        await using var find = new NpgsqlCommand(findSql, connection, transaction);
        find.Parameters.AddWithValue("plan_code", command.PlanCode);
        await using var reader = await find.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            var planName = reader.GetString(0);
            var scope = reader.GetString(1);
            var active = reader.GetBoolean(2);
            await reader.CloseAsync();
            if (!active
                || scope is not ("Saas" or "Any")
                || !string.Equals(planName, command.PlanName, StringComparison.Ordinal))
            {
                throw new SaasProvisioningConflictException(
                    "PlanDefinitionMismatch",
                    "The existing plan definition does not match this SaaS provisioning request.");
            }
            var existingFeatures = await ReadPlanFeaturesAsync(
                connection, transaction, command.PlanCode, cancellationToken);
            if (!existingFeatures.SetEquals(command.FeatureCodes))
            {
                throw new SaasProvisioningConflictException(
                    "PlanFeatureMismatch",
                    "The existing plan has a different feature set.");
            }
            return;
        }
        await reader.CloseAsync();

        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO product_plans (
                plan_code, display_name, description, deployment_scope,
                is_active, created_at, updated_at)
            VALUES (
                @plan_code, @plan_name, 'SaaS subscription plan',
                'Saas', true, now(), now())
            """,
            parameters =>
            {
                parameters.AddWithValue("plan_code", command.PlanCode);
                parameters.AddWithValue("plan_name", command.PlanName);
            },
            cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO product_plan_features (plan_code, feature_code, created_at)
            SELECT @plan_code, unnest(@feature_codes), now()
            """,
            parameters =>
            {
                parameters.AddWithValue("plan_code", command.PlanCode);
                parameters.AddWithValue(
                    "feature_codes",
                    NpgsqlDbType.Array | NpgsqlDbType.Text,
                    command.FeatureCodes.Order(StringComparer.Ordinal).ToArray());
            },
            cancellationToken);
    }

    private static async ValueTask ValidateFeaturesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlySet<string> featureCodes,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT requested.feature_code
            FROM unnest(@feature_codes) requested(feature_code)
            LEFT JOIN features feature ON feature.feature_code = requested.feature_code
            WHERE feature.feature_code IS NULL
            ORDER BY requested.feature_code
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue(
            "feature_codes",
            NpgsqlDbType.Array | NpgsqlDbType.Text,
            featureCodes.Order(StringComparer.Ordinal).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var missing = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) missing.Add(reader.GetString(0));
        if (missing.Count > 0)
        {
            throw new ArgumentException(
                $"Unknown feature codes: {string.Join(", ", missing)}.");
        }
    }

    private static async ValueTask ProvisionIdentityProviderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO external_identity_providers (
                provider_id, tenant_id, provider_type, display_name, authority_url,
                client_id, client_secret_reference, metadata_json, is_enabled,
                version, updated_by, created_at, updated_at)
            VALUES (
                @provider_id, @tenant_id, 'Keycloak', 'Contentverse Identity',
                @authority_url, @client_id, NULL, '{}'::jsonb, true,
                1, 'saas-control-plane', @at, @at)
            """;
        await ExecuteAsync(
            connection,
            transaction,
            sql,
            parameters =>
            {
                parameters.AddWithValue("provider_id", command.IdentityProviderId);
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("authority_url", command.KeycloakAuthority);
                parameters.AddWithValue("client_id", command.KeycloakClientId);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
    }

    private static async ValueTask<Guid> CreateProfileAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string profileCode,
        string displayName,
        string description,
        int priority,
        IReadOnlyCollection<string> permissions,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var profileId = Guid.NewGuid();
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO access_profiles (
                access_profile_id, tenant_id, profile_code, display_name, description,
                seat_pool_id, priority, is_system, is_active, version, updated_by,
                created_at, updated_at)
            VALUES (
                @profile_id, @tenant_id, @profile_code, @display_name, @description,
                NULL, @priority, true, true, 1, 'saas-control-plane', @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("profile_id", profileId);
                parameters.AddWithValue("tenant_id", tenantId);
                parameters.AddWithValue("profile_code", profileCode);
                parameters.AddWithValue("display_name", displayName);
                parameters.AddWithValue("description", description);
                parameters.AddWithValue("priority", priority);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO access_profile_permissions (
                access_profile_id, permission_code, created_at)
            SELECT @profile_id, unnest(@permissions), @at
            """,
            parameters =>
            {
                parameters.AddWithValue("profile_id", profileId);
                parameters.AddWithValue(
                    "permissions",
                    NpgsqlDbType.Array | NpgsqlDbType.Text,
                    permissions.Order(StringComparer.Ordinal).ToArray());
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
        return profileId;
    }

    private static async ValueTask<IReadOnlyCollection<string>> FindMemberPermissionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        IReadOnlySet<string> features,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT permission_code
            FROM permissions
            WHERE is_active
              AND required_feature_code = ANY(@features)
            ORDER BY permission_code
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue(
            "features",
            NpgsqlDbType.Array | NpgsqlDbType.Text,
            features.Order(StringComparer.Ordinal).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var permissions = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) permissions.Add(reader.GetString(0));
        return permissions;
    }

    private static async ValueTask ProvisionEntitlementsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO tenant_plan_entitlements (
                tenant_id, plan_code, source, license_document_id,
                starts_at, expires_at, status, created_at, updated_at)
            VALUES (
                @tenant_id, @plan_code, 'SaasControlPlane', NULL,
                @at, NULL, 'Active', @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("plan_code", command.PlanCode);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO tenant_entitlements (
                tenant_id, feature_code, source, starts_at, expires_at, created_at)
            SELECT @tenant_id, unnest(@feature_codes), 'SaasControlPlane', @at, NULL, @at
            """,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue(
                    "feature_codes",
                    NpgsqlDbType.Array | NpgsqlDbType.Text,
                    command.FeatureCodes.Order(StringComparer.Ordinal).ToArray());
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
    }

    private static ValueTask ProvisionSubscriptionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        Guid administratorProfileId,
        DateTimeOffset at,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO saas_subscriptions (
                tenant_id, plan_code, administrator_profile_id, purchased_seats,
                status, source, external_subscription_id, current_period_starts_at,
                current_period_ends_at, version, created_at, updated_at)
            VALUES (
                @tenant_id, @plan_code, @administrator_profile_id, @purchased_seats,
                @status, 'SaasControlPlane', NULL, @at, NULL, 1, @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("plan_code", command.PlanCode);
                parameters.AddWithValue("administrator_profile_id", administratorProfileId);
                parameters.AddWithValue("purchased_seats", command.PurchasedSeats);
                parameters.AddWithValue("status", command.SubscriptionStatus.ToString());
                parameters.AddWithValue("at", at);
            },
            cancellationToken);

    private static async ValueTask ProvisionSaasRolesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid memberProfileId,
        Guid viewerProfileId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO saas_access_roles (
                tenant_id, role_code, access_profile_id, created_at, updated_at)
            VALUES
                (@tenant_id, 'Member', @member_profile_id, @at, @at),
                (@tenant_id, 'Viewer', @viewer_profile_id, @at, @at)
            """;
        await ExecuteAsync(
            connection,
            transaction,
            sql,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", tenantId);
                parameters.AddWithValue("member_profile_id", memberProfileId);
                parameters.AddWithValue("viewer_profile_id", viewerProfileId);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
    }

    private static ValueTask ProvisionOwnerMembershipAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        Guid ownerUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO saas_memberships (
                tenant_id, user_id, content_role, is_tenant_administrator, is_tenant_owner,
                status, invited_by_user_id, joined_at, version, created_at, updated_at)
            VALUES (
                @tenant_id, @user_id, @content_role, true, true,
                'Active', NULL, @at, 1, @at, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("user_id", ownerUserId);
                parameters.AddWithValue(
                    "content_role",
                    NpgsqlDbType.Text,
                    command.OwnerContentRole is null
                        ? DBNull.Value
                        : command.OwnerContentRole.Value.ToString());
                parameters.AddWithValue("at", at);
            },
            cancellationToken);

    private static async ValueTask RecordAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ProvisionSaasTenantCommand command,
        Guid ownerUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var metadata = JsonSerializer.Serialize(new
        {
            command.PlanCode,
            command.PurchasedSeats,
            SubscriptionStatus = command.SubscriptionStatus.ToString(),
            Features = command.FeatureCodes.Order(StringComparer.Ordinal),
            OwnerContentRole = command.OwnerContentRole?.ToString() ?? "None",
            command.CreateStarterRoom
        });
        await ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (
                @audit_event_id, @tenant_id, @user_id, 'saas.tenant.provisioned',
                'Tenant', @tenant_id, true, NULL, @metadata_json, @at)
            """,
            parameters =>
            {
                parameters.AddWithValue("audit_event_id", Guid.NewGuid());
                parameters.AddWithValue("tenant_id", command.TenantId);
                parameters.AddWithValue("user_id", ownerUserId.ToString());
                parameters.AddWithValue("metadata_json", NpgsqlDbType.Jsonb, metadata);
                parameters.AddWithValue("at", at);
            },
            cancellationToken);
    }

    private static async ValueTask<HashSet<string>> ReadPlanFeaturesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string planCode,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT feature_code
            FROM product_plan_features
            WHERE plan_code = @plan_code
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("plan_code", planCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken)) result.Add(reader.GetString(0));
        return result;
    }

    private static async ValueTask<bool> TenantExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM tenants WHERE tenant_id = @tenant_id)",
            connection,
            transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async ValueTask AcquireLockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string lockKey,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))",
            connection,
            transaction);
        command.Parameters.AddWithValue("lock_key", lockKey);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        Action<NpgsqlParameterCollection> addParameters,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        addParameters(command.Parameters);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static ProvisionSaasTenantCommand Normalize(ProvisionSaasTenantCommand value) =>
        value with
        {
            TenantName = value.TenantName.Trim(),
            PlanName = value.PlanName.Trim(),
            FeatureCodes = new HashSet<string>(
                value.FeatureCodes.Select(feature => feature.Trim()),
                StringComparer.Ordinal),
            OwnerEmail = value.OwnerEmail.Trim().ToLowerInvariant(),
            OwnerDisplayName = value.OwnerDisplayName.Trim(),
            KeycloakAuthority = value.KeycloakAuthority.Trim().TrimEnd('/'),
            KeycloakClientId = value.KeycloakClientId.Trim()
        };

    private static string ComputeRequestHash(ProvisionSaasTenantCommand command)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            command.TenantId,
            command.TenantName,
            command.PlanCode,
            command.PlanName,
            command.PurchasedSeats,
            FeatureCodes = command.FeatureCodes.Order(StringComparer.Ordinal),
            command.OwnerEmail,
            command.OwnerDisplayName,
            OwnerContentRole = command.OwnerContentRole?.ToString(),
            command.IdentityProviderId,
            command.KeycloakAuthority,
            command.KeycloakClientId,
            command.CreateStarterRoom,
            SubscriptionStatus = command.SubscriptionStatus.ToString()
        });
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    private static SaasTenantProvisioningResult Result(
        ProvisionSaasTenantCommand command,
        Guid ownerUserId,
        Guid administratorProfileId,
        Guid memberProfileId,
        Guid viewerProfileId,
        string deploymentId,
        Guid? starterRoomId,
        bool wasCreated) =>
        new(
            command.TenantId,
            command.TenantName,
            command.PlanCode,
            command.PurchasedSeats,
            ownerUserId,
            command.OwnerEmail,
            command.OwnerContentRole,
            administratorProfileId,
            memberProfileId,
            viewerProfileId,
            deploymentId,
            starterRoomId,
            wasCreated);
}
