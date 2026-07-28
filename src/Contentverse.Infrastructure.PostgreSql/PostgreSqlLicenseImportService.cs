using System.Text.Json;
using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlLicenseImportService(
    NpgsqlDataSource dataSource,
    ISystemClock clock) : ILicenseImportService
{
    public async ValueTask<LicenseImportResult> ImportUnsignedAsync(
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken = default)
    {
        ValidateUnsignedLicense(license);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            await UpsertTenantAsync(connection, transaction, license, cancellationToken);
            await UpsertFeaturesAsync(connection, transaction, license, cancellationToken);
            var licenseDocumentId = await InsertLicenseDocumentAsync(
                connection, transaction, license, cancellationToken);
            await ReplaceEntitlementsAsync(connection, transaction, license, cancellationToken);
            await ReplaceLimitsAsync(connection, transaction, license, cancellationToken);
            await ReplacePlansAsync(
                connection, transaction, license, licenseDocumentId, cancellationToken);
            await ReplaceSeatPoolsAsync(
                connection, transaction, license, licenseDocumentId, clock.UtcNow, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        return new LicenseImportResult(
            license.LicenseId,
            license.TenantId,
            license.Features.Count,
            license.Limits.Count,
            license.Plans?.Count ?? 0,
            license.SeatPools?.Count ?? 0,
            LicenseTrustLevel.UnsignedDevelopment,
            clock.UtcNow);
    }

    private static void ValidateUnsignedLicense(UnsignedLicenseDocument license)
    {
        ArgumentNullException.ThrowIfNull(license);

        if (!string.IsNullOrWhiteSpace(license.Signature))
        {
            throw new InvalidOperationException("Unsigned license import cannot accept a signed license.");
        }

        if (string.IsNullOrWhiteSpace(license.LicenseId))
        {
            throw new InvalidOperationException("License id is required.");
        }

        if (string.IsNullOrWhiteSpace(license.TenantId))
        {
            throw new InvalidOperationException("Tenant id is required.");
        }

        if (license.Features.Count == 0)
        {
            throw new InvalidOperationException("License must include at least one feature.");
        }

        var plans = license.Plans ?? [];
        var seatPools = license.SeatPools ?? [];
        var licensedFeatures = license.Features.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var planCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in plans)
        {
            if (string.IsNullOrWhiteSpace(plan.PlanCode) || !planCodes.Add(plan.PlanCode))
            {
                throw new InvalidOperationException("License plan codes are required and must be unique.");
            }
            if (string.IsNullOrWhiteSpace(plan.DisplayName) || plan.Features.Count == 0)
            {
                throw new InvalidOperationException($"License plan '{plan.PlanCode}' requires a display name and features.");
            }
            if (plan.Features.Any(feature => !licensedFeatures.Contains(feature)))
            {
                throw new InvalidOperationException(
                    $"License plan '{plan.PlanCode}' contains a feature not granted by the license.");
            }
        }

        var poolCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pool in seatPools)
        {
            if (string.IsNullOrWhiteSpace(pool.PoolCode) || !poolCodes.Add(pool.PoolCode))
            {
                throw new InvalidOperationException("License seat-pool codes are required and must be unique.");
            }
            if (string.IsNullOrWhiteSpace(pool.DisplayName) || !planCodes.Contains(pool.PlanCode))
            {
                throw new InvalidOperationException(
                    $"License seat pool '{pool.PoolCode}' must reference a plan in the same license.");
            }
            if (pool.Capacity <= 0 || pool.LeaseDurationSeconds is < 60 or > 86400)
            {
                throw new InvalidOperationException(
                    $"License seat pool '{pool.PoolCode}' has invalid capacity or lease duration.");
            }
        }
    }

    private static async Task UpsertTenantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status, created_at, updated_at)
            VALUES (@tenant_id, @display_name, @deployment_mode, 'Active', now(), now())
            ON CONFLICT (tenant_id) DO UPDATE
            SET display_name = EXCLUDED.display_name,
                deployment_mode = EXCLUDED.deployment_mode,
                status = 'Active',
                updated_at = now()
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", license.TenantId);
        command.Parameters.AddWithValue("display_name", license.CustomerName);
        command.Parameters.AddWithValue("deployment_mode", license.DeploymentMode.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpsertFeaturesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO features (feature_code, display_name, description, created_at)
            VALUES (@feature_code, @display_name, NULL, now())
            ON CONFLICT (feature_code) DO NOTHING
            """;

        foreach (var feature in license.Features.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("feature_code", feature);
            command.Parameters.AddWithValue("display_name", feature);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<Guid> InsertLicenseDocumentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO license_documents (
                license_document_id,
                tenant_id,
                license_payload,
                signature,
                starts_at,
                expires_at,
                created_at
            )
            VALUES (
                @license_document_id,
                @tenant_id,
                @license_payload,
                @signature,
                @starts_at,
                @expires_at,
                now()
            )
            """;

        var licenseDocumentId = Guid.NewGuid();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("license_document_id", licenseDocumentId);
        command.Parameters.AddWithValue("tenant_id", license.TenantId);
        command.Parameters.AddWithValue("license_payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(license));
        command.Parameters.AddWithValue("signature", (object?)license.Signature ?? DBNull.Value);
        command.Parameters.AddWithValue("starts_at", license.IssuedAt);
        command.Parameters.AddWithValue("expires_at", (object?)license.ExpiresAt ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return licenseDocumentId;
    }

    private static async Task ReplaceEntitlementsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken)
    {
        await using (var deleteCommand = new NpgsqlCommand(
            "DELETE FROM tenant_entitlements WHERE tenant_id = @tenant_id AND source = 'UnsignedLicense'",
            connection,
            transaction))
        {
            deleteCommand.Parameters.AddWithValue("tenant_id", license.TenantId);
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        const string insertSql = """
            INSERT INTO tenant_entitlements (
                tenant_id,
                feature_code,
                source,
                starts_at,
                expires_at,
                created_at
            )
            VALUES (
                @tenant_id,
                @feature_code,
                'UnsignedLicense',
                @starts_at,
                @expires_at,
                now()
            )
            ON CONFLICT (tenant_id, feature_code) DO UPDATE
            SET source = EXCLUDED.source,
                starts_at = EXCLUDED.starts_at,
                expires_at = EXCLUDED.expires_at,
                created_at = now()
            """;

        foreach (var feature in license.Features.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await using var command = new NpgsqlCommand(insertSql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", license.TenantId);
            command.Parameters.AddWithValue("feature_code", feature);
            command.Parameters.AddWithValue("starts_at", license.IssuedAt);
            command.Parameters.AddWithValue("expires_at", (object?)license.ExpiresAt ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task ReplaceLimitsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken)
    {
        await using (var deleteCommand = new NpgsqlCommand(
            "DELETE FROM tenant_limits WHERE tenant_id = @tenant_id AND source = 'UnsignedLicense'",
            connection,
            transaction))
        {
            deleteCommand.Parameters.AddWithValue("tenant_id", license.TenantId);
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        const string insertSql = """
            INSERT INTO tenant_limits (
                tenant_id,
                limit_code,
                limit_value,
                source,
                created_at
            )
            VALUES (
                @tenant_id,
                @limit_code,
                @limit_value,
                'UnsignedLicense',
                now()
            )
            ON CONFLICT (tenant_id, limit_code) DO UPDATE
            SET limit_value = EXCLUDED.limit_value,
                source = EXCLUDED.source,
                created_at = now()
            """;

        foreach (var limit in license.Limits)
        {
            await using var command = new NpgsqlCommand(insertSql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", license.TenantId);
            command.Parameters.AddWithValue("limit_code", limit.Key);
            command.Parameters.AddWithValue("limit_value", limit.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task ReplacePlansAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        Guid licenseDocumentId,
        CancellationToken cancellationToken)
    {
        var plans = license.Plans ?? [];
        var planCodes = plans.Select(plan => plan.PlanCode).ToArray();

        const string cancelSql = """
            UPDATE tenant_plan_entitlements
            SET status = 'Cancelled', updated_at = now()
            WHERE tenant_id = @tenant_id
              AND source = 'UnsignedLicense'
              AND NOT (plan_code = ANY(@plan_codes))
            """;
        await using (var command = new NpgsqlCommand(cancelSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", license.TenantId);
            command.Parameters.AddWithValue("plan_codes", NpgsqlDbType.Array | NpgsqlDbType.Text, planCodes);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        const string planSql = """
            INSERT INTO product_plans (
                plan_code, display_name, description, deployment_scope,
                is_active, created_at, updated_at)
            VALUES (
                @plan_code, @display_name, @description, @deployment_scope,
                true, now(), now())
            ON CONFLICT (plan_code) DO UPDATE SET
                display_name = EXCLUDED.display_name,
                description = EXCLUDED.description,
                deployment_scope = EXCLUDED.deployment_scope,
                is_active = true,
                updated_at = now()
            """;
        const string featureSql = """
            INSERT INTO product_plan_features (plan_code, feature_code, created_at)
            SELECT @plan_code, unnest(@features), now()
            """;
        const string entitlementSql = """
            INSERT INTO tenant_plan_entitlements (
                tenant_id, plan_code, source, license_document_id,
                starts_at, expires_at, status, created_at, updated_at)
            VALUES (
                @tenant_id, @plan_code, 'UnsignedLicense', @license_document_id,
                @starts_at, @expires_at, 'Active', now(), now())
            ON CONFLICT (tenant_id, plan_code) DO UPDATE SET
                source = EXCLUDED.source,
                license_document_id = EXCLUDED.license_document_id,
                starts_at = EXCLUDED.starts_at,
                expires_at = EXCLUDED.expires_at,
                status = 'Active',
                updated_at = now()
            """;

        foreach (var plan in plans)
        {
            await using (var command = new NpgsqlCommand(planSql, connection, transaction))
            {
                command.Parameters.AddWithValue("plan_code", plan.PlanCode);
                command.Parameters.AddWithValue("display_name", plan.DisplayName);
                command.Parameters.AddWithValue("description", (object?)plan.Description ?? DBNull.Value);
                command.Parameters.AddWithValue("deployment_scope", license.DeploymentMode.ToString());
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var delete = new NpgsqlCommand(
                             "DELETE FROM product_plan_features WHERE plan_code = @plan_code",
                             connection, transaction))
            {
                delete.Parameters.AddWithValue("plan_code", plan.PlanCode);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var command = new NpgsqlCommand(featureSql, connection, transaction))
            {
                command.Parameters.AddWithValue("plan_code", plan.PlanCode);
                command.Parameters.AddWithValue(
                    "features", NpgsqlDbType.Array | NpgsqlDbType.Text,
                    plan.Features.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var command = new NpgsqlCommand(entitlementSql, connection, transaction))
            {
                command.Parameters.AddWithValue("tenant_id", license.TenantId);
                command.Parameters.AddWithValue("plan_code", plan.PlanCode);
                command.Parameters.AddWithValue("license_document_id", licenseDocumentId);
                command.Parameters.AddWithValue("starts_at", license.IssuedAt);
                command.Parameters.AddWithValue("expires_at", (object?)license.ExpiresAt ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
    }

    private static async Task ReplaceSeatPoolsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        UnsignedLicenseDocument license,
        Guid licenseDocumentId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var pools = license.SeatPools ?? [];
        var poolCodes = pools.Select(pool => pool.PoolCode).ToArray();

        const string cancelSql = """
            UPDATE license_seat_pools
            SET status = 'Cancelled', updated_at = now()
            WHERE tenant_id = @tenant_id
              AND source = 'UnsignedLicense'
              AND NOT (pool_code = ANY(@pool_codes))
            """;
        await using (var command = new NpgsqlCommand(cancelSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", license.TenantId);
            command.Parameters.AddWithValue("pool_codes", NpgsqlDbType.Array | NpgsqlDbType.Text, poolCodes);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        const string currentSql = """
            SELECT pool.seat_type,
                   CASE pool.seat_type
                       WHEN 'Named' THEN (
                           SELECT count(*) FROM named_seat_assignments assignment
                           WHERE assignment.seat_pool_id = pool.seat_pool_id
                             AND assignment.released_at IS NULL)
                       ELSE (
                           SELECT count(*) FROM concurrent_seat_leases lease
                           WHERE lease.seat_pool_id = pool.seat_pool_id
                             AND lease.released_at IS NULL
                             AND lease.expires_at > @at)
                   END
            FROM license_seat_pools pool
            WHERE pool.tenant_id = @tenant_id AND pool.pool_code = @pool_code
            FOR UPDATE
            """;
        const string upsertSql = """
            INSERT INTO license_seat_pools (
                seat_pool_id, tenant_id, pool_code, display_name, plan_code,
                seat_type, capacity, lease_duration_seconds, source,
                license_document_id, starts_at, expires_at, status,
                created_at, updated_at)
            VALUES (
                @seat_pool_id, @tenant_id, @pool_code, @display_name, @plan_code,
                @seat_type, @capacity, @lease_duration_seconds, 'UnsignedLicense',
                @license_document_id, @starts_at, @expires_at, 'Active',
                now(), now())
            ON CONFLICT (tenant_id, pool_code) DO UPDATE SET
                display_name = EXCLUDED.display_name,
                plan_code = EXCLUDED.plan_code,
                seat_type = EXCLUDED.seat_type,
                capacity = EXCLUDED.capacity,
                lease_duration_seconds = EXCLUDED.lease_duration_seconds,
                source = EXCLUDED.source,
                license_document_id = EXCLUDED.license_document_id,
                starts_at = EXCLUDED.starts_at,
                expires_at = EXCLUDED.expires_at,
                status = 'Active',
                updated_at = now()
            """;

        foreach (var pool in pools)
        {
            await using (var current = new NpgsqlCommand(currentSql, connection, transaction))
            {
                current.Parameters.AddWithValue("tenant_id", license.TenantId);
                current.Parameters.AddWithValue("pool_code", pool.PoolCode);
                current.Parameters.AddWithValue("at", at);
                await using var reader = await current.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    var currentType = Enum.Parse<LicenseSeatType>(reader.GetString(0), true);
                    var activeUse = checked((int)reader.GetInt64(1));
                    if (activeUse > pool.Capacity)
                    {
                        throw new InvalidOperationException(
                            $"Seat pool '{pool.PoolCode}' capacity cannot be lower than its {activeUse} active assignments or leases.");
                    }
                    if (activeUse > 0 && currentType != pool.SeatType)
                    {
                        throw new InvalidOperationException(
                            $"Seat pool '{pool.PoolCode}' type cannot change while seats are in use.");
                    }
                }
            }

            await using var command = new NpgsqlCommand(upsertSql, connection, transaction);
            command.Parameters.AddWithValue("seat_pool_id", Guid.NewGuid());
            command.Parameters.AddWithValue("tenant_id", license.TenantId);
            command.Parameters.AddWithValue("pool_code", pool.PoolCode);
            command.Parameters.AddWithValue("display_name", pool.DisplayName);
            command.Parameters.AddWithValue("plan_code", pool.PlanCode);
            command.Parameters.AddWithValue("seat_type", pool.SeatType.ToString());
            command.Parameters.AddWithValue("capacity", pool.Capacity);
            command.Parameters.AddWithValue("lease_duration_seconds", pool.LeaseDurationSeconds);
            command.Parameters.AddWithValue("license_document_id", licenseDocumentId);
            command.Parameters.AddWithValue("starts_at", license.IssuedAt);
            command.Parameters.AddWithValue("expires_at", (object?)license.ExpiresAt ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
