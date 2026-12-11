using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Infrastructure.PostgreSql;
using NpgsqlTypes;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowAutomaticDeadlineTests
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web) { Converters={new JsonStringEnumConverter()} };
    internal static WorkflowGraphDefinition Configure(WorkflowGraphDefinition graph,bool automatic=true) => graph with {
        Requirements=null,
        Nodes=graph.Nodes.Select(n=>n.NodeType==WorkflowNodeType.RepeatUntil ? n with {Configuration=new Dictionary<string,string>(n.Configuration) {
            [WorkflowAutomaticDeadlinePolicy.Key]=automatic?"1":"",["delayBetweenIterations"]="P1D"
        }} : n.NodeKey=="attention" ? n with {NodeType=WorkflowNodeType.HumanTask,Configuration=new Dictionary<string,string> {
            ["assignmentMode"]="Users",["participantUserIds"]="22222222-2222-2222-2222-222222222222"
        }} : n).ToArray()
    };
    internal static async Task Save(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,WorkflowGraphDefinition graph) {
        f.Graph=graph;
        await using var c=f.Data.CreateCommand("UPDATE workflow_versions SET graph_json=@graph");
        c.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,Json);await c.ExecuteNonQueryAsync();
    }
    internal static async Task Expire(WorkflowRequirementRuntimePostgreSqlTests.Fixture f) {
        await using var c=f.Data.CreateCommand("UPDATE workflow_repeat_states SET deadline_at=now()-interval '1 minute' WHERE status='Active'");await c.ExecuteNonQueryAsync();
    }
    internal static async Task<object?> Scalar(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,string sql) {
        await using var c=f.Data.CreateCommand(sql);return await c.ExecuteScalarAsync();
    }

    [Fact]
    public void New_policy_rejects_shared_exit_steps_and_unsupported_background_work_but_preserves_legacy()
    {
        var legacy=WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(legacy));
        var graph=Configure(legacy);Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(graph));
        var collect=graph.Nodes.Single(n=>n.NodeKey=="collect");
        Assert.NotEmpty(WorkflowAutomaticDeadlinePolicy.Validate(graph with {Nodes=graph.Nodes.Select(n=>n.NodeId==collect.NodeId?n with {NodeType=WorkflowNodeType.OcrClassificationExtraction}:n).ToArray()}));
        var loop=graph.Nodes.Single(n=>n.NodeType==WorkflowNodeType.RepeatUntil);
        Assert.NotEmpty(WorkflowAutomaticDeadlinePolicy.Validate(graph with {Edges=graph.Edges.Select(e=>e.SourceNodeId==loop.NodeId&&e.Label=="TimedOut"?e with {TargetNodeId=collect.NodeId}:e).ToArray()}));
    }

    [Fact]
    public async Task Deadline_interrupts_waiting_task_once_and_routes_to_configured_resolution_person()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Save(f,Configure(f.Graph));await f.Start();var old=await f.Task("collector");
        await using(var reminder=f.Data.CreateCommand("""
            INSERT INTO workflow_task_sla_actions(sla_action_id,tenant_id,workflow_instance_id,task_group_id,node_id,node_name,action_type,due_at)
            SELECT gen_random_uuid(),tenant_id,workflow_instance_id,task_group_id,node_id,node_name,'Reminder',now()+interval '1 day'
            FROM workflow_task_groups WHERE status='Active';
            INSERT INTO workflow_notification_outbox(notification_id,tenant_id,workflow_instance_id,node_id,template_key)
            SELECT gen_random_uuid(),tenant_id,workflow_instance_id,node_id,'timeout-test' FROM workflow_task_groups WHERE status='Active';
            """))await reminder.ExecuteNonQueryAsync();
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_scheduled_actions WHERE action_type='RepeatDelay'"));
        await Expire(f);
        var result=await f.Runtime.ProcessDueActionsAsync("deadline-test",100);
        Assert.Equal(0,result.Failed);
        Assert.Equal("TimedOut",await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        Assert.Equal("Cancelled",await Scalar(f,"SELECT status FROM workflow_task_sla_actions"));
        Assert.Equal("DeadLettered",await Scalar(f,"SELECT status FROM workflow_notification_outbox WHERE template_key='timeout-test'"));
        var resolution=await f.Task("reviewer");Assert.Equal("attention",resolution.NodeName);
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(()=>f.Complete(old,"collector"));
        await new PostgreSqlWorkflowRuntimeRepository(f.Data).ProcessDueActionsAsync("restarted-worker",100);
        Assert.Equal(resolution.WorkItemId,(await f.Task("reviewer")).WorkItemId);
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_repeat_iteration_history WHERE outcome='TimedOut'"));
    }

    [Fact]
    public async Task Legacy_running_loop_is_not_changed_by_new_worker()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await f.Start();var old=await f.Task("collector");await Expire(f);
        await f.Runtime.ProcessDueActionsAsync("new-worker",100);
        Assert.Equal("Active",await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        Assert.Equal(old.WorkItemId,(await f.Task("collector")).WorkItemId);
    }

    [Fact]
    public async Task Timeout_closes_repeat_delay_and_queued_task_reminders_without_starting_another_attempt()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Save(f,Configure(f.Graph));await f.Start();await f.Complete(await f.Task("collector"),"collector");await f.Complete(await f.Task("reviewer"),"reviewer");
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_scheduled_actions WHERE action_type='RepeatDelay' AND status='Pending'"));
        await Expire(f);Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("deadline-test",100)).Failed);
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_scheduled_actions WHERE action_type='RepeatDelay' AND status IN ('Pending','Processing','Failed')"));
        Assert.Empty(await f.Runtime.ListMyTasksAsync(f.Tenant,"collector",WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId("collector"),new HashSet<string>()));
        Assert.Equal("attention",(await f.Task("reviewer")).NodeName);
    }

    [Fact]
    public async Task Concurrent_workers_create_only_one_timeout_transition()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Save(f,Configure(f.Graph));await f.Start();await Expire(f);
        await Task.WhenAll(f.Runtime.ProcessDueActionsAsync("worker-a",100).AsTask(),f.Runtime.ProcessDueActionsAsync("worker-b",100).AsTask());
        Assert.Equal("TimedOut",await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_repeat_iteration_history WHERE outcome='TimedOut'"));
        Assert.Equal("attention",(await f.Task("reviewer")).NodeName);
    }

    [Fact]
    public async Task Unrelated_parallel_branch_keeps_its_open_task_when_loop_expires()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        var graph=Configure(f.Graph);var start=graph.Nodes.Single(n=>n.NodeType==WorkflowNodeType.Start);var loop=graph.Nodes.Single(n=>n.NodeType==WorkflowNodeType.RepeatUntil);
        var split=new WorkflowNodeDefinition(Guid.NewGuid(),"split","Parallel work",WorkflowNodeType.ParallelSplit,0,0,new Dictionary<string,string>());
        var other=graph.Nodes.Single(n=>n.NodeKey=="collect") with {NodeId=Guid.NewGuid(),NodeKey="unrelated",Name="Unrelated work"};
        graph=graph with {Nodes=graph.Nodes.Concat([split,other]).ToArray(),Edges=graph.Edges.Where(e=>e.SourceNodeId!=start.NodeId).Concat([
            new WorkflowEdgeDefinition(Guid.NewGuid(),start.NodeId,split.NodeId,null,null),new(Guid.NewGuid(),split.NodeId,loop.NodeId,null,null),new(Guid.NewGuid(),split.NodeId,other.NodeId,null,null)]).ToArray()};
        Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(graph));await Save(f,graph);await f.Start();await Expire(f);
        Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("timeout-worker",100)).Failed);
        var remaining=await f.Task("collector");Assert.Equal(other.NodeId,remaining.NodeId);
        Assert.Equal("attention",(await f.Task("reviewer")).NodeName);
    }

    [Fact]
    public async Task Cancellation_wins_and_deadline_does_not_restart_cancelled_instance()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Save(f,Configure(f.Graph));var instance=await f.Start();await Expire(f);
        var version=(long)(await Scalar(f,"SELECT row_version FROM workflow_instances"))!;
        await f.Runtime.CancelInstanceAsync(new(f.Tenant,instance.WorkflowInstanceId,version,"admin","Cancel test"));
        await f.Runtime.ProcessDueActionsAsync("timeout-worker",100);
        Assert.Equal("Cancelled",await Scalar(f,"SELECT status FROM workflow_instances"));
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_repeat_iteration_history WHERE outcome='TimedOut'"));
    }

    [Fact]
    public void Simulator_can_expire_while_waiting_without_completing_the_task()
    {
        var graph=WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();
        graph=graph with {Nodes=graph.Nodes.Select(n=>n.NodeType==WorkflowNodeType.RepeatUntil?n with {Configuration=new Dictionary<string,string>(n.Configuration){{WorkflowAutomaticDeadlinePolicy.Key,"1"}}}:n).ToArray()};
        var result=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?>{{"repeat.check.timeoutWhileWaiting","true"}}));
        Assert.True(result.Completed,string.Join(";",result.Problems));
        Assert.Contains(result.Steps,s=>s.Detail.Contains("Waiting work closed"));
        Assert.DoesNotContain(result.Steps,s=>s.NodeName=="review");
    }

    [Fact]
    public async Task Failed_cleanup_rolls_back_and_existing_admin_retry_recovers_the_overdue_deadline()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Save(f,Configure(f.Graph));var instance=await f.Start();var task=await f.Task("collector");await Expire(f);
        await using(var fault=f.Data.CreateCommand("""
            CREATE FUNCTION fail_timeout_cleanup() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
              IF NEW.status='Cancelled' THEN RAISE EXCEPTION 'Isolated transient test failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER fail_timeout_cleanup BEFORE UPDATE ON workflow_work_items FOR EACH ROW EXECUTE FUNCTION fail_timeout_cleanup();
            """))await fault.ExecuteNonQueryAsync();
        Assert.Equal(1,(await f.Runtime.ProcessDueActionsAsync("timeout-worker",100)).Failed);
        Assert.Equal("Failed",await Scalar(f,"SELECT status FROM workflow_instances"));
        Assert.Equal("Active",await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_repeat_iteration_history WHERE outcome='TimedOut'"));
        await using(var repair=f.Data.CreateCommand("DROP TRIGGER fail_timeout_cleanup ON workflow_work_items"))await repair.ExecuteNonQueryAsync();
        var version=(long)(await Scalar(f,"SELECT row_version FROM workflow_instances"))!;
        await f.Runtime.RetryInstanceAsync(new(f.Tenant,instance.WorkflowInstanceId,version,"admin","Transient fault resolved"));
        Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("recovered-worker",100)).Failed);
        Assert.Equal("TimedOut",await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(()=>f.Complete(task,"collector"));
    }
}
