using Contentverse.Modules.Workflows;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRuntimeRepository
{
    public async ValueTask<string?> FindBackgroundStopNoticeAsync(string tenantId, Guid workflowInstanceId, CancellationToken cancellationToken = default)
    {
        // The work-panel endpoint already authorizes access to this document/room.
        await using var command = dataSource.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM workflow_runtime_operation_history
              WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND operation_type='RepeatBackgroundStopped')
            """);
        command.Parameters.AddWithValue("tenant", tenantId); command.Parameters.AddWithValue("instance", workflowInstanceId);
        return await command.ExecuteScalarAsync(cancellationToken) is true
            ? "Background processing was stopped by a loop safety exit or workflow cancellation. A request already sent may still finish outside Contentverse. Check the integration or signature provider and any existing generated files before taking further action. Stopped jobs will not be retried automatically or through Retry."
            : null;
    }
    private static async ValueTask StopRepeatBackgroundWorkAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        string tenant, Guid instance, Guid[] nodes, CancellationToken ct, string? reason=null, string? actor=null)
    {
        // Job locks serialize with claims, callbacks and artifact-commit fences. A
        // previously attempted operation is conservatively uncertain, even if its lease expired.
        await using var stop = new NpgsqlCommand("""
            UPDATE workflow_integration_jobs SET status='NeedsResolution',
              last_error_code=CASE WHEN attempt_count=0 AND status='Pending' THEN 'WorkflowRepeatStopped' ELSE 'WorkflowRepeatResultUnknown' END,
              last_error_message='Workflow operation stopped. Automatic retries stopped. Check the external system before any further action.',
              locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,callback_capability_hash=NULL,callback_expires_at=NULL,completed_at=now()
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes)
              AND status<>'Succeeded' AND last_error_code IS DISTINCT FROM 'WorkflowRepeatStopped'
              AND last_error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown';
            UPDATE workflow_generation_jobs SET status='NeedsResolution',
              last_error_code=CASE WHEN attempt_count=0 AND status='Pending' THEN 'WorkflowRepeatStopped' ELSE 'WorkflowRepeatResultUnknown' END,
              locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,completed_at=now()
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND node_id=ANY(@nodes)
              AND status<>'Succeeded' AND last_error_code IS DISTINCT FROM 'WorkflowRepeatStopped'
              AND last_error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown';
            UPDATE external_signature_envelopes SET status='NeedsAttention',
              error_code=CASE WHEN attempt=0 AND status='Pending' AND external_envelope_id IS NULL THEN 'WorkflowRepeatStopped' ELSE 'WorkflowRepeatResultUnknown' END,
              error_message='Workflow operation stopped. Automatic processing stopped; the provider request has not been recalled. Check the provider before any further action.',
              lease_owner=NULL,lease_id=NULL,lease_expires_at=NULL,updated_at=now()
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND workflow_node_id=ANY(@nodes)
              AND signed_version_id IS NULL AND status NOT IN ('Declined','Voided')
              AND error_code IS DISTINCT FROM 'WorkflowRepeatStopped' AND error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown';
            INSERT INTO workflow_runtime_operation_history(operation_id,tenant_id,workflow_instance_id,operation_type,previous_value_json,new_value_json,reason,changed_by)
            VALUES (@audit,@tenant,@instance,'RepeatBackgroundStopped',NULL,
              jsonb_build_object('nodeIds',to_jsonb(@nodes)),
              @reason,@actor);
            """, connection, tx);
        stop.Parameters.AddWithValue("tenant", tenant); stop.Parameters.AddWithValue("instance", instance);
        stop.Parameters.AddWithValue("nodes", nodes); stop.Parameters.AddWithValue("audit", Guid.NewGuid());
        stop.Parameters.AddWithValue("reason",reason ?? "Pending operations stopped by a loop deadline or workflow cancellation; dispatched results require internal review. No remote cancellation or resubmission was attempted.");
        stop.Parameters.AddWithValue("actor",actor ?? "workflow:repeat-timeout");
        await stop.ExecuteNonQueryAsync(ct);
    }

    private static async ValueTask StopCancelledLoopBackgroundWorkAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        string tenant, Guid instance, WorkflowGraphDefinition graph, CancellationToken ct)
    {
        var nodes = graph.Nodes.Where(WorkflowAutomaticDeadlinePolicy.Enabled)
            .SelectMany(loop => WorkflowAutomaticDeadlinePolicy.Body(graph, loop)).Distinct().ToArray();
        if (graph.Nodes.Any(n => nodes.Contains(n.NodeId) && WorkflowAutomaticDeadlinePolicy.IsBackgroundOperation(n)))
            await StopRepeatBackgroundWorkAsync(connection, tx, tenant, instance, nodes, ct);
    }

    private static async ValueTask EnsureNoUncertainBackgroundWorkAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        string tenant, Guid instance, CancellationToken ct)
    {
        await using (var installed = new NpgsqlCommand("SELECT to_regprocedure('workflow_guard_stopped_artifact()') IS NOT NULL", connection, tx))
            if (await installed.ExecuteScalarAsync(ct) is not true)
                throw new WorkflowRuntimeException("WorkflowBackgroundSafetyUnavailable", "Apply the background-operation safety migration before running automation in this loop.");
        if ((await ReadBackgroundResultsAsync(connection,tx,tenant,instance,ct)).Any(result=>result.ConfirmedOutcome is null))
            throw new WorkflowRuntimeException("WorkflowBackgroundResolutionRequired",
                "An earlier operation timed out with an unknown result. Record its confirmed result on the assigned resolution task before continuing. The stopped job will not be resubmitted.");
    }
}
