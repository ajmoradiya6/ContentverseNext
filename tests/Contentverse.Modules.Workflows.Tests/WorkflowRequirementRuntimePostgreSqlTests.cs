using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Infrastructure.PostgreSql;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowRequirementRuntimePostgreSqlTests
{
    [Theory]
    [InlineData("AnyOne",1)]
    [InlineData("Everyone",2)]
    [InlineData("Minimum",2)]
    [InlineData("Percentage",2)]
    [InlineData("Sequential",2)]
    public async Task Approval_requirement_waits_for_the_existing_group_policy(string policy,int needed)
    {
        await using var f=await Fixture.CreateAsync();if(f is null)return;
        var start=f.Graph.Nodes.Single(n=>n.NodeKey=="start");var end=f.Graph.Nodes.Single(n=>n.NodeKey=="complete");
        var approval=f.Graph.Nodes.Single(n=>n.NodeKey=="collect") with {NodeType=WorkflowNodeType.Approval,Configuration=new Dictionary<string,string>{["assignmentMode"]="Users",["participantUserIds"]="11111111-1111-1111-1111-111111111111,22222222-2222-2222-2222-222222222222",["completionRule"]=policy,["minimumCompletions"]="2",["requiredPercentage"]="100"}};
        var list=f.Graph.Requirements!.Lists[0] with {Items=[f.Graph.Requirements.Lists[0].Items[0] with {Kind=WorkflowRequirementKind.Approval,Completion=WorkflowRequirementCompletion.Approved}]};
        var graph=new WorkflowGraphDefinition([start,approval,end],[new(Guid.NewGuid(),start.NodeId,approval.NodeId,null,null),new(Guid.NewGuid(),approval.NodeId,end.NodeId,"Approved",null)]){Requirements=new(1,[list],[new(approval.NodeId,list.ListId,[list.Items[0].RequirementId],WorkflowRequirementBindingPurpose.Fulfil)])};
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);options.Converters.Add(new JsonStringEnumConverter());
        await using(var definition=f.Data.CreateCommand("UPDATE workflow_versions SET graph_json=@graph")){definition.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,options);await definition.ExecuteNonQueryAsync();}
        var instance=await f.Start();var task=await f.Task("collector");
        await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,task.WorkItemId,"collector",Fixture.ActorId("collector"),new HashSet<string>(),"Approved",null,task.RowVersion));
        var progress=Assert.Single(await f.Progress(instance,task));
        Assert.Equal(needed==1?WorkflowRequirementStatus.Completed:WorkflowRequirementStatus.Missing,progress.Status);
        if(needed==2)
        {
            task=await f.Task("reviewer");
            await f.Runtime.CompleteWorkItemAsync(new(f.Tenant,task.WorkItemId,"reviewer",Fixture.ActorId("reviewer"),new HashSet<string>(),"Approved",null,task.RowVersion));
            Assert.Equal(WorkflowRequirementStatus.Completed,Assert.Single(await f.Progress(instance,task)).Status);
        }
    }

    [Fact]
    public async Task Cancellation_preserves_history_and_rejects_further_submissions()
    {
        await using var f=await Fixture.CreateAsync();if(f is null)return;
        var instance=await f.Start();var task=await f.Task("collector");var item=(await f.Progress(instance,task))[0];
        await using var version=f.Data.CreateCommand("SELECT row_version FROM workflow_instances");
        var rowVersion=(long)(await version.ExecuteScalarAsync())!;
        await f.Runtime.TerminateInstanceAsync(new(f.Tenant,instance.WorkflowInstanceId,rowVersion,"admin",null,new HashSet<string>(),true,"Test cancellation"));
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(()=>f.Update(task,item,WorkflowRequirementAction.Submit,"late answer"));
        var progress=await f.Progress(instance,task);Assert.All(progress,i=>Assert.False(i.CanSubmit));
        await using var history=f.Data.CreateCommand("SELECT count(*) FROM workflow_requirement_history");Assert.Equal(2L,await history.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Initial_fields_and_primary_file_require_review_and_changed_revision_reopens_only_affected_item()
    {
        await using var f = await Fixture.CreateAsync();
        if(f is null) return;
        var field=Guid.NewGuid(); var file=Guid.NewGuid(); var revision=Guid.NewGuid();
        var list=f.Graph.Requirements!.Lists[0];
        var items=list.Items.ToArray();
        items[0]=items[0] with {Kind=WorkflowRequirementKind.InformationUpdate,Field=new(f.Type,field)};
        items[1]=items[1] with {Kind=WorkflowRequirementKind.Document,UsePrimaryFile=true};
        var graph=f.Graph with {Requirements=f.Graph.Requirements with {Lists=[list with {Items=items}]}};
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);options.Converters.Add(new JsonStringEnumConverter());
        await using(var seed=f.Data.CreateCommand("""
            UPDATE workflow_versions SET graph_json=@graph;
            INSERT INTO document_type_fields(document_type_id,field_id,field_key,is_retired) VALUES (@type,@field,'supplier_email',false);
            INSERT INTO document_metadata_values (tenant_id,document_id,field_id,field_key,value_json) VALUES (@tenant,@document,@field,'supplier_email','"supplier@example.test"');
            INSERT INTO document_content_items (content_item_id,tenant_id,document_id) VALUES (@file,@tenant,@document);
            UPDATE documents SET current_version_id=@revision;
            INSERT INTO document_revision_content_items VALUES (@tenant,@document,@revision,@file,@revision,0);
            """))
        {
            seed.Parameters.Add("graph",NpgsqlDbType.Jsonb).Value=JsonSerializer.Serialize(graph,options);
            seed.Parameters.AddWithValue("type",f.Type);seed.Parameters.AddWithValue("field",field);seed.Parameters.AddWithValue("tenant",f.Tenant);
            seed.Parameters.AddWithValue("document",f.Document);seed.Parameters.AddWithValue("file",file);seed.Parameters.AddWithValue("revision",revision);
            await seed.ExecuteNonQueryAsync();
        }
        var instance=await f.Start(); var collect=await f.Task("collector");
        Assert.All(await f.Progress(instance,collect),i=>Assert.Equal(WorkflowRequirementStatus.AwaitingReview,i.Status));
        await f.Complete(collect,"collector"); var review=await f.Task("reviewer");
        var progress=await f.Progress(instance,review);
        await f.Update(review,progress[0],WorkflowRequirementAction.Accept,actor:"reviewer");
        await using(var update=f.Data.CreateCommand("UPDATE documents SET row_version=row_version+1; UPDATE document_metadata_values SET value_json='\"changed@example.test\"'")) await update.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(()=>f.Update(review,progress[1],WorkflowRequirementAction.Accept,actor:"reviewer"));
        progress=await f.Progress(instance,review);
        Assert.All(progress,i=>Assert.Equal(WorkflowRequirementStatus.AwaitingReview,i.Status));
        await f.Update(review,progress[0],WorkflowRequirementAction.Accept,actor:"reviewer");
        await f.Update(review,progress[1],WorkflowRequirementAction.Accept,actor:"reviewer");
        await f.Complete(review,"reviewer");
        await using(var changeAfterCompletion=f.Data.CreateCommand("UPDATE documents SET row_version=row_version+1; UPDATE document_metadata_values SET value_json='null'")) await changeAfterCompletion.ExecuteNonQueryAsync();
        Assert.All(await f.Progress(instance,review),i=>Assert.Equal(WorkflowRequirementStatus.Accepted,i.Status));
    }

    [Fact]
    public async Task Partial_correction_preserves_acceptance_and_enforces_task_tenant_and_versions()
    {
        await using var f = await Fixture.CreateAsync();
        if (f is null) return;
        var instance = await f.Start();
        var collect = await f.Task("collector");
        var items = await f.Progress(instance, collect);
        Assert.All(items, item => Assert.Equal(WorkflowRequirementStatus.Missing, item.Status));
        await Assert.ThrowsAsync<WorkflowTaskAccessException>(() => f.Update(collect, items[0], WorkflowRequirementAction.Submit, "first", actor: "stranger"));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => f.Update(collect, items[0], WorkflowRequirementAction.Submit, "first", tenant: "other"));
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => f.Complete(collect, "collector"));
        await f.Update(collect, items[0], WorkflowRequirementAction.Submit, "first");
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(() => f.Update(collect, items[0], WorkflowRequirementAction.Submit, "duplicate"));
        await f.Update(collect, items[1], WorkflowRequirementAction.Submit, "second");
        await f.Complete(collect, "collector");
        var review = await f.Task("reviewer");
        items = await f.Progress(instance, review);
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => f.Complete(review, "reviewer"));
        await f.Update(review, items[0], WorkflowRequirementAction.Accept, actor: "reviewer");
        await f.Update(review, items[1], WorkflowRequirementAction.RequestChanges, reason: "Correct the second answer", actor: "reviewer");
        await f.Complete(review, "reviewer");
        collect = await f.Task("collector");
        items = await f.Progress(instance, collect);
        Assert.Equal(WorkflowRequirementStatus.Accepted, items[0].Status);
        Assert.Equal(WorkflowRequirementStatus.ChangesRequested, items[1].Status);
        Assert.Equal("Correct the second answer", items[1].Reason);
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => f.Update(collect, items[1], WorkflowRequirementAction.Submit, "second"));
        await f.Update(collect, items[1], WorkflowRequirementAction.Submit, "corrected second");
        await f.Complete(collect, "collector");
        review = await f.Task("reviewer");
        items = await f.Progress(instance, review);
        Assert.Equal(WorkflowRequirementStatus.Accepted, items[0].Status);
        await f.Update(review, items[1], WorkflowRequirementAction.Accept, actor: "reviewer");
        await f.Complete(review, "reviewer");
        Assert.Empty(await f.Runtime.ListMyTasksAsync(f.Tenant, "collector", null, new HashSet<string>()));
        await using var state = f.Data.CreateCommand("SELECT status FROM workflow_instances WHERE workflow_instance_id=@id");
        state.Parameters.AddWithValue("id", instance.WorkflowInstanceId);
        Assert.Equal("Completed", await state.ExecuteScalarAsync());
        await using var history = f.Data.CreateCommand("SELECT count(*) FROM workflow_requirement_history");
        Assert.Equal(8L, await history.ExecuteScalarAsync());
        await using var immutable = f.Data.CreateCommand("UPDATE workflow_requirement_history SET action='tampered'");
        await Assert.ThrowsAsync<PostgresException>(() => immutable.ExecuteNonQueryAsync());
        var completed = await f.Progress(instance, review);
        Assert.All(completed, item => { Assert.False(item.CanReview); Assert.False(item.CanSubmit); Assert.Null(item.ResponseText); });
    }

    [Fact]
    public async Task Rejected_items_exit_at_repeat_limit_without_a_duplicate_validation_node()
    {
        await using var f = await Fixture.CreateAsync(maximum: 1);
        if (f is null) return;
        var instance = await f.Start();
        var collect = await f.Task("collector");
        foreach (var item in await f.Progress(instance, collect)) await f.Update(collect, item, WorkflowRequirementAction.Submit, "answer");
        await f.Complete(collect, "collector");
        var review = await f.Task("reviewer");
        foreach (var item in await f.Progress(instance, review)) await f.Update(review, item, WorkflowRequirementAction.RequestChanges, reason: "Incorrect", actor: "reviewer");
        await f.Complete(review, "reviewer");
        await using var state = f.Data.CreateCommand("SELECT status FROM workflow_repeat_states");
        Assert.Equal("LimitReached", await state.ExecuteScalarAsync());
        await using var outcome = f.Data.CreateCommand("SELECT final_outcome FROM workflow_instances");
        Assert.Equal("Rejected", await outcome.ExecuteScalarAsync());
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        internal NpgsqlDataSource Data = null!;
        NpgsqlDataSource admin = null!;
        string schema = "";
        internal string Tenant = "requirement-test";
        internal Guid Room = Guid.NewGuid(), Type = Guid.NewGuid(), Document = Guid.NewGuid(), Workflow = Guid.NewGuid();
        internal PostgreSqlWorkflowRuntimeRepository Runtime => new(Data);
        internal WorkflowGraphDefinition Graph = null!;
        internal static async Task<Fixture?> CreateAsync(int maximum = 3)
        {
            var connection = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
            if (string.IsNullOrWhiteSpace(connection)) return null;
            var f = new Fixture { schema = $"requirement_test_{Guid.NewGuid():N}", admin = NpgsqlDataSource.Create(connection) };
            await using (var create = f.admin.CreateCommand($"CREATE SCHEMA \"{f.schema}\"")) await create.ExecuteNonQueryAsync();
            f.Data = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connection) { SearchPath = f.schema }.ConnectionString);
            try
            {
                await UnifiedDocumentWorkflowPostgreSqlIntegrationTests.CreateFoundationAsync(f.Data);
                await UnifiedDocumentWorkflowPostgreSqlIntegrationTests.ApplyMigrationAsync(f.Data);
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root is not null && !File.Exists(Path.Combine(root.FullName, "ContentverseNext.sln"))) root = root.Parent;
                foreach (var name in new[] { "0161_workflow_assignment_groups_postgresql.sql", "0162_workflow_bounded_repeat_runtime_postgresql.sql", "0165_workflow_requirement_progress_postgresql.sql" })
                {
                    await using var migration = f.Data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(root!.FullName, "database", "migrations", name)));
                    await migration.ExecuteNonQueryAsync();
                }
                f.Graph = MakeGraph(maximum);
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web); options.Converters.Add(new JsonStringEnumConverter());
                await using var seed = f.Data.CreateCommand("""
                    CREATE TABLE saas_memberships (tenant_id text,user_id uuid,status text,is_tenant_administrator boolean,all_rooms_access boolean);
                    CREATE TABLE saas_subscriptions (tenant_id text);
                    CREATE TABLE saas_membership_rooms (tenant_id text,user_id uuid,room_id uuid);
                    CREATE TABLE workflow_parallel_joins (tenant_id text,workflow_instance_id uuid,status text);
                    CREATE TABLE workflow_runtime_operation_history (operation_id uuid PRIMARY KEY,tenant_id text,workflow_instance_id uuid,work_item_id uuid,operation_type text,previous_value_json jsonb,new_value_json jsonb,reason text,changed_by text,changed_at timestamptz DEFAULT now());
                    ALTER TABLE document_content_items ADD COLUMN status text DEFAULT 'Active';
                    CREATE TABLE document_revision_content_items (tenant_id text,document_id uuid,document_version_id uuid,content_item_id uuid,item_version_id uuid,ordinal integer);
                    INSERT INTO tenants VALUES (@tenant),('other');
                    INSERT INTO users (user_id,tenant_id,email) VALUES ('11111111-1111-1111-1111-111111111111',@tenant,'collector@example.test'),('22222222-2222-2222-2222-222222222222',@tenant,'reviewer@example.test');
                    INSERT INTO deployments VALUES ('requirement-deployment',@tenant);
                    INSERT INTO rooms (room_id,tenant_id,deployment_id) VALUES (@room,@tenant,'requirement-deployment');
                    INSERT INTO document_types VALUES (@type,@tenant);
                    INSERT INTO workflows (workflow_id,tenant_id,active_version) VALUES (@workflow,@tenant,1);
                    INSERT INTO workflow_versions (workflow_id,version_number,graph_json) VALUES (@workflow,1,@graph);
                    INSERT INTO document_type_workflow_assignments (document_type_id,workflow_id,workflow_version_number,assigned_by) VALUES (@type,@workflow,1,'collector');
                    INSERT INTO documents (document_id,tenant_id,room_id,name,status,document_type_id,selected_workflow_id,selected_workflow_version_number)
                    VALUES (@document,@tenant,@room,'Requirements test','Active',@type,@workflow,1);
                    """);
                seed.Parameters.AddWithValue("tenant", f.Tenant); seed.Parameters.AddWithValue("room", f.Room); seed.Parameters.AddWithValue("type", f.Type);
                seed.Parameters.AddWithValue("workflow", f.Workflow); seed.Parameters.AddWithValue("document", f.Document);
                seed.Parameters.Add("graph", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(f.Graph, options);
                await seed.ExecuteNonQueryAsync();
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }
        internal async Task<WorkflowInstance> Start() => (await Runtime.StartForDocumentAsync(new(Tenant,Room,Document,"Requirements test",Type,"collector",WorkflowStartSource.DocumentCreated)))!;
        internal static Guid? ActorId(string actor) => actor switch { "collector"=>Guid.Parse("11111111-1111-1111-1111-111111111111"),"reviewer"=>Guid.Parse("22222222-2222-2222-2222-222222222222"),_=>null };
        internal async Task<WorkflowWorkItem> Task(string actor) => Assert.Single(await Runtime.ListMyTasksAsync(Tenant,actor,ActorId(actor),new HashSet<string>()));
        internal async Task<IReadOnlyList<WorkflowRequirementProgress>> Progress(WorkflowInstance instance,WorkflowWorkItem task) => await Runtime.ListRequirementProgressAsync(Tenant,instance.WorkflowInstanceId,task.NodeId);
        internal async Task Update(WorkflowWorkItem task,WorkflowRequirementProgress item,WorkflowRequirementAction action,string? response=null,string? reason=null,string actor="collector",string? tenant=null) =>
            await Runtime.UpdateRequirementAsync(new(tenant??Tenant,task.WorkItemId,item.RequirementId,actor,ActorId(actor),new HashSet<string>(),action,response,null,reason,item.RowVersion,task.RowVersion,item.DocumentRowVersion));
        internal async Task Complete(WorkflowWorkItem task,string actor) => await Runtime.CompleteWorkItemAsync(new(Tenant,task.WorkItemId,actor,ActorId(actor),new HashSet<string>(),"Completed",null,task.RowVersion));
        public async ValueTask DisposeAsync()
        {
            await Data.DisposeAsync();
            // Exact randomly generated test schema only; never a tenant or public schema.
            if (!System.Text.RegularExpressions.Regex.IsMatch(schema,"^requirement_test_[a-f0-9]{32}$")) throw new InvalidOperationException("Unsafe test schema");
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE"); await drop.ExecuteNonQueryAsync(); await admin.DisposeAsync();
        }
    }

    internal static WorkflowGraphDefinition MakeGraph(int maximum = 3)
    {
        var start = Guid.NewGuid(); var loop = Guid.NewGuid(); var collect = Guid.NewGuid(); var review = Guid.NewGuid(); var end = Guid.NewGuid(); var failure = Guid.NewGuid(); var list = Guid.NewGuid();
        WorkflowNodeDefinition Node(Guid id,string name,WorkflowNodeType type,Dictionary<string,string>? config=null) => new(id,name,name,type,0,0,config??[]);
        var items = new[] { new WorkflowRequirementDefinition(Guid.NewGuid(),"First answer",WorkflowRequirementKind.Answer,true,WorkflowRequirementCompletion.Accepted),new WorkflowRequirementDefinition(Guid.NewGuid(),"Second answer",WorkflowRequirementKind.Answer,true,WorkflowRequirementCompletion.Accepted) };
        WorkflowEdgeDefinition Edge(Guid from,Guid to,string? label=null) => new(Guid.NewGuid(),from,to,label,null);
        return new([
            Node(start,"start",WorkflowNodeType.Start),
            Node(loop,"check",WorkflowNodeType.RepeatUntil,new(){["maximumIterations"]=maximum.ToString(),["overallDeadline"]="P7D",["delayBetweenIterations"]="PT0S",["repeatTargetNodeId"]=collect.ToString(),["successCondition"]="{\"rules\":[{\"field\":\"ready\",\"operator\":\"Equals\",\"value\":\"true\"}]}",["idempotencyPolicy"]="PerIteration"}),
            Node(collect,"collect",WorkflowNodeType.HumanTask,new(){["assignmentMode"]="Users",["participantUserIds"]="11111111-1111-1111-1111-111111111111"}),
            Node(review,"review",WorkflowNodeType.HumanTask,new(){["assignmentMode"]="Users",["participantUserIds"]="22222222-2222-2222-2222-222222222222"}),
            Node(end,"complete",WorkflowNodeType.End,new(){["finalOutcome"]="Completed"}),Node(failure,"attention",WorkflowNodeType.End,new(){["finalOutcome"]="Rejected"})],
            [Edge(start,loop),Edge(loop,collect,"Repeat"),Edge(collect,review),Edge(review,loop),Edge(loop,end,"Satisfied"),Edge(loop,failure,"LimitReached"),Edge(loop,failure,"TimedOut"),Edge(loop,failure,"NeedsAttention")])
        { Requirements = new(1,[new(list,"Checks",items)],[new(collect,list,items.Select(i=>i.RequirementId).ToArray(),WorkflowRequirementBindingPurpose.Fulfil),new(review,list,items.Select(i=>i.RequirementId).ToArray(),WorkflowRequirementBindingPurpose.Review),new(loop,list,items.Select(i=>i.RequirementId).ToArray(),WorkflowRequirementBindingPurpose.Check)]) };
    }
}
