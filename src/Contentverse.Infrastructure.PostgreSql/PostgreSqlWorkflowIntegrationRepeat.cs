using Contentverse.Modules.Workflows;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

internal static class PostgreSqlWorkflowIntegrationRepeat
{
    internal static async ValueTask<bool> AllowedAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string tenant,WorkflowNodeDefinition node,CancellationToken ct)
    {
        if(!Guid.TryParse(node.Configuration.GetValueOrDefault("connectionId"),out var connectionId))return false;
        await using var command=new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM integration_connections
              WHERE tenant_id=@tenant AND connection_id=@connection AND status='Active'
                AND upper(settings_json->'workflowOperations'->@operation->>'method')='GET'
                AND settings_json->'workflowOperations'->@operation->>'repeatSafety'='ReadOnly'
                AND COALESCE(settings_json->'workflowOperations'->@operation->>'deliveryMode','Synchronous')='Synchronous')
            """,connection,transaction);
        command.Parameters.AddWithValue("tenant",tenant);command.Parameters.AddWithValue("connection",connectionId);
        command.Parameters.AddWithValue("operation",node.Configuration.GetValueOrDefault(node.NodeType==WorkflowNodeType.IntegrationAction?"actionKey":"operationKey")??"");
        return await command.ExecuteScalarAsync(ct) is true;
    }
}
