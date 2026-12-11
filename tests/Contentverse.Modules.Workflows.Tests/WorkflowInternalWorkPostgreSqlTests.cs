using System.Text.Json;
using System.Text.Json.Serialization;
using NpgsqlTypes;
using Fixture = Contentverse.Modules.Workflows.Tests.WorkflowRequirementRuntimePostgreSqlTests.Fixture;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowInternalWorkPostgreSqlTests
{
    [Theory]
    [InlineData("Users")]
    [InlineData("Group")]
    public async Task Administrator_title_does_not_grant_assignment_room_scope(string mode)
    {
        await using var f=await Fixture.CreateAsync(); if(f is null)return;
        var group=Guid.NewGuid();
        var graph=WorkflowInternalWorkTests.Graph("Task");
        graph=graph with {Nodes=graph.Nodes.Select(n=>n.NodeType==WorkflowNodeType.HumanTask
            ? n with {Configuration=new Dictionary<string,string>{{"assignmentMode",mode},{"participantGroupId",group.ToString()},
                {"participantUserIds",$"{Fixture.ActorId("collector")},{Fixture.ActorId("reviewer")}"},{"completionRule","Everyone"}}} : n).ToArray()};
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);options.Converters.Add(new JsonStringEnumConverter());
        await using(var seed=f.Data.CreateCommand("""
            CREATE TABLE repository_groups(tenant_id text,group_id uuid,is_active boolean);
            CREATE TABLE repository_group_memberships(tenant_id text,group_id uuid,user_id uuid);
            INSERT INTO repository_groups VALUES(@tenant,@group,true);
            INSERT INTO repository_group_memberships VALUES(@tenant,@group,'11111111-1111-1111-1111-111111111111'),(@tenant,@group,'22222222-2222-2222-2222-222222222222');
            INSERT INTO saas_subscriptions VALUES(@tenant);
            INSERT INTO saas_memberships VALUES(@tenant,'11111111-1111-1111-1111-111111111111','Active',false,false),(@tenant,'22222222-2222-2222-2222-222222222222','Active',true,false);
            INSERT INTO saas_membership_rooms VALUES(@tenant,'11111111-1111-1111-1111-111111111111',@room);
            UPDATE workflow_versions SET graph_json=@graph;
            """))
        {
            seed.Parameters.AddWithValue("tenant",f.Tenant);seed.Parameters.AddWithValue("group",group);seed.Parameters.AddWithValue("room",f.Room);
            seed.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,options);await seed.ExecuteNonQueryAsync();
        }
        await f.Start();
        Assert.NotNull(await f.Task("collector"));
        Assert.Empty(await f.Runtime.ListMyTasksAsync(f.Tenant,"reviewer",Fixture.ActorId("reviewer"),new HashSet<string>{"TenantAdministrator"}));
        await using var snapshot=f.Data.CreateCommand("SELECT count(*) FROM workflow_work_items WHERE assigned_user_id='22222222-2222-2222-2222-222222222222'");
        Assert.Equal(0L,await snapshot.ExecuteScalarAsync());
    }
    [Fact]
    public async Task Same_person_still_makes_an_independent_decision_and_running_version_keeps_its_instructions()
    {
        await using var f = await Fixture.CreateAsync(); if (f is null) return;
        var graph = WorkflowInternalWorkTests.Graph();
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeType is WorkflowNodeType.HumanTask or WorkflowNodeType.Approval
            ? n with { Configuration = new Dictionary<string,string> { ["assignmentMode"]="Initiator", ["taskInstructions"]="Version one instructions" } } : n).ToArray() };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); options.Converters.Add(new JsonStringEnumConverter());
        await using (var update = f.Data.CreateCommand("UPDATE workflow_versions SET graph_json=@graph"))
        { update.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,options); await update.ExecuteNonQueryAsync(); }
        var instance = await f.Start(); var first = await f.Task("collector");
        await f.Complete(first,"collector"); var approval = await f.Task("collector");
        Assert.NotEqual(first.WorkItemId,approval.WorkItemId);
        Assert.Equal(WorkflowNodeType.Approval,approval.NodeType);
        await Assert.ThrowsAsync<WorkflowRuntimeException>(async () => await f.Complete(approval,"collector"));
        await using (var newer = f.Data.CreateCommand("INSERT INTO workflow_versions(workflow_id,version_number,graph_json) VALUES (@workflow,2,@graph); UPDATE workflows SET active_version=2"))
        { newer.Parameters.AddWithValue("workflow",f.Workflow); newer.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph with {Nodes=graph.Nodes.Select(n=>n with {Configuration=new Dictionary<string,string>{{"taskInstructions","Version two instructions"}}}).ToArray()},options); await newer.ExecuteNonQueryAsync(); }
        Assert.Equal("Version one instructions",(await f.Task("collector")).Instructions);
        await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,approval.WorkItemId,"collector",Fixture.ActorId("collector"),new HashSet<string>(),"Rejected","Needs changes",approval.RowVersion));
        await using var state=f.Data.CreateCommand("SELECT final_outcome FROM workflow_instances WHERE workflow_instance_id=@instance");
        state.Parameters.AddWithValue("instance",instance.WorkflowInstanceId); Assert.Equal("Rejected",await state.ExecuteScalarAsync());
    }
    [Theory]
    [InlineData("AnyOne", 1)]
    [InlineData("Everyone", 2)]
    [InlineData("Minimum", 2)]
    [InlineData("Percentage", 2)]
    [InlineData("Sequential", 2)]
    public async Task Both_keeps_group_approval_independent_from_task_and_snapshots_instructions(string policy, int needed)
    {
        await using var f = await Fixture.CreateAsync(); if (f is null) return;
        var group = Guid.NewGuid();
        var graph = WorkflowInternalWorkTests.Graph();
        var task = graph.Nodes.Single(n => n.NodeKey == "task") with { Configuration = new Dictionary<string, string> {
            ["assignmentMode"] = "Users", ["participantUserIds"] = Fixture.ActorId("collector")!.ToString()!, ["taskInstructions"] = "Check the reference.", ["dueDuration"] = "P1D" } };
        var approval = graph.Nodes.Single(n => n.NodeKey == "approval") with { Configuration = new Dictionary<string, string> {
            ["assignmentMode"] = "Group", ["participantGroupId"] = group.ToString(), ["completionRule"] = policy,
            ["minimumCompletions"] = "2", ["requiredPercentage"] = "100", ["taskInstructions"] = "Make your own approval decision.", ["dueDuration"] = "P2D",
            ["participantSequence"] = $"{Fixture.ActorId("reviewer")},{Fixture.ActorId("collector")}" } };
        var items = new[] {
            new WorkflowRequirementDefinition(Guid.NewGuid(), "Check reference", WorkflowRequirementKind.InternalTask, true, WorkflowRequirementCompletion.Completed),
            new WorkflowRequirementDefinition(Guid.NewGuid(), "Authorize", WorkflowRequirementKind.Approval, true, WorkflowRequirementCompletion.Approved)
        };
        var list = new WorkflowRequirementList(Guid.NewGuid(), "Internal requirements", items);
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeId == task.NodeId ? task : n.NodeId == approval.NodeId ? approval : n).ToArray(),
            Requirements = new(1, [list], [new(task.NodeId,list.ListId,[items[0].RequirementId],WorkflowRequirementBindingPurpose.Fulfil), new(approval.NodeId,list.ListId,[items[1].RequirementId],WorkflowRequirementBindingPurpose.Fulfil)]) };
        Assert.Empty(WorkflowRequirementRuntimeValidator.Validate(graph));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); options.Converters.Add(new JsonStringEnumConverter());
        await using (var seed = f.Data.CreateCommand("""
            CREATE TABLE repository_groups (tenant_id text,group_id uuid,is_active boolean);
            CREATE TABLE repository_group_memberships (tenant_id text,group_id uuid,user_id uuid);
            INSERT INTO repository_groups VALUES (@tenant,@group,true);
            INSERT INTO repository_group_memberships VALUES (@tenant,@group,'11111111-1111-1111-1111-111111111111'),(@tenant,@group,'22222222-2222-2222-2222-222222222222');
            UPDATE workflow_versions SET graph_json=@graph;
            """))
        {
            seed.Parameters.AddWithValue("tenant", f.Tenant); seed.Parameters.AddWithValue("group", group);
            seed.Parameters.Add("graph", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(graph, options);
            await seed.ExecuteNonQueryAsync();
        }
        var instance = await f.Start();
        var work = await f.Task("collector");
        Assert.Equal(WorkflowNodeType.HumanTask, work.NodeType);
        Assert.Equal("Check the reference.", work.Instructions);
        Assert.Empty(await f.Runtime.ListMyTasksAsync(f.Tenant,"reviewer",Fixture.ActorId("reviewer"),new HashSet<string>()));
        Assert.Empty(await f.Runtime.ListMyTasksAsync("other","collector",Fixture.ActorId("collector"),new HashSet<string>()));
        await Assert.ThrowsAsync<WorkflowTaskAccessException>(() => f.Runtime.CompleteWorkItemAsync(new(f.Tenant,work.WorkItemId,"reviewer",Fixture.ActorId("reviewer"),new HashSet<string>(),"Completed",null,work.RowVersion)).AsTask());
        await f.Complete(work,"collector");
        var progress = await f.Progress(instance,work);
        Assert.Equal(WorkflowRequirementStatus.Completed,progress.Single(i=>i.RequirementId==items[0].RequirementId).Status);
        Assert.Equal(WorkflowRequirementStatus.Missing,progress.Single(i=>i.RequirementId==items[1].RequirementId).Status);
        var review = await f.Task("reviewer");
        Assert.Equal(WorkflowNodeType.Approval,review.NodeType);
        Assert.Equal("Make your own approval decision.",review.Instructions);
        Assert.True(review.DueAt > work.DueAt);
        if (policy == "Sequential")
            Assert.Empty(await f.Runtime.ListMyTasksAsync(f.Tenant,"collector",Fixture.ActorId("collector"),new HashSet<string>()));
        await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,review.WorkItemId,"reviewer",Fixture.ActorId("reviewer"),new HashSet<string>(),"Approved",null,review.RowVersion));
        Assert.Equal(needed==1?WorkflowRequirementStatus.Completed:WorkflowRequirementStatus.Missing,(await f.Progress(instance,review)).Single(i=>i.RequirementId==items[1].RequirementId).Status);
        if (needed==2)
        {
            var final = await f.Task("collector");
            await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,final.WorkItemId,"collector",Fixture.ActorId("collector"),new HashSet<string>(),"Approved",null,final.RowVersion));
        }
        Assert.All(await f.Progress(instance,review),p=>Assert.Equal(WorkflowRequirementStatus.Completed,p.Status));
    }
}
