using Contentverse.Modules.Workflows;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRuntimeRepository
{
    public async ValueTask<bool> IsBackgroundResolutionTaskAsync(string tenantId,Guid instanceId,Guid nodeId,CancellationToken cancellationToken=default)
    {
        await using var query=dataSource.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM workflow_instances i
              JOIN workflow_versions v ON v.workflow_id=i.workflow_id AND v.version_number=i.workflow_version_number,
              LATERAL jsonb_array_elements(v.graph_json->'nodes') n,LATERAL jsonb_array_elements(v.graph_json->'edges') e
              WHERE i.tenant_id=@tenant AND i.workflow_instance_id=@instance AND i.status='Running'
                AND n->'configuration'->>'automaticDeadlineVersion'='1'
                AND e->>'sourceNodeId'=n->>'nodeId' AND e->>'label' IN ('TimedOut','NeedsAttention') AND e->>'targetNodeId'=@node)
            """);
        query.Parameters.AddWithValue("tenant",tenantId);query.Parameters.AddWithValue("instance",instanceId);query.Parameters.AddWithValue("node",nodeId.ToString());
        return await query.ExecuteScalarAsync(cancellationToken) is true;
    }
    private const string BackgroundResultsSql = """
        WITH jobs AS (
          SELECT 'Integration' AS kind,workflow_integration_job_id AS id,node_id FROM workflow_integration_jobs
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND last_error_code='WorkflowRepeatResultUnknown'
          UNION ALL SELECT 'Generation',workflow_generation_job_id,node_id FROM workflow_generation_jobs
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND last_error_code='WorkflowRepeatResultUnknown'
          UNION ALL SELECT 'Signature',envelope_request_id,workflow_node_id FROM external_signature_envelopes
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND error_code='WorkflowRepeatResultUnknown')
        SELECT jobs.kind,jobs.id,(SELECT h.new_value_json->>'outcome'
          FROM workflow_runtime_operation_history h WHERE h.tenant_id=@tenant AND h.workflow_instance_id=@instance
            AND h.operation_type='BackgroundResultConfirmed' AND h.new_value_json->>'jobId'=jobs.id::text
            AND h.new_value_json->>'jobKind'=jobs.kind ORDER BY h.changed_at DESC LIMIT 1),jobs.node_id,
          COALESCE((SELECT n->>'name' FROM workflow_instances i JOIN workflow_versions v
            ON v.workflow_id=i.workflow_id AND v.version_number=i.workflow_version_number,
            LATERAL jsonb_array_elements(v.graph_json->'nodes') n WHERE i.tenant_id=@tenant AND i.workflow_instance_id=@instance
            AND n->>'nodeId'=jobs.node_id::text LIMIT 1),jobs.kind)
        FROM jobs ORDER BY jobs.kind,jobs.id
        """;

    public async ValueTask<IReadOnlyList<WorkflowBackgroundResult>> ListBackgroundResultsAsync(string tenantId,Guid instanceId,CancellationToken cancellationToken=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadBackgroundResultsAsync(connection,null,tenantId,instanceId,cancellationToken);
    }

    private static async ValueTask<IReadOnlyList<WorkflowBackgroundResult>> ReadBackgroundResultsAsync(NpgsqlConnection connection,NpgsqlTransaction? tx,string tenant,Guid instance,CancellationToken ct)
    {
        await using var query=new NpgsqlCommand(BackgroundResultsSql,connection,tx);
        query.Parameters.AddWithValue("tenant",tenant);query.Parameters.AddWithValue("instance",instance);
        var result=new List<WorkflowBackgroundResult>();await using var reader=await query.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct))result.Add(new(reader.GetString(0),reader.GetGuid(1),reader.IsDBNull(2)?null:reader.GetString(2),reader.GetGuid(3),reader.GetString(4)));
        return result;
    }

    public async ValueTask ConfirmBackgroundResultAsync(ConfirmWorkflowBackgroundResult command,CancellationToken cancellationToken=default)
    {
        WorkflowBackgroundResolutionPolicy.Validate(command.JobKind,command.ConfirmedOutcome,command.Evidence);
        var actor=command.Actor;
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken);
        await using var tx=await connection.BeginTransactionAsync(cancellationToken);
        // Same instance-first lock as timeout/task completion. Confirmation never reopens a job.
        var task=await LockWorkItemAsync(connection,tx,actor.TenantId,actor.WorkItemId,cancellationToken)
            ?? throw new WorkflowNotFoundException("The resolution task was not found.");
        if(!CanAct(task,actor))throw new WorkflowTaskAccessException("Only the assigned participant can confirm this result.");
        if(task.Status!=WorkflowWorkItemStatus.Open || task.RowVersion!=actor.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The resolution task changed. Refresh before confirming.");
        var runtime=await LoadRuntimeAsync(connection,tx,actor.TenantId,task.WorkflowInstanceId,cancellationToken);
        if(runtime.Instance.Status!=WorkflowInstanceStatus.Running)
            throw new WorkflowConcurrencyException("Only a running workflow can accept a result confirmation.");
        var resolutionNode=WorkflowBackgroundResolutionPolicy.OwnsRecovery(runtime.Graph,task.NodeId);
        if(!resolutionNode)throw new WorkflowTaskAccessException("Confirm the result from this loop's assigned timeout-resolution task.");
        var result=(await ReadBackgroundResultsAsync(connection,tx,actor.TenantId,task.WorkflowInstanceId,cancellationToken))
            .SingleOrDefault(j=>j.JobKind==command.JobKind && j.JobId==command.JobId)
            ?? throw new WorkflowNotFoundException("No uncertain operation was found in this workflow.");
        if(!WorkflowBackgroundResolutionPolicy.OwnsRecovery(runtime.Graph,task.NodeId,result.NodeId))
            throw new WorkflowTaskAccessException("This operation belongs to another loop's resolution task.");
        if(result.ConfirmedOutcome is not null)throw new WorkflowConcurrencyException("This result was already confirmed. Refresh to see it.");
        await using var audit=new NpgsqlCommand("""
            INSERT INTO workflow_runtime_operation_history(operation_id,tenant_id,workflow_instance_id,work_item_id,operation_type,
              previous_value_json,new_value_json,reason,changed_by)
            VALUES(@id,@tenant,@instance,@task,'BackgroundResultConfirmed',jsonb_build_object('outcome','Unknown'),
              jsonb_build_object('jobKind',@kind,'jobId',@job::text,'outcome',@outcome,'version',1),@evidence,@actor);
            UPDATE workflow_work_items SET row_version=row_version+1 WHERE tenant_id=@tenant AND work_item_id=@task;
            """,connection,tx);
        audit.Parameters.AddWithValue("id",Guid.NewGuid());audit.Parameters.AddWithValue("tenant",actor.TenantId);
        audit.Parameters.AddWithValue("instance",task.WorkflowInstanceId);audit.Parameters.AddWithValue("task",task.WorkItemId);
        audit.Parameters.AddWithValue("kind",command.JobKind);audit.Parameters.AddWithValue("job",command.JobId);
        audit.Parameters.AddWithValue("outcome",command.ConfirmedOutcome);audit.Parameters.AddWithValue("evidence",command.Evidence.Trim());
        audit.Parameters.AddWithValue("actor",actor.ActorUserId);await audit.ExecuteNonQueryAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }
}
