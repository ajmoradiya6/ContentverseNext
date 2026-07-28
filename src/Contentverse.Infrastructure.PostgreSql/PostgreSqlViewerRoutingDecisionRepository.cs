using Contentverse.Modules.Viewer;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlViewerRoutingDecisionRepository(NpgsqlDataSource dataSource) : IViewerRoutingDecisionRepository
{
    public async ValueTask SaveAsync(ViewerRoutingRequest request, ViewerRoutingDecision decision, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO viewer_routing_decisions
                (decision_id, tenant_id, document_id, version_id, artifact_id, operation, media_type,
                 file_extension, selected_provider, required_feature, allowed, reason_code, failure_reason,
                 requested_by, created_at)
            VALUES
                (@decision_id, @tenant_id, @document_id, @version_id, @artifact_id, @operation, @media_type,
                 @file_extension, @provider, @feature, @allowed, @reason_code, @failure_reason,
                 @requested_by, @created_at)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("decision_id", decision.DecisionId);
        command.Parameters.AddWithValue("tenant_id", request.TenantId);
        command.Parameters.AddWithValue("document_id", request.DocumentId);
        command.Parameters.AddWithValue("version_id", request.VersionId);
        command.Parameters.AddWithValue("artifact_id", request.ArtifactId);
        command.Parameters.AddWithValue("operation", request.Operation.ToString());
        command.Parameters.AddWithValue("media_type", request.MediaType);
        command.Parameters.AddWithValue("file_extension", request.FileExtension);
        command.Parameters.AddWithValue("provider", (object?)decision.Provider?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("feature", decision.RequiredFeature);
        command.Parameters.AddWithValue("allowed", decision.Allowed);
        command.Parameters.AddWithValue("reason_code", decision.ReasonCode);
        command.Parameters.AddWithValue("failure_reason", (object?)decision.FailureReason ?? DBNull.Value);
        command.Parameters.AddWithValue("requested_by", request.RequestedBy);
        command.Parameters.AddWithValue("created_at", decision.DecidedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
