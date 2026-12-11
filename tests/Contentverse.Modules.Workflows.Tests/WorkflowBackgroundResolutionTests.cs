using static Contentverse.Modules.Workflows.Tests.WorkflowAutomaticDeadlineTests;
using static Contentverse.Modules.Workflows.Tests.WorkflowBackgroundStopTests;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowBackgroundResolutionTests
{
    [Theory]
    [InlineData("Pending","Verified with provider")]
    [InlineData("Unknown","Verified with provider")]
    [InlineData("Succeeded","")]
    public void Unconfirmed_results_and_missing_evidence_are_rejected(string outcome,string evidence) =>
        Assert.Throws<WorkflowRuntimeException>(()=>WorkflowBackgroundResolutionPolicy.Validate("Integration",outcome,evidence));

    static ConfirmWorkflowBackgroundResult Command(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,WorkflowWorkItem task,Guid job,string kind="Integration",string outcome="Succeeded",string actor="reviewer") =>
        new(new(f.Tenant,task.WorkItemId,actor,WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId(actor),new HashSet<string>(),"Completed",null,task.RowVersion),kind,job,outcome,"Verified final result in provider portal; reference TEST-123.");

    [Theory]
    [InlineData("Integration","Succeeded")]
    [InlineData("Signature","NotPerformed")]
    [InlineData("Generation","Succeeded")]
    public async Task Assigned_person_confirms_result_then_completes_without_resending_old_job(string kind,string outcome)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var job=await Seed(f,kind,true);
        var graph=f.Graph;var attention=graph.Nodes.Single(n=>n.NodeKey=="attention");var end=graph.Nodes.Single(n=>n.NodeKey=="complete");
        await Save(f,graph with {Edges=graph.Edges.Append(new WorkflowEdgeDefinition(Guid.NewGuid(),attention.NodeId,end.NodeId,null,null)).ToArray()});
        await Expire(f);Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("timeout",100)).Failed);
        var task=await f.Task("reviewer");
        Assert.True(await f.Runtime.IsBackgroundResolutionTaskAsync(f.Tenant,task.WorkflowInstanceId,task.NodeId));
        Assert.False(await f.Runtime.IsBackgroundResolutionTaskAsync("other",task.WorkflowInstanceId,task.NodeId));
        await Assert.ThrowsAsync<WorkflowRuntimeException>(()=>f.Complete(task,"reviewer"));
        await Assert.ThrowsAsync<WorkflowTaskAccessException>(()=>f.Runtime.ConfirmBackgroundResultAsync(Command(f,task,job,kind,outcome,"collector")).AsTask());
        await f.Runtime.ConfirmBackgroundResultAsync(Command(f,task,job,kind,outcome));
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(()=>f.Runtime.ConfirmBackgroundResultAsync(Command(f,task,job,kind,outcome)).AsTask());
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_runtime_operation_history WHERE operation_type='BackgroundResultConfirmed'"));
        var confirmed=Assert.Single(await f.Runtime.ListBackgroundResultsAsync(f.Tenant,task.WorkflowInstanceId));
        Assert.Equal(outcome,confirmed.ConfirmedOutcome);
        await using(var tamper=f.Data.CreateCommand("UPDATE workflow_runtime_operation_history SET reason='changed' WHERE operation_type='BackgroundResultConfirmed'"))
            Assert.Equal("55000",(await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>tamper.ExecuteNonQueryAsync())).SqlState);
        Assert.Empty(await f.Runtime.ListBackgroundResultsAsync("other",task.WorkflowInstanceId));
        await f.Complete(await f.Task("reviewer"),"reviewer");
        Assert.Equal("Completed",await Scalar(f,"SELECT status FROM workflow_instances"));
        var table=kind=="Integration"?"workflow_integration_jobs":kind=="Generation"?"workflow_generation_jobs":"external_signature_envelopes";
        Assert.Equal(kind=="Signature"?"NeedsAttention":"NeedsResolution",await Scalar(f,$"SELECT status FROM {table}"));
    }
}
