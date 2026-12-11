using Contentverse.Infrastructure.PostgreSql;
using Npgsql;
using static Contentverse.Modules.Workflows.Tests.WorkflowAutomaticDeadlineTests;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowBackgroundStopTests
{
    static WorkflowGraphDefinition Background(WorkflowGraphDefinition graph, WorkflowNodeType type = WorkflowNodeType.GenerateDocument) =>
        Configure(graph) with { Nodes = Configure(graph).Nodes.Select(n => n.NodeKey == "collect" ? n with { NodeType = type } : n).ToArray() };

    [Theory]
    [InlineData(WorkflowNodeType.GenerateDocument)]
    [InlineData(WorkflowNodeType.RequestSignature)]
    [InlineData(WorkflowNodeType.IntegrationAction)]
    [InlineData(WorkflowNodeType.WebhookApiCall)]
    public void Background_timeout_requires_internal_resolution(WorkflowNodeType type)
    {
        var graph = Background(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph(), type);
        Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(graph));
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeKey == "attention" ? n with { NodeType = WorkflowNodeType.End } : n).ToArray() };
        Assert.Contains(WorkflowAutomaticDeadlinePolicy.Validate(graph), e => e.Message.Contains("directly to Internal work"));
    }

    internal static async Task Prepare(WorkflowRequirementRuntimePostgreSqlTests.Fixture f)
    {
        // Signature tables are absent in this minimal workflow fixture.
        await using var schema = f.Data.CreateCommand("""
            CREATE TABLE external_signature_envelopes (
              envelope_request_id uuid PRIMARY KEY, tenant_id text NOT NULL, document_id uuid NOT NULL,
              connection_id uuid NOT NULL DEFAULT gen_random_uuid(), workflow_instance_id uuid, workflow_node_id uuid,
              provider_code text DEFAULT 'docusign', status text DEFAULT 'Pending', attempt integer DEFAULT 0,
              external_envelope_id text, signed_version_id uuid, error_code text, error_message text,
              lease_owner text,lease_id uuid,lease_expires_at timestamptz,updated_at timestamptz DEFAULT now(),
              next_attempt_at timestamptz DEFAULT now(),completed_at timestamptz,
              created_by text DEFAULT 'test',source_version_id uuid DEFAULT gen_random_uuid(),work_item_id uuid,status_detail text);
            ALTER TABLE document_content_item_versions ADD COLUMN created_by text DEFAULT 'test';
            """);
        await schema.ExecuteNonQueryAsync();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "ContentverseNext.sln"))) root = root.Parent;
        await using var migration = f.Data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(root!.FullName,
            "database/migrations/0168_workflow_background_stop_fences_postgresql.sql")));
        await migration.ExecuteNonQueryAsync();
        await using var confirmation = f.Data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(root!.FullName,
            "database/migrations/0169_workflow_background_confirmation_postgresql.sql")));
        await confirmation.ExecuteNonQueryAsync();
        await Save(f, Configure(f.Graph)); await f.Start();
        // Model durable jobs already dispatched by the existing engine; timeout
        // recovery must depend on persisted state, not a worker's in-memory lease.
        await Save(f, Background(f.Graph));
    }

    internal static async Task<Guid> Seed(WorkflowRequirementRuntimePostgreSqlTests.Fixture f, string kind, bool dispatched)
    {
        var id = Guid.NewGuid();
        var sql = kind switch {
            "Integration" => """
                INSERT INTO workflow_integration_jobs(workflow_integration_job_id,tenant_id,document_id,workflow_instance_id,node_id,connection_id,job_kind,operation_key,status,attempt_count,locked_by,locked_at,lease_expires_at)
                VALUES(@id,@tenant,@document,(SELECT workflow_instance_id FROM workflow_instances),@node,gen_random_uuid(),'IntegrationAction','test.operation',@status,@attempt,CASE WHEN @attempt>0 THEN 'old-worker' END,CASE WHEN @attempt>0 THEN now() END,CASE WHEN @attempt>0 THEN now()+interval '5 minutes' END)
                """,
            "Generation" => """
                INSERT INTO workflow_generation_jobs(workflow_generation_job_id,tenant_id,document_id,workflow_instance_id,node_id,template_id,output_name,status,attempt_count,locked_by,locked_at,lease_expires_at)
                VALUES(@id,@tenant,@document,(SELECT workflow_instance_id FROM workflow_instances),@node,gen_random_uuid(),'test.pdf',@status,@attempt,CASE WHEN @attempt>0 THEN 'old-worker' END,CASE WHEN @attempt>0 THEN now() END,CASE WHEN @attempt>0 THEN now()+interval '5 minutes' END)
                """,
            _ => """
                INSERT INTO external_signature_envelopes(envelope_request_id,tenant_id,document_id,workflow_instance_id,workflow_node_id,status,attempt,external_envelope_id,lease_owner,lease_id,lease_expires_at)
                VALUES(@id,@tenant,@document,(SELECT workflow_instance_id FROM workflow_instances),@node,@status,@attempt,@external,'old-worker',gen_random_uuid(),now()+interval '5 minutes')
                """
        };
        await using var seed = f.Data.CreateCommand(sql);
        seed.Parameters.AddWithValue("id", id); seed.Parameters.AddWithValue("tenant", f.Tenant); seed.Parameters.AddWithValue("document", f.Document);
        seed.Parameters.AddWithValue("node", f.Graph.Nodes.Single(n => n.NodeKey == "collect").NodeId);
        seed.Parameters.AddWithValue("status", dispatched ? kind == "Signature" ? "Sent" : "Processing" : "Pending");
        seed.Parameters.AddWithValue("attempt", dispatched ? 1 : 0);
        if (kind == "Signature") seed.Parameters.AddWithValue("external", dispatched ? id.ToString() : "");
        await seed.ExecuteNonQueryAsync();
        if (kind == "Signature" && !dispatched) {
            await using var clear = f.Data.CreateCommand("UPDATE external_signature_envelopes SET external_envelope_id=NULL WHERE envelope_request_id=@id");
            clear.Parameters.AddWithValue("id", id); await clear.ExecuteNonQueryAsync();
        }
        return id;
    }

    [Theory]
    [InlineData("Integration", false)]
    [InlineData("Integration", true)]
    [InlineData("Generation", false)]
    [InlineData("Generation", true)]
    [InlineData("Signature", false)]
    [InlineData("Signature", true)]
    public async Task Timeout_stops_owned_jobs_and_blocks_blind_admin_retry(string kind, bool dispatched)
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); var id = await Seed(f, kind, dispatched);
        await Expire(f); Assert.Equal(0, (await f.Runtime.ProcessDueActionsAsync("background-timeout", 100)).Failed);
        var (table, code) = kind switch { "Integration" => ("workflow_integration_jobs", "last_error_code"), "Generation" => ("workflow_generation_jobs", "last_error_code"), _ => ("external_signature_envelopes", "error_code") };
        Assert.Equal(dispatched ? "WorkflowRepeatResultUnknown" : "WorkflowRepeatStopped", await Scalar(f, $"SELECT {code} FROM {table}"));
        Assert.Equal("attention", (await f.Task("reviewer")).NodeName);
        var repository = new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data);
        Assert.Null(await repository.RepairAutomationJobAsync(new(f.Tenant, Enum.Parse<WorkflowAutomationJobKind>(kind), id, "Do not resubmit stopped work", "test")));
        var instance = (Guid)(await Scalar(f, "SELECT workflow_instance_id FROM workflow_instances"))!;
        Assert.NotNull(await f.Runtime.FindBackgroundStopNoticeAsync(f.Tenant, instance));
        Assert.Null(await f.Runtime.FindBackgroundStopNoticeAsync("other", instance));
        Assert.Equal(1L, await Scalar(f, "SELECT count(*) FROM workflow_runtime_operation_history WHERE operation_type='RepeatBackgroundStopped'"));
        await f.Runtime.ProcessDueActionsAsync("again", 100);
        Assert.Equal(1L, await Scalar(f, "SELECT count(*) FROM workflow_runtime_operation_history WHERE operation_type='RepeatBackgroundStopped'"));
    }

    [Fact]
    public async Task Late_generated_file_commit_is_rejected_by_database()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); var id = await Seed(f, "Generation", true); await Expire(f);
        Assert.Equal(0, (await f.Runtime.ProcessDueActionsAsync("timeout", 100)).Failed);
        await using var insert = f.Data.CreateCommand("INSERT INTO document_content_items(content_item_id,tenant_id,document_id) VALUES(@id,@tenant,@document)");
        insert.Parameters.AddWithValue("id", id); insert.Parameters.AddWithValue("tenant", f.Tenant); insert.Parameters.AddWithValue("document", f.Document);
        var error = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync()); Assert.Equal("55000", error.SqlState);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PostgreSqlWorkflowGenerationJobQueue(f.Data)
            .CompleteAsync(f.Tenant,id,"old-worker",1,id,Guid.NewGuid()).AsTask());
    }

    [Fact]
    public async Task Expired_loop_revokes_integration_callback_capability()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); var id = await Seed(f, "Integration", true);
        var token = WorkflowExternalCapability.Create().Token;
        await using (var callback = f.Data.CreateCommand("""
            UPDATE workflow_integration_jobs SET status='AwaitingCallback',locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
              callback_capability_hash=@hash,callback_expires_at=now()+interval '1 day' WHERE workflow_integration_job_id=@id
            """)) {
            callback.Parameters.AddWithValue("hash", WorkflowExternalCapability.Hash(token)); callback.Parameters.AddWithValue("id",id);
            await callback.ExecuteNonQueryAsync();
        }
        await Expire(f); Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("timeout",100)).Failed);
        Assert.False(await new PostgreSqlWorkflowIntegrationJobQueue(f.Data).CompleteCallbackAsync(token,true,"{}",null,null));
        Assert.Equal("WorkflowRepeatResultUnknown", await Scalar(f,"SELECT last_error_code FROM workflow_integration_jobs"));
    }

    [Fact]
    public async Task Completed_job_and_unrelated_node_are_preserved()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); await Seed(f,"Generation",true); await Seed(f,"Integration",false);
        await using (var before = f.Data.CreateCommand("""
            INSERT INTO document_content_items(content_item_id,tenant_id,document_id)
              SELECT workflow_generation_job_id,tenant_id,document_id FROM workflow_generation_jobs;
            INSERT INTO document_content_item_versions(item_version_id,tenant_id,document_id,content_item_id,artifact_id,name,media_type,size_bytes,plaintext_sha256)
              SELECT gen_random_uuid(),tenant_id,document_id,workflow_generation_job_id,gen_random_uuid(),'generated.pdf','application/pdf',1,repeat('a',64) FROM workflow_generation_jobs;
            UPDATE workflow_generation_jobs j SET status='Succeeded',locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
              generated_content_item_id=v.content_item_id,generated_item_version_id=v.item_version_id
              FROM document_content_item_versions v WHERE v.content_item_id=j.workflow_generation_job_id;
            UPDATE workflow_integration_jobs SET node_id=gen_random_uuid();
            """)) await before.ExecuteNonQueryAsync();
        await Expire(f); Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("timeout",100)).Failed);
        Assert.Equal("Succeeded",await Scalar(f,"SELECT status FROM workflow_generation_jobs"));
        Assert.Equal("Pending",await Scalar(f,"SELECT status FROM workflow_integration_jobs"));
    }

    [Fact]
    public void Background_timeout_preview_explains_uncertain_results()
    {
        var graph=Background(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        var attention=graph.Nodes.Single(n=>n.NodeKey=="attention"); var end=graph.Nodes.Single(n=>n.NodeKey=="complete");
        graph=graph with {Edges=graph.Edges.Append(new WorkflowEdgeDefinition(Guid.NewGuid(),attention.NodeId,end.NodeId,null,null)).ToArray()};
        var result=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?> { ["repeat.check.outcome"]="Repeat",["repeat.check.timeoutWhileWaiting"]="true" }));
        Assert.True(result.Completed,string.Join(";",result.Problems));
        Assert.Contains(result.Steps,s=>s.Detail.Contains("No remote cancellation is assumed"));
    }

    [Fact]
    public async Task Cancelling_enabled_workflow_also_stops_its_background_work()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);await Seed(f,"Integration",true);
        var instance=(Guid)(await Scalar(f,"SELECT workflow_instance_id FROM workflow_instances"))!;
        var version=(long)(await Scalar(f,"SELECT row_version FROM workflow_instances"))!;
        await f.Runtime.CancelInstanceAsync(new(f.Tenant,instance,version,"test","Cancel running automation"));
        Assert.Equal("WorkflowRepeatResultUnknown",await Scalar(f,"SELECT last_error_code FROM workflow_integration_jobs"));
        Assert.Equal("Cancelled",await Scalar(f,"SELECT status FROM workflow_instances"));
    }

    [Fact]
    public async Task Unknown_result_blocks_further_background_dispatch_in_same_instance()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);await Seed(f,"Integration",true);
        var graph=f.Graph;var attention=graph.Nodes.Single(n=>n.NodeKey=="attention");
        var later=graph.Nodes.Single(n=>n.NodeKey=="collect") with {NodeId=Guid.NewGuid(),NodeKey="later",Name="Later automation"};
        graph=graph with {Nodes=graph.Nodes.Append(later).ToArray(),Edges=graph.Edges.Append(new WorkflowEdgeDefinition(Guid.NewGuid(),attention.NodeId,later.NodeId,null,null)).ToArray()};
        await Save(f,graph);await Expire(f);Assert.Equal(0,(await f.Runtime.ProcessDueActionsAsync("timeout",100)).Failed);
        var task=await f.Task("reviewer");
        var error=await Assert.ThrowsAsync<WorkflowRuntimeException>(()=>f.Complete(task,"reviewer"));
        Assert.Contains("unknown result",error.Message);
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_generation_jobs"));
        Assert.Equal("attention",(await f.Task("reviewer")).NodeName);
    }

    [Theory]
    [InlineData("docusign")]
    [InlineData("adobe-sign")]
    public async Task Late_signed_file_and_provider_callback_cannot_revive_stopped_envelope(string provider)
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); var id = await Seed(f, "Signature", true);
        await using (var update = f.Data.CreateCommand("UPDATE external_signature_envelopes SET provider_code=@provider")) { update.Parameters.AddWithValue("provider", provider); await update.ExecuteNonQueryAsync(); }
        await Expire(f); Assert.Equal(0, (await f.Runtime.ProcessDueActionsAsync("timeout", 100)).Failed);
        var content = Guid.NewGuid();
        await using var insert = f.Data.CreateCommand("""
            INSERT INTO document_content_items(content_item_id,tenant_id,document_id) VALUES(@content,@tenant,@document);
            INSERT INTO document_content_item_versions(item_version_id,tenant_id,document_id,content_item_id,artifact_id,name,media_type,size_bytes,plaintext_sha256,created_by)
            VALUES(gen_random_uuid(),@tenant,@document,@content,gen_random_uuid(),'signed.pdf','application/pdf',1,repeat('a',64),@actor);
            """);
        insert.Parameters.AddWithValue("content", content); insert.Parameters.AddWithValue("tenant", f.Tenant); insert.Parameters.AddWithValue("document", f.Document);
        insert.Parameters.AddWithValue("actor", $"{provider}:{id}");
        Assert.Equal("55000", (await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync())).SqlState);
        // The callback query must not match even though it has no worker lease.
        var connection = (Guid)(await Scalar(f, "SELECT connection_id FROM external_signature_envelopes"))!;
        await new PostgreSqlExternalSignatureRepository(f.Data).MarkRemoteStatusAsync(connection, id.ToString(),
            Contentverse.Modules.Configuration.ExternalSignatureStatus.Completed, "late", DateTimeOffset.UtcNow, null, null, null);
        Assert.Equal("NeedsAttention", await Scalar(f, "SELECT status FROM external_signature_envelopes"));
    }
}
