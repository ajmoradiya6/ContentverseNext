using System.Text.Json;
using Contentverse.Infrastructure.PostgreSql;
using static Contentverse.Modules.Workflows.Tests.WorkflowAutomaticDeadlineTests;
using static Contentverse.Modules.Workflows.Tests.WorkflowBackgroundStopTests;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowBusinessResultTests
{
    static readonly WorkflowBusinessResultMapping Mapping = new(1,"status","approved","rejected");
    [Theory]
    [InlineData("{\"status\":\"approved\",\"secret\":\"do-not-store\"}","BusinessAccepted")]
    [InlineData("{\"status\":\"rejected\"}","BusinessRejected")]
    [InlineData("{\"status\":\"pending\"}","Unknown")]
    [InlineData("{\"status\":\"APPROVED\"}","Unknown")]
    [InlineData("{\"status\":true}","Unknown")]
    [InlineData("{\"status\":\"approved\",\"status\":\"rejected\"}","Unknown")]
    [InlineData("{}","Unknown")]
    [InlineData(null,"Unknown")]
    public void Only_explicit_unambiguous_business_answers_are_saved(string? payload,string expected)
    {
        var snapshot=WorkflowBusinessResultPolicy.Snapshot(Mapping,payload);
        Assert.Equal(expected,WorkflowBusinessResultPolicy.Map(Mapping,payload));
        Assert.DoesNotContain("secret",snapshot);Assert.DoesNotContain("do-not-store",snapshot);
        Assert.Equal(expected,WorkflowBusinessResultPolicy.ReadSnapshot("Succeeded",snapshot));
        Assert.Equal("Unknown",WorkflowBusinessResultPolicy.ReadSnapshot("NeedsResolution",snapshot));
    }

    static WorkflowGraphDefinition ConfigureBusiness(WorkflowGraphDefinition source)
    {
        var graph=WorkflowIntegrationResultTests.ConfigureResult(Configure(source));
        return graph with {Nodes=graph.Nodes.Select(n=>n.NodeKey=="collect" ? n with {Configuration=new Dictionary<string,string>(n.Configuration) {
            [WorkflowBusinessResultPolicy.Key]=JsonSerializer.Serialize(Mapping,WorkflowRepeatConditionPolicy.Json)}} : n.NodeKey=="check" ? n with {
                Configuration=new Dictionary<string,string>(n.Configuration) {
                    [WorkflowRepeatConditionPolicy.Key]=JsonSerializer.Serialize(new WorkflowRepeatConditionSetup(3,"IntegrationResult",Value:"BusinessAccepted",IntegrationNodeId:graph.Nodes.Single(x=>x.NodeKey=="collect").NodeId),WorkflowRepeatConditionPolicy.Json),
                    ["successCondition"]=WorkflowRepeatConditionPolicy.Compile(new(3,"IntegrationResult",Value:"BusinessAccepted"))
                }} : n).ToArray()};
    }

    [Fact]
    public void Validator_requires_mapping_and_rejects_ambiguous_or_unsupported_settings()
    {
        var graph=ConfigureBusiness(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        Assert.Empty(WorkflowRepeatConditionPolicy.Validate(graph));
        foreach(var mapping in new[] {Mapping with {Version=99},Mapping with {AcceptedValue="rejected"},Mapping with {Field="nested.status"}})
            Assert.False(WorkflowBusinessResultPolicy.TryRead(JsonSerializer.Serialize(mapping,WorkflowRepeatConditionPolicy.Json),out _));
        graph=graph with {Nodes=graph.Nodes.Select(n=>n.NodeKey=="collect" ? n with {Configuration=new Dictionary<string,string>()} : n).ToArray()};
        Assert.Contains(WorkflowRepeatConditionPolicy.Validate(graph),e=>e.Message.Contains("Configure business result"));
    }

    [Theory]
    [InlineData("approved","BusinessAccepted","Satisfied")]
    [InlineData("rejected","BusinessRejected","Active")]
    [InlineData("pending","Unknown","NeedsAttention")]
    public async Task Completion_persists_only_category_and_runtime_reads_it(string answer,string category,string route)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var job=await Seed(f,"Integration",true);await Save(f,ConfigureBusiness(f.Graph));
        await using(var schema=f.Data.CreateCommand("""
            CREATE TABLE integration_connections(connection_id uuid PRIMARY KEY,tenant_id text,status text DEFAULT 'Active',row_version bigint DEFAULT 1,settings_json jsonb);
            CREATE TABLE insurance_connector_adapters(tenant_id text,connection_id uuid,status text,connector_subject text,contract_version text,
              conformance_suite_version text,certification_expires_at timestamptz,evidence_signature text,evidence_signing_key_id text,
              certified_connection_version bigint,certified_operations_json jsonb,financial_actions_enabled boolean,business_approval_reference text);
            ALTER TABLE workflow_integration_jobs ADD COLUMN IF NOT EXISTS connection_version bigint NOT NULL DEFAULT 1;
            INSERT INTO integration_connections(connection_id,tenant_id,settings_json)
              SELECT connection_id,tenant_id,'{"workflowOperations":{"test.operation":{}}}'::jsonb FROM workflow_integration_jobs;
            """))await schema.ExecuteNonQueryAsync();
        var queue=new PostgreSqlWorkflowIntegrationJobQueue(f.Data);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>queue.CompleteAsync("another-tenant",job,"old-worker",1,true,"{}",null,null).AsTask());
        await queue.CompleteAsync(f.Tenant,job,"old-worker",1,true,JsonSerializer.Serialize(new {status=answer,secret="do-not-store"}),null,null);
        var stored=(string)(await Scalar(f,"SELECT response_json::text FROM workflow_integration_jobs"))!;
        Assert.DoesNotContain("secret",stored);Assert.Equal(category,WorkflowBusinessResultPolicy.ReadSnapshot("Succeeded",stored));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>queue.CompleteAsync(f.Tenant,job,"old-worker",1,true,"{}",null,null).AsTask());
        await f.Complete(await f.Task("collector"),"collector");await f.Complete(await f.Task("reviewer"),"reviewer");
        Assert.Equal(route,await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_integration_jobs"));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM audit_events WHERE metadata_json->'businessResult'->>'businessOutcome' IS NOT NULL"));
    }

    [Theory]
    [InlineData("BusinessAccepted","Yes")]
    [InlineData("Unknown","Something went wrong")]
    [InlineData("Succeeded","Something went wrong")]
    public void Simulator_does_not_confuse_execution_confirmation_with_business_answer(string answer,string expected)
    {
        var graph=ConfigureBusiness(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        var result=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?> { ["repeat.check.integrationOutcome"]=answer }));
        Assert.Contains(result.Steps,s=>s.NodeId==graph.Nodes.Single(n=>n.NodeKey=="check").NodeId && s.Detail.Contains(expected));
    }
}
