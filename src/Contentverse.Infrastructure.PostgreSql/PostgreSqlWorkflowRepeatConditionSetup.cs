using System.Globalization;
using System.Text.Json;
using Contentverse.Modules.Workflows;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRepository
{
    private static async ValueTask ValidateRepeatConditionFieldsAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,SaveWorkflowCommand value,CancellationToken ct)
    {
        foreach(var node in value.Graph.Nodes)
        {
            if(WorkflowIntegrationRepeatPolicy.Enabled(node) && !await PostgreSqlWorkflowIntegrationRepeat.AllowedAsync(connection,transaction,value.TenantId,node,ct))
                throw new WorkflowValidationException([new("IntegrationRepeatConnectionUnsafe",$"graph.nodes[{node.NodeKey}].configuration.{WorkflowIntegrationRepeatPolicy.Key}",
                    "Choose an active connection operation declared ReadOnly with synchronous GET delivery. Write operations cannot run again each loop attempt.")]);
            if(!WorkflowRepeatConditionPolicy.TryRead(node,out var setup) || setup?.Field is not {} field)continue;
            await using var command=new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM document_types d JOIN document_type_fields f ON f.document_type_id=d.document_type_id
                WHERE d.tenant_id=@tenant AND d.document_type_id=@type AND f.field_id=@field AND NOT f.is_retired AND NOT f.is_sensitive
                  AND f.field_type IN ('Text','MultilineText','Email','Number','Currency','Date','DateTime','Checkbox','Select')
                  AND (NOT @date OR f.field_type IN ('Date','DateTime')))
                """,connection,transaction);
            command.Parameters.AddWithValue("tenant",value.TenantId);command.Parameters.AddWithValue("type",field.DocumentTypeId);
            command.Parameters.AddWithValue("field",field.FieldId);command.Parameters.AddWithValue("date",setup.Kind=="Date");
            if(await command.ExecuteScalarAsync(ct) is not true)
                throw new WorkflowValidationException([new("RepeatConditionFieldUnavailable",$"graph.nodes[{node.NodeKey}].configuration.{WorkflowRepeatConditionPolicy.Key}.field",
                    $"Choose an available {(setup.Kind=="Date"?"date ":"")}index field in this organization for '{node.Name}'.")]);
        }
    }
}

public sealed partial class PostgreSqlWorkflowRuntimeRepository
{
    // Reserved preset inputs cannot be supplied by caller metadata.
    private static async ValueTask<(IReadOnlyDictionary<string,string?> Context,bool Available)> ReadRepeatPresetContextAsync(
        NpgsqlConnection connection,NpgsqlTransaction transaction,string tenant,Guid instance,WorkflowNodeDefinition node,
        IReadOnlyDictionary<string,string?> source,CancellationToken ct)
    {
        if(!node.Configuration.ContainsKey(WorkflowRepeatConditionPolicy.Key))return(source,true);
        if(!WorkflowRepeatConditionPolicy.TryRead(node,out var setup))return(source,false);
        var context=new Dictionary<string,string?>(source,StringComparer.OrdinalIgnoreCase) {
            [WorkflowRepeatConditionPolicy.ApprovalOutcome]=null,[WorkflowRepeatConditionPolicy.FieldValue]=null,[WorkflowRepeatConditionPolicy.IntegrationOutcome]=null,
            [WorkflowRepeatConditionPolicy.Now]=DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)
        };
        if(setup!.Kind=="IntegrationResult")
        {
            await using var command=new NpgsqlCommand("""
                SELECT j.status,j.last_error_code,(SELECT h.new_value_json->>'outcome'
                  FROM workflow_runtime_operation_history h WHERE h.tenant_id=j.tenant_id
                    AND h.workflow_instance_id=j.workflow_instance_id AND h.operation_type='BackgroundResultConfirmed'
                    AND h.new_value_json->>'jobKind'='Integration' AND h.new_value_json->>'jobId'=j.workflow_integration_job_id::text
                  ORDER BY h.changed_at DESC LIMIT 1),j.response_json::text
                FROM workflow_integration_jobs j WHERE j.tenant_id=@tenant AND j.workflow_instance_id=@instance AND j.node_id=@node
                ORDER BY j.iteration_number DESC LIMIT 1
                """,connection,transaction);
            command.Parameters.AddWithValue("tenant",tenant);command.Parameters.AddWithValue("instance",instance);
            command.Parameters.AddWithValue("node",setup.IntegrationNodeId??Guid.Empty);
            await using var reader=await command.ExecuteReaderAsync(ct);
            var found = await reader.ReadAsync(ct);
            var result = !found ? "NotStarted" : setup.Version == 3
                ? WorkflowBusinessResultPolicy.ReadSnapshot(reader.GetString(0), reader.IsDBNull(3) ? null : reader.GetString(3))
                : WorkflowIntegrationResultPolicy.Classify(reader.GetString(0), reader.IsDBNull(1)?null:reader.GetString(1),reader.IsDBNull(2)?null:reader.GetString(2));
            context[WorkflowRepeatConditionPolicy.IntegrationOutcome]=result;
            return(context,setup.Version == 3 ? result is "NotStarted" or "BusinessAccepted" or "BusinessRejected" : WorkflowIntegrationResultPolicy.CanEvaluate(result));
        }
        if(setup!.Kind=="Approval")
        {
            await using var command=new NpgsqlCommand("""
                SELECT g.outcome FROM workflow_task_groups g
                JOIN workflow_instances i ON i.tenant_id=g.tenant_id AND i.workflow_instance_id=g.workflow_instance_id
                WHERE g.tenant_id=@tenant AND g.workflow_instance_id=@instance AND g.node_id=@approval
                  AND g.node_type='Approval' AND g.iteration_number=i.current_iteration
                  AND g.status IN ('Completed','Rejected','ChangesRequested')
                ORDER BY g.completed_at DESC LIMIT 1
                """,connection,transaction);
            command.Parameters.AddWithValue("tenant",tenant);command.Parameters.AddWithValue("instance",instance);
            command.Parameters.AddWithValue("approval",setup.ApprovalNodeId??Guid.Empty);
            context[WorkflowRepeatConditionPolicy.ApprovalOutcome]=await command.ExecuteScalarAsync(ct) as string;
        }
        if(setup.Kind is "IndexField" or "Date")
        {
            if(setup.Field is not {} field)return(context,false);
            await using var command=new NpgsqlCommand("""
                SELECT m.value_json::text FROM workflow_instances i
                JOIN documents d ON d.tenant_id=i.tenant_id AND d.document_id=i.document_id AND d.document_type_id=@type
                JOIN document_types t ON t.tenant_id=d.tenant_id AND t.document_type_id=d.document_type_id
                JOIN document_type_fields f ON f.document_type_id=t.document_type_id AND f.field_id=@field
                  AND NOT f.is_retired AND NOT f.is_sensitive
                  AND f.field_type IN ('Text','MultilineText','Email','Number','Currency','Date','DateTime','Checkbox','Select')
                  AND (NOT @date OR f.field_type IN ('Date','DateTime'))
                LEFT JOIN document_metadata_values m ON m.tenant_id=d.tenant_id AND m.document_id=d.document_id AND m.field_id=f.field_id
                WHERE i.tenant_id=@tenant AND i.workflow_instance_id=@instance
                """,connection,transaction);
            command.Parameters.AddWithValue("tenant",tenant);command.Parameters.AddWithValue("instance",instance);
            command.Parameters.AddWithValue("type",field.DocumentTypeId);command.Parameters.AddWithValue("field",field.FieldId);command.Parameters.AddWithValue("date",setup.Kind=="Date");
            await using var reader=await command.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))return(context,false);
            if(!reader.IsDBNull(0))
            {
                using var json=JsonDocument.Parse(reader.GetString(0));var value=json.RootElement;
                if(value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)return(context,false);
                context[WorkflowRepeatConditionPolicy.FieldValue]=value.ValueKind==JsonValueKind.Null?null:value.ValueKind==JsonValueKind.String?value.GetString():value.ToString();
                if(setup.Kind=="Date" && context[WorkflowRepeatConditionPolicy.FieldValue] is {} date && !string.IsNullOrWhiteSpace(date)
                    && !DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out _))return(context,false);
            }
        }
        return(context,true);
    }
}
