using System.Text.Json;
using static Contentverse.Modules.Workflows.Tests.WorkflowAutomaticDeadlineTests;
using static Contentverse.Modules.Workflows.Tests.WorkflowBackgroundStopTests;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowIntegrationResultTests
{
    internal static WorkflowGraphDefinition ConfigureResult(WorkflowGraphDefinition graph,string desired="Succeeded")
    {
        var operation=graph.Nodes.Single(n=>n.NodeKey=="collect");
        var setup=new WorkflowRepeatConditionSetup(2,"IntegrationResult",Value:desired,IntegrationNodeId:operation.NodeId);
        return graph with {Requirements=null,Nodes=graph.Nodes.Select(n=>n.NodeKey=="collect"?n with {NodeType=WorkflowNodeType.IntegrationAction}:
            n.NodeType==WorkflowNodeType.RepeatUntil?n with {Configuration=new Dictionary<string,string>(n.Configuration) {
                [WorkflowAutomaticDeadlinePolicy.Key]="1",[WorkflowRepeatConditionPolicy.Key]=JsonSerializer.Serialize(setup,WorkflowRepeatConditionPolicy.Json),
                ["successCondition"]=WorkflowRepeatConditionPolicy.Compile(setup)
            }}:n).ToArray()};
    }

    [Theory]
    [InlineData(null,null,null,"NotStarted")]
    [InlineData("Succeeded",null,null,"Succeeded")]
    [InlineData("RetryScheduled",null,null,"Pending")]
    [InlineData("AwaitingCallback",null,null,"Pending")]
    [InlineData("NeedsResolution",null,null,"Unknown")]
    [InlineData("DeadLettered",null,null,"Unknown")]
    [InlineData("NeedsResolution","WorkflowRepeatResultUnknown","NotPerformed","NotPerformed")]
    [InlineData("NeedsResolution","WorkflowRepeatResultUnknown","Succeeded","Succeeded")]
    [InlineData("NeedsResolution","WorkflowRepeatResultUnknown",null,"Unknown")]
    public void Classification_never_treats_delivery_failure_as_business_rejection(string? status,string? code,string? confirmation,string expected) =>
        Assert.Equal(expected,WorkflowIntegrationResultPolicy.Classify(status,code,confirmation));

    [Fact]
    public void Version_two_preset_validates_reference_and_preserves_version_one()
    {
        var graph=ConfigureResult(Configure(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph()));
        Assert.Empty(WorkflowRepeatConditionPolicy.Validate(graph));
        var check=graph.Nodes.Single(n=>n.NodeKey=="check");
        Assert.True(WorkflowRepeatConditionPolicy.TryRead(check,out var setup));Assert.Equal(2,setup!.Version);
        graph=graph with {Nodes=graph.Nodes.Where(n=>n.NodeKey!="collect").ToArray()};
        Assert.Contains(WorkflowRepeatConditionPolicy.Validate(graph),e=>e.Path.EndsWith(".integrationNodeId"));
    }

    [Theory]
    [InlineData("Succeeded","Satisfied")]
    [InlineData("Pending","NeedsAttention")]
    [InlineData("RetryScheduled","NeedsAttention")]
    [InlineData("NeedsResolution","NeedsAttention")]
    public async Task Runtime_routes_persisted_job_without_resending(string status,string expected)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);await Seed(f,"Integration",false);
        await using(var set=f.Data.CreateCommand("UPDATE workflow_integration_jobs SET status=@status,attempt_count=CASE WHEN @status='Pending' THEN 0 ELSE 1 END")) {
            set.Parameters.AddWithValue("status",status);await set.ExecuteNonQueryAsync();
        }
        await Save(f,ConfigureResult(f.Graph));
        await f.Complete(await f.Task("collector"),"collector");await f.Complete(await f.Task("reviewer"),"reviewer");
        Assert.Equal(expected,await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        if(expected=="NeedsAttention") {
            Assert.Equal("attention",(await f.Task("reviewer")).NodeName);
            Assert.Equal(status=="Pending"?"WorkflowRepeatStopped":"WorkflowRepeatResultUnknown",await Scalar(f,"SELECT last_error_code FROM workflow_integration_jobs"));
        }
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_integration_jobs"));
    }

    [Fact]
    public async Task Reserved_result_cannot_be_spoofed_and_missing_job_is_not_success()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);
        var graph=ConfigureResult(f.Graph);
        var method=typeof(Contentverse.Infrastructure.PostgreSql.PostgreSqlWorkflowRuntimeRepository)
            .GetMethod("ReadRepeatPresetContextAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        await using var connection=await f.Data.OpenConnectionAsync();await using var transaction=await connection.BeginTransactionAsync();
        var instance=(Guid)(await Scalar(f,"SELECT workflow_instance_id FROM workflow_instances"))!;
        var source=new Dictionary<string,string?> { [WorkflowRepeatConditionPolicy.IntegrationOutcome]="Succeeded" };
        var result=await (ValueTask<(IReadOnlyDictionary<string,string?> Context,bool Available)>)method.Invoke(null,
            [connection,transaction,f.Tenant,instance,graph.Nodes.Single(n=>n.NodeKey=="check"),source,CancellationToken.None])!;
        Assert.True(result.Available);Assert.Equal("NotStarted",result.Context[WorkflowRepeatConditionPolicy.IntegrationOutcome]);
        Assert.Equal("Succeeded",source[WorkflowRepeatConditionPolicy.IntegrationOutcome]);
    }

    [Theory]
    [InlineData("Succeeded","Yes")]
    [InlineData("Pending","Something went wrong")]
    [InlineData("Unknown","Something went wrong")]
    public void Simulation_uses_named_final_outcomes_and_safe_attention_path(string result,string detail)
    {
        var graph=ConfigureResult(Configure(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph()));
        var attention=graph.Nodes.Single(n=>n.NodeKey=="attention");var end=graph.Nodes.Single(n=>n.NodeKey=="complete");
        graph=graph with {Edges=graph.Edges.Append(new WorkflowEdgeDefinition(Guid.NewGuid(),attention.NodeId,end.NodeId,null,null)).ToArray()};
        var simulated=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?> { ["repeat.check.integrationOutcome"]=result }));
        Assert.True(simulated.Completed,string.Join(";",simulated.Problems));
        Assert.Contains(simulated.Steps,s=>s.NodeId==graph.Nodes.Single(n=>n.NodeKey=="check").NodeId && s.Detail.Contains(detail));
    }
}
