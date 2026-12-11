using System.Reflection;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Configuration;
using Npgsql;
using static Contentverse.Modules.Workflows.Tests.WorkflowAutomaticDeadlineTests;
using static Contentverse.Modules.Workflows.Tests.WorkflowBackgroundStopTests;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowIntegrationRepeatTests
{
    static WorkflowGraphDefinition ConfigureCheck(WorkflowGraphDefinition source, bool enabled=true)
    {
        var graph=WorkflowIntegrationResultTests.ConfigureResult(Configure(source));
        return graph with {Nodes=graph.Nodes.Select(n=>n.NodeKey=="collect" ? n with {Configuration=new Dictionary<string,string>(n.Configuration) {
            ["connectionId"]="aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", ["actionKey"]="test.operation",
            [WorkflowIntegrationRepeatPolicy.Key]=enabled?"1":"99"
        }}:n).ToArray()};
    }
    [Fact]
    public void Only_explicit_owned_sequential_repeat_checks_are_allowed()
    {
        var graph=ConfigureCheck(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        Assert.Empty(WorkflowIntegrationRepeatPolicy.Validate(graph));
        Assert.NotEmpty(WorkflowIntegrationRepeatPolicy.Validate(ConfigureCheck(graph,false)));
        graph=graph with {Nodes=graph.Nodes.Select(n=>n.NodeKey=="check"? n with {Configuration=new Dictionary<string,string>()}:n).ToArray()};
        Assert.NotEmpty(WorkflowIntegrationRepeatPolicy.Validate(graph));
    }
    [Theory]
    [InlineData("POST","ReadOnly","Synchronous",false)]
    [InlineData("GET","ReadOnly","Callback",false)]
    [InlineData("GET","Unsafe","Synchronous",false)]
    [InlineData("GET","ReadOnly","Synchronous",true)]
    public void Connection_declaration_is_bounded(string method,string safety,string delivery,bool valid)
    {
        using var json=System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new {
            workflowOperations=new Dictionary<string,object> { ["test.operation"]=new {method,path="/status",repeatSafety=safety,deliveryMode=delivery} }
        }));
        var errors=WorkflowIntegrationOperationSettings.Validate(json.RootElement,IntegrationAuthenticationMode.None,false,true);
        Assert.Equal(valid,errors.Count==0);
    }
    static MethodInfo RuntimeMethod(string name)=>typeof(PostgreSqlWorkflowRuntimeRepository).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static)!;

    [Theory]
    [InlineData(true,2)]
    [InlineData(false,1)]
    public async Task Iteration_identity_is_unique_and_legacy_jobs_remain_single(bool repeated,int expected)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var graph=ConfigureCheck(f.Graph);
        var node=graph.Nodes.Single(n=>n.NodeKey=="collect");
        if(!repeated) {var config=new Dictionary<string,string>(node.Configuration);config.Remove(WorkflowIntegrationRepeatPolicy.Key);node=node with {Configuration=config};}
        await using(var schema=f.Data.CreateCommand("""
            CREATE TABLE integration_connections(connection_id uuid PRIMARY KEY,tenant_id text,status text DEFAULT 'Active',row_version bigint DEFAULT 1,
              provider_code text DEFAULT 'test',endpoint_uri text DEFAULT 'https://example.invalid',settings_json jsonb);
            CREATE TABLE insurance_connector_adapters(tenant_id text,connection_id uuid,status text,connector_subject text,contract_version text,
              conformance_suite_version text,certification_expires_at timestamptz,evidence_signature text,evidence_signing_key_id text,
              certified_connection_version bigint,certified_operations_json jsonb,financial_actions_enabled boolean,business_approval_reference text);
            ALTER TABLE workflow_integration_jobs ADD COLUMN IF NOT EXISTS connection_version bigint NOT NULL DEFAULT 1;
            INSERT INTO integration_connections(connection_id,tenant_id,settings_json)
              VALUES('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',@tenant,'{"workflowOperations":{"test.operation":{"method":"GET","repeatSafety":"ReadOnly"}}}');
            """)) {schema.Parameters.AddWithValue("tenant",f.Tenant);await schema.ExecuteNonQueryAsync();}
        var instance=(Guid)(await Scalar(f,"SELECT workflow_instance_id FROM workflow_instances"))!;
        await using(var connection=await f.Data.OpenConnectionAsync()) {
            await using var tx=await connection.BeginTransactionAsync();
            async Task Queue()=>await (ValueTask)RuntimeMethod("CreateRuntimeIntegrationJobAsync").Invoke(null,
                [connection,tx,f.Tenant,instance,node,"collector",new Dictionary<string,string?>(),CancellationToken.None])!;
            await Queue();await Queue();
            await using(var next=new NpgsqlCommand("UPDATE workflow_integration_jobs SET status='Succeeded'; UPDATE workflow_instances SET current_iteration=2",connection,tx))await next.ExecuteNonQueryAsync();
            await Queue();await Queue();
            var outcome=await (ValueTask<string?>)RuntimeMethod("ReadIntegrationGateOutcomeAsync").Invoke(null,
                [connection,tx,f.Tenant,instance,node,CancellationToken.None])!;
            Assert.Equal(repeated?null:"Succeeded",outcome);
            await tx.CommitAsync();
        }
        Assert.Equal((long)expected,await Scalar(f,"SELECT count(*) FROM workflow_integration_jobs"));
        Assert.Equal(repeated?2:0,await Scalar(f,"SELECT max(iteration_number) FROM workflow_integration_jobs"));
        if(repeated) {
            var queue=new PostgreSqlWorkflowIntegrationJobQueue(f.Data);
            var lease=Assert.Single(await queue.ClaimAsync("read-worker",1,TimeSpan.FromMinutes(1)));
            Assert.Equal(2,lease.IterationNumber);
            await queue.CompleteAsync(f.Tenant,lease.WorkflowIntegrationJobId,"read-worker",lease.Attempt,false,null,"TransientFailure",null);
            await using(var due=f.Data.CreateCommand("UPDATE workflow_integration_jobs SET available_at=now() WHERE status='RetryScheduled'"))await due.ExecuteNonQueryAsync();
            var retry=Assert.Single(await queue.ClaimAsync("read-worker",1,TimeSpan.FromMinutes(1)));
            Assert.Equal(lease.WorkflowIntegrationJobId,retry.WorkflowIntegrationJobId);Assert.Equal(2,retry.Attempt);Assert.Equal(2,retry.IterationNumber);
            await using var connection=await f.Data.OpenConnectionAsync();await using var tx=await connection.BeginTransactionAsync();
            await using(var unsafeOperation=new NpgsqlCommand("UPDATE integration_connections SET settings_json=jsonb_set(settings_json,'{workflowOperations,test.operation,method}','\"POST\"'); UPDATE workflow_instances SET current_iteration=3",connection,tx))await unsafeOperation.ExecuteNonQueryAsync();
            await Assert.ThrowsAsync<WorkflowRuntimeException>(async()=>await (ValueTask)RuntimeMethod("CreateRuntimeIntegrationJobAsync").Invoke(null,
                [connection,tx,f.Tenant,instance,node,"collector",new Dictionary<string,string?>(),CancellationToken.None])!);
            await tx.RollbackAsync();
        }
    }

    [Fact]
    public void Simulation_can_change_the_answer_on_the_next_read_only_attempt()
    {
        var graph=ConfigureCheck(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        var result=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?> {
            ["integration.collect.attempt.1.outcome"]="NotPerformed",["integration.collect.attempt.2.outcome"]="Succeeded"
        }));
        Assert.True(result.Completed,string.Join(";",result.Problems));
        Assert.Equal(2,result.Steps.Count(s=>s.NodeId==graph.Nodes.Single(n=>n.NodeKey=="collect").NodeId));
    }
}
