using System.Text.Json;
using System.Text.Json.Serialization;
using NpgsqlTypes;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowRepeatConditionSetupTests
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    static WorkflowGraphDefinition WithPreset(WorkflowGraphDefinition graph, WorkflowRepeatConditionSetup setup) => graph with {
        Requirements = setup.Kind == "Requirements" ? graph.Requirements : null,
        Nodes = graph.Nodes.Select(n => n.NodeType != WorkflowNodeType.RepeatUntil ? n : n with { Configuration = new Dictionary<string,string>(n.Configuration) {
            [WorkflowRepeatConditionPolicy.Key] = JsonSerializer.Serialize(setup,Json), ["successCondition"] = WorkflowRepeatConditionPolicy.Compile(setup)
        }}).ToArray()
    };

    [Fact]
    public void Preset_is_versioned_normal_graph_configuration_and_legacy_graph_is_unchanged()
    {
        var legacy=WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();
        Assert.Empty(WorkflowRepeatConditionPolicy.Validate(legacy));
        var graph=WithPreset(legacy,new(1,"Requirements"));
        Assert.Empty(WorkflowRepeatConditionPolicy.Validate(graph));
        var copy=JsonSerializer.Deserialize<WorkflowGraphDefinition>(JsonSerializer.Serialize(graph,Json),Json)!;
        Assert.Empty(WorkflowRepeatConditionPolicy.Validate(copy));
        Assert.DoesNotContain(legacy.Nodes,n=>n.Configuration.ContainsKey(WorkflowRepeatConditionPolicy.Key));
        Assert.Equal(legacy.Nodes.Count,copy.Nodes.Count);
    }

    [Theory]
    [InlineData(2,"Requirements")]
    [InlineData(1,"Script")]
    [InlineData(1,"Approval")]
    [InlineData(1,"IndexField")]
    public void Unsupported_or_incomplete_presets_have_setting_diagnostics(int version,string kind)
    {
        var errors=WorkflowRepeatConditionPolicy.Validate(WithPreset(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph(),new(version,kind)));
        Assert.NotEmpty(errors);
        Assert.All(errors,e=>Assert.Contains(WorkflowRepeatConditionPolicy.Key,e.Path));
    }

    [Fact]
    public void Changing_compiled_condition_without_reapplying_preset_is_rejected()
    {
        var graph=WithPreset(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph(),new(1,"Requirements"));
        var node=graph.Nodes.Single(n=>n.NodeType==WorkflowNodeType.RepeatUntil);
        ((Dictionary<string,string>)node.Configuration)["successCondition"]="{}";
        Assert.NotEmpty(WorkflowRepeatConditionPolicy.Validate(graph));
    }

    [Theory]
    [InlineData("Satisfied","Yes — continue")]
    [InlineData("Repeat","Maximum attempts reached")]
    [InlineData("LimitReached","Maximum attempts reached")]
    [InlineData("TimedOut","Time ran out")]
    [InlineData("NeedsAttention","Something went wrong")]
    public void Every_route_can_be_previewed_and_no_remains_bounded(string route,string label)
    {
        var graph=WithPreset(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph(),new(1,"Requirements"));
        var result=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?> { ["repeat.check.outcome"]=route }));
        Assert.True(result.Completed,string.Join(";",result.Problems));
        Assert.Contains(result.Steps,s=>s.Detail.StartsWith(label));
        if(route=="Repeat")Assert.Equal(3,result.Steps.Count(s=>s.NodeName=="collect"));
    }

    [Theory]
    [InlineData("IndexField","NotEquals",null,false)]
    [InlineData("IndexField","NotEquals","other",true)]
    [InlineData("IndexField","IsEmpty",null,true)]
    [InlineData("Date","OnOrBeforeNow","2026-01-01T00:00:00Z",true)]
    [InlineData("Date","AfterNow","2026-01-01T00:00:00Z",false)]
    public void Governed_comparisons_do_not_treat_missing_values_as_completed(string kind,string op,string? value,bool yes)
    {
        var condition=WorkflowRepeatConditionPolicy.Compile(new(1,kind,Field:new(Guid.NewGuid(),Guid.NewGuid()),Operator:op,Value:"accepted"));
        Assert.Equal(yes,WorkflowDecisionEvaluator.Evaluate(condition,new Dictionary<string,string?> {
            [WorkflowRepeatConditionPolicy.FieldValue]=value,[WorkflowRepeatConditionPolicy.Now]="2026-09-09T00:00:00Z"
        }));
    }

    [Theory]
    [InlineData("valid","Satisfied")]
    [InlineData("other-type","NeedsAttention")]
    [InlineData("other-tenant","NeedsAttention")]
    [InlineData("retired","NeedsAttention")]
    [InlineData("sensitive","NeedsAttention")]
    [InlineData("missing-value","Repeat")]
    public async Task Runtime_uses_stable_tenant_scoped_fields_and_safe_failure_route(string scenario,string expected)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        var field=Guid.NewGuid();
        var graph=WithPreset(f.Graph,new(1,"IndexField",Field:new(scenario=="other-type"?Guid.NewGuid():f.Type,field),Operator:"Equals",Value:"accepted"));
        await using(var seed=f.Data.CreateCommand("""
            ALTER TABLE document_type_fields ADD COLUMN is_sensitive boolean DEFAULT false;
            INSERT INTO document_type_fields(document_type_id,field_id,field_key,is_retired,is_sensitive) VALUES(@type,@field,'status',@retired,@sensitive);
            INSERT INTO document_metadata_values(tenant_id,document_id,field_id,field_key,value_json) VALUES(@tenant,@document,@field,'status',@value);
            UPDATE workflow_versions SET graph_json=@graph;
            """)) {
            seed.Parameters.AddWithValue("type",f.Type);seed.Parameters.AddWithValue("field",field);
            seed.Parameters.AddWithValue("retired",scenario=="retired");seed.Parameters.AddWithValue("sensitive",scenario=="sensitive");
            seed.Parameters.AddWithValue("tenant",f.Tenant);seed.Parameters.AddWithValue("document",f.Document);
            seed.Parameters.Add("value",NpgsqlDbType.Jsonb).Value=scenario=="missing-value"?"null":"\"accepted\"";
            seed.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,Json);
            await seed.ExecuteNonQueryAsync();
        }
        if(scenario=="other-tenant") { await using var move=f.Data.CreateCommand("UPDATE document_types SET tenant_id='other'");await move.ExecuteNonQueryAsync(); }
        await f.Start();
        await using var outcome=f.Data.CreateCommand("SELECT outcome FROM workflow_repeat_iteration_history ORDER BY occurred_at DESC LIMIT 1");
        Assert.Equal(expected,await outcome.ExecuteScalarAsync());
        if(expected=="Repeat")Assert.NotNull(await f.Task("collector")); // First attempt never waits.
    }

    [Theory]
    [InlineData("AnyOne",1)]
    [InlineData("Everyone",2)]
    [InlineData("Minimum",2)]
    [InlineData("Percentage",2)]
    [InlineData("Sequential",2)]
    public async Task Approval_preset_uses_completed_group_result_not_one_persons_vote(string policy,int votes)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        var approval=f.Graph.Nodes.Single(n=>n.NodeKey=="collect") with { NodeType=WorkflowNodeType.Approval,
            Configuration=new Dictionary<string,string> { ["assignmentMode"]="Users",["participantUserIds"]="11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222",
                ["completionRule"]=policy,["minimumCompletions"]="2",["requiredPercentage"]="100" }};
        var graph=WithPreset(f.Graph with { Nodes=f.Graph.Nodes.Select(n=>n.NodeId==approval.NodeId?approval:n).ToArray() },new(1,"Approval",approval.NodeId,Value:"Approved"));
        await using(var save=f.Data.CreateCommand("UPDATE workflow_versions SET graph_json=@graph")) { save.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,Json);await save.ExecuteNonQueryAsync(); }
        await f.Start(); // The selected approval has not run: No immediately starts its task.
        var first=await f.Task("collector");
        await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,first.WorkItemId,"collector",WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId("collector"),new HashSet<string>(),"Approved",null,first.RowVersion));
        if(votes==2) {
            var second=await f.Task("reviewer");Assert.Equal(approval.NodeId,second.NodeId);
            await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,second.WorkItemId,"reviewer",WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId("reviewer"),new HashSet<string>(),"Approved",null,second.RowVersion));
        }
        await f.Complete(await f.Task("reviewer"),"reviewer");
        await using var outcome=f.Data.CreateCommand("SELECT outcome FROM workflow_repeat_iteration_history ORDER BY occurred_at DESC LIMIT 1");
        Assert.Equal("Satisfied",await outcome.ExecuteScalarAsync());
    }
}
