using System.Text.Json;
using Contentverse.Modules.Licensing;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlLicenseAuthorizationDecisionRepository(NpgsqlDataSource dataSource)
    : ILicenseAuthorizationDecisionRepository
{
    public async ValueTask SaveAsync(
        SeatAccessRequest request,
        SeatAccessDecision decision,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO authorization_decisions (
                decision_id, tenant_id, user_id, operation, feature_code, permission_code,
                access_profile_id, seat_pool_id, lease_id, allowed, reason_code,
                metadata_json, occurred_at)
            VALUES (
                @decision_id, @tenant_id, @user_id, @operation, @feature_code, @permission_code,
                @access_profile_id, @seat_pool_id, @lease_id, @allowed, @reason_code,
                @metadata_json, @occurred_at)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("decision_id", decision.DecisionId);
        command.Parameters.AddWithValue("tenant_id", request.TenantId);
        command.Parameters.AddWithValue("user_id", request.UserId);
        command.Parameters.AddWithValue("operation", request.Operation);
        command.Parameters.AddWithValue("feature_code", (object?)request.FeatureCode ?? DBNull.Value);
        command.Parameters.AddWithValue("permission_code", (object?)request.PermissionCode ?? DBNull.Value);
        command.Parameters.AddWithValue("access_profile_id", (object?)request.AccessProfileId ?? DBNull.Value);
        command.Parameters.AddWithValue("seat_pool_id", (object?)decision.SeatPoolId ?? DBNull.Value);
        command.Parameters.AddWithValue("lease_id", (object?)decision.LeaseId ?? DBNull.Value);
        command.Parameters.AddWithValue("allowed", decision.Allowed);
        command.Parameters.AddWithValue("reason_code", decision.ReasonCode);
        command.Parameters.AddWithValue(
            "metadata_json",
            NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(new { request.PoolCode, request.NodeId }));
        command.Parameters.AddWithValue("occurred_at", decision.DecidedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
