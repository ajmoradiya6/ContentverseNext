using Contentverse.Modules.Workflows;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRuntimeRepository
{
    private static async ValueTask CloseEscapedAutomaticDeadlineAsync(NpgsqlConnection connection,NpgsqlTransaction tx,string tenant,Guid instance,
        WorkflowGraphDefinition graph,Guid source,Guid target,string actor,CancellationToken ct)
    {
        foreach(var loop in graph.Nodes.Where(WorkflowAutomaticDeadlinePolicy.Enabled)) {
            var body=WorkflowAutomaticDeadlinePolicy.Body(graph,loop);
            if(!body.Contains(source) || body.Contains(target) || target==loop.NodeId)continue;
            await using var close=new NpgsqlCommand("""
                WITH closed AS (
                  UPDATE workflow_repeat_states SET status='Cancelled',completed_at=now(),updated_at=now(),row_version=row_version+1
                  WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=@node AND status='Active'
                  RETURNING repeat_state_id,current_iteration)
                INSERT INTO workflow_repeat_iteration_history(repeat_iteration_id,tenant_id,repeat_state_id,workflow_instance_id,node_id,iteration_number,outcome,condition_description,actor_user_id)
                SELECT @id,@tenant,repeat_state_id,@instance,@node,current_iteration,'Cancelled','Repeat path left through a configured recovery exit',@actor FROM closed
                """,connection,tx);
            close.Parameters.AddWithValue("tenant",tenant);close.Parameters.AddWithValue("instance",instance);close.Parameters.AddWithValue("node",loop.NodeId);
            close.Parameters.AddWithValue("id",Guid.NewGuid());close.Parameters.AddWithValue("actor",actor);await close.ExecuteNonQueryAsync(ct);
        }
    }
    // Existing indexed repeat state is the durable timer. No second queue or engine is needed.
    private async ValueTask<WorkflowRuntimeProcessingResult> ProcessAutomaticDeadlinesAsync(string worker,int take,CancellationToken ct)
    {
        var candidates = new List<(string Tenant,Guid Instance,Guid Node)>();
        await using(var connection=await dataSource.OpenConnectionAsync(ct)) {
            await using(var installed=new NpgsqlCommand("SELECT to_regclass('workflow_repeat_states') IS NOT NULL",connection))
                if(await installed.ExecuteScalarAsync(ct) is not true) return new(0,0,0);
            await using var find=new NpgsqlCommand("""
                SELECT r.tenant_id,r.workflow_instance_id,r.node_id FROM workflow_repeat_states r
                JOIN workflow_instances i ON i.tenant_id=r.tenant_id AND i.workflow_instance_id=r.workflow_instance_id
                JOIN workflow_versions v ON v.workflow_id=i.workflow_id AND v.version_number=i.workflow_version_number
                WHERE r.status='Active' AND r.deadline_at<=now() AND i.status='Running'
                  AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.graph_json->'nodes') n
                    WHERE n->>'nodeId'=r.node_id::text AND n->'configuration'->>'automaticDeadlineVersion'='1')
                ORDER BY r.deadline_at,r.repeat_state_id LIMIT @take
                """,connection);
            find.Parameters.AddWithValue("take",take);
            await using var reader=await find.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))candidates.Add((reader.GetString(0),reader.GetGuid(1),reader.GetGuid(2)));
        }
        var completed=0;var failed=0;
        foreach(var item in candidates) {
            try {
                await using var connection=await dataSource.OpenConnectionAsync(ct);
                await using var tx=await connection.BeginTransactionAsync(ct);
                // Serialize routing with ordinary task completion and cancellation. Skip busy instances.
                await using(var gate=new NpgsqlCommand("SELECT 1 FROM workflow_instances WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND status='Running' FOR UPDATE SKIP LOCKED",connection,tx)) {
                    gate.Parameters.AddWithValue("tenant",item.Tenant);gate.Parameters.AddWithValue("instance",item.Instance);
                    if(await gate.ExecuteScalarAsync(ct) is null)continue;
                }
                var runtime=await LoadRuntimeAsync(connection,tx,item.Tenant,item.Instance,ct);
                var loop=runtime.Graph.Nodes.Single(n=>n.NodeId==item.Node);
                if(!WorkflowAutomaticDeadlinePolicy.Enabled(loop))continue;
                await using(var due=new NpgsqlCommand("SELECT 1 FROM workflow_repeat_states WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=@node AND status='Active' AND deadline_at<=now() FOR UPDATE",connection,tx)) {
                    due.Parameters.AddWithValue("tenant",item.Tenant);due.Parameters.AddWithValue("instance",item.Instance);due.Parameters.AddWithValue("node",item.Node);
                    if(await due.ExecuteScalarAsync(ct) is null)continue;
                }
                var errors=WorkflowAutomaticDeadlinePolicy.Validate(runtime.Graph);
                if(errors.Count>0)throw new WorkflowRuntimeException("WorkflowAutomaticDeadlineInvalid",errors[0].Message);
                var result=await EvaluateRepeatUntilAsync(connection,tx,item.Tenant,item.Instance,loop,new Dictionary<string,string?>(),$"worker:{worker}",ct);
                if(result!="TimedOut")throw new WorkflowRuntimeException("WorkflowAutomaticDeadlineChanged","The loop deadline changed while processing it.");
                await CloseTimedOutRepeatWorkAsync(connection,tx,item.Tenant,item.Instance,runtime.Graph,loop,ct);
                await AdvanceAsync(connection,tx,item.Tenant,item.Instance,runtime.Graph,loop,"TimedOut",$"worker:{worker}",ct);
                await tx.CommitAsync(ct);completed++;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
            catch(PostgresException e) when(e.SqlState is "40P01" or "40001") { failed++; } // Retry transient races on the next poll.
            catch(Exception) {
                // All cancellation and routing roll back together. Surface failure for existing admin Retry.
                failed++;
                await using var failure=dataSource.CreateCommand("""
                    UPDATE workflow_instances i SET status='Failed',failure_code='WorkflowAutomaticDeadlineFailed',
                      failure_message='The loop deadline could not be processed safely. Review the timeout route, then retry this workflow.',
                      updated_at=now(),row_version=row_version+1
                    WHERE i.tenant_id=@tenant AND i.workflow_instance_id=@instance AND i.status='Running'
                      AND EXISTS(SELECT 1 FROM workflow_repeat_states r WHERE r.tenant_id=i.tenant_id
                        AND r.workflow_instance_id=i.workflow_instance_id AND r.node_id=@node AND r.status='Active' AND r.deadline_at<=now())
                    """);
                failure.Parameters.AddWithValue("tenant",item.Tenant);failure.Parameters.AddWithValue("instance",item.Instance);failure.Parameters.AddWithValue("node",item.Node);
                await failure.ExecuteNonQueryAsync(ct);
            }
        }
        return new(candidates.Count,completed,failed);
    }

    private static async ValueTask CloseTimedOutRepeatWorkAsync(NpgsqlConnection connection,NpgsqlTransaction tx,string tenant,Guid instance,
        WorkflowGraphDefinition graph,WorkflowNodeDefinition loop,CancellationToken ct)
    {
        var body=WorkflowAutomaticDeadlinePolicy.Body(graph,loop);body.Add(loop.NodeId);
        if (graph.Nodes.Any(n => body.Contains(n.NodeId) && WorkflowAutomaticDeadlinePolicy.IsBackgroundOperation(n)))
            await StopRepeatBackgroundWorkAsync(connection, tx, tenant, instance, body.ToArray(), ct);
        // All identifiers come from the pinned graph. No unrelated branch or historical completion is changed.
        await using var close=new NpgsqlCommand("""
            UPDATE workflow_work_items SET status='Cancelled',completed_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes) AND status IN ('Waiting','Open');
            UPDATE workflow_task_groups SET status='Cancelled',completed_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes) AND status='Active';
            UPDATE workflow_scheduled_actions SET status='Completed',completed_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,last_error='Closed: overall loop deadline reached.'
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes) AND status IN ('Pending','Processing','Failed');
            UPDATE workflow_task_sla_actions SET status='Cancelled',completed_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes) AND status IN ('Pending','Processing','Failed');
            UPDATE workflow_external_requests SET state='Revoked',revoked_at=now(),revoked_by='workflow:repeat-timeout',
                next_reminder_at=NULL,protected_capability='',updated_at=now(),row_version=row_version+1
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes)
              AND state NOT IN ('Completed','Expired','Revoked','DeliveryFailed','NoResponse','NeedsResolution');
            UPDATE email_notification_jobs j SET status='DeadLettered',last_error_code='WorkflowRepeatTimedOut',
                last_error_message='Pending delivery stopped because its loop timed out.',locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
            WHERE j.tenant_id=@tenant AND j.status IN ('Queued','RetryScheduled') AND (
                EXISTS(SELECT 1 FROM workflow_notification_outbox n WHERE n.tenant_id=@tenant AND n.workflow_instance_id=@instance
                    AND n.node_id=ANY(@nodes) AND n.email_notification_id=j.notification_id)
                OR EXISTS(SELECT 1 FROM workflow_communication_deliveries d JOIN workflow_external_requests r
                    ON r.tenant_id=d.tenant_id AND r.external_request_id=d.external_request_id
                    WHERE d.tenant_id=@tenant AND r.workflow_instance_id=@instance AND r.node_id=ANY(@nodes)
                      AND d.provider_key='contentverse-email' AND d.provider_message_id=j.notification_id::text));
            UPDATE workflow_notification_outbox SET status='DeadLettered',last_error='Closed: overall loop deadline reached.',
                locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes) AND status IN ('Pending','Processing','Queued','Failed');
            UPDATE workflow_sms_notification_jobs j SET status='DeadLettered',last_error_code='WorkflowRepeatTimedOut',
                last_error_message='Pending delivery stopped because its loop timed out.',locked_by=NULL,locked_at=NULL
            WHERE j.tenant_id=@tenant AND j.status IN ('Queued','RetryScheduled')
              AND EXISTS(SELECT 1 FROM workflow_communication_deliveries d JOIN workflow_external_requests r
                ON r.tenant_id=d.tenant_id AND r.external_request_id=d.external_request_id
                WHERE d.tenant_id=@tenant AND r.workflow_instance_id=@instance AND r.node_id=ANY(@nodes)
                  AND d.provider_key='contentverse-sms' AND d.provider_message_id=j.notification_id::text);
            UPDATE workflow_communication_deliveries d SET state='Suppressed',last_error_code='WorkflowRepeatTimedOut',updated_at=now()
            WHERE d.tenant_id=@tenant AND d.workflow_instance_id=@instance AND d.state IN ('Queued','Sending','Failed')
              AND EXISTS(SELECT 1 FROM workflow_external_requests r WHERE r.tenant_id=d.tenant_id
                AND r.external_request_id=d.external_request_id AND r.node_id=ANY(@nodes));
            """,connection,tx);
        close.Parameters.AddWithValue("tenant",tenant);close.Parameters.AddWithValue("instance",instance);close.Parameters.AddWithValue("nodes",body.ToArray());
        await close.ExecuteNonQueryAsync(ct);
        if(graph.Nodes.Any(n=>body.Contains(n.NodeId) && n.NodeType==WorkflowNodeType.ParallelJoin)) {
            await using var joins=new NpgsqlCommand("UPDATE workflow_parallel_joins SET status='Cancelled' WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes) AND status='Waiting'",connection,tx);
            joins.Parameters.AddWithValue("tenant",tenant);joins.Parameters.AddWithValue("instance",instance);joins.Parameters.AddWithValue("nodes",body.ToArray());await joins.ExecuteNonQueryAsync(ct);
        }
    }
}
