using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Infrastructure.PostgreSql;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class ConfiguredExternalRequestPostgreSqlTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    [Theory]
    [InlineData("Verified")]
    [InlineData("Unverified")]
    public async Task Automatic_loop_timeout_revokes_waiting_requests_and_suppresses_pending_reminders(string verification)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f,verification);
        var graph=f.Graph with {Nodes=f.Graph.Nodes.Select(n=>n.NodeType==WorkflowNodeType.RepeatUntil?n with {Configuration=new Dictionary<string,string>(n.Configuration){{WorkflowAutomaticDeadlinePolicy.Key,"1"}}}:n).ToArray()};
        Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(graph));await WorkflowAutomaticDeadlineTests.Save(f,graph);
        var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());var publicWork=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        await Start(f,runtime);var token=await Token(f,false);
        await WorkflowAutomaticDeadlineTests.Expire(f);
        Assert.Equal(0,(await runtime.ProcessDueActionsAsync("timeout-worker",100)).Failed);
        Assert.Equal("TimedOut",await Scalar(f,"SELECT status FROM workflow_repeat_states"));
        Assert.Equal("Revoked",await Scalar(f,"SELECT state FROM workflow_external_requests"));
        Assert.Equal(DBNull.Value,await Scalar(f,"SELECT next_reminder_at FROM workflow_external_requests"));
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_communication_deliveries WHERE state IN ('Queued','Sending','Failed')"));
        Assert.Null(await publicWork.CompleteExternalRequestAsync(new(token,"late-response",new Dictionary<string,string?>())));
        await publicWork.ProcessExternalRequestsAsync(100);await runtime.ProcessDueActionsAsync("worker-restarted",100);
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_repeat_iteration_history WHERE outcome='TimedOut'"));
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_external_request_submissions"));
    }
    private sealed class TestProtector : IWorkflowCapabilityProtector
    {
        // Isolated test schema only. No production keys or outbound mail.
        public string Protect(string tenantId, Guid requestId, string token) => token;
        public string Unprotect(string tenantId, Guid requestId, string token) => token;
    }

    [Fact]
    public async Task Combined_answers_submit_once_and_reach_internal_review()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if(f is null)return;
        await Prepare(f);
        var runtime = new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());
        var publicWork = new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        var instance = await Start(f,runtime);
        var token = await Token(f);
        var view = await publicWork.FindExternalRequestAsync(token);
        Assert.Equal(2,view!.RequestedItems!.Count);
        Assert.Equal("Supply the requested information.",view.Instructions);
        Assert.DoesNotContain("recipient",JsonSerializer.Serialize(view,Json),StringComparison.OrdinalIgnoreCase);
        var values = f.Graph.Requirements!.Lists[0].Items.ToDictionary(item=>item.RequirementId.ToString("N"),_ => (string?)"Confirmed information");
        await Assert.ThrowsAsync<UnifiedDocumentWorkflowValidationException>(()=>publicWork.CompleteExternalRequestAsync(new(token,"unknown-fields",new Dictionary<string,string?>{{"unselected","attack"}})).AsTask());
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_external_request_submissions"));
        var submitted=await publicWork.CompleteExternalRequestAsync(new(token,"first-submission",values));
        Assert.Equal(WorkflowExternalRequestState.Completed,submitted!.State);
        Assert.Null(submitted.RequestedItems); Assert.Empty(submitted.InformationFields); Assert.Null(submitted.Instructions);
        await publicWork.CompleteExternalRequestAsync(new(token,"first-submission",values));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_external_request_submissions"));
        await Tick(f,runtime);
        var review = await f.Task("reviewer");
        Assert.All(await f.Progress(instance,review),item=>Assert.Equal(WorkflowRequirementStatus.AwaitingReview,item.Status));
    }

    [Fact]
    public async Task Corrections_request_only_rejected_items_and_use_a_new_iteration_key()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);
        var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());
        var publicWork=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        var instance=await Start(f,runtime); var token=await Token(f);
        var items=f.Graph.Requirements!.Lists[0].Items;
        var values=items.ToDictionary(item=>item.RequirementId.ToString("N"),_ => (string?)"Original response");
        await publicWork.CompleteExternalRequestAsync(new(token,"first-response",values)); await Tick(f,runtime);
        var review=await f.Task("reviewer"); var progress=await f.Progress(instance,review);
        await f.Update(review,progress[0],WorkflowRequirementAction.Accept,actor:"reviewer");
        await f.Update(review,progress[1],WorkflowRequirementAction.RequestChanges,reason:"Please correct this answer",actor:"reviewer");
        await runtime.CompleteWorkItemAsync(new(f.Tenant,review.WorkItemId,"reviewer",WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId("reviewer"),new HashSet<string>(),"Completed",null,review.RowVersion));
        var second=await Token(f); Assert.NotEqual(token,second);
        var request=await publicWork.FindExternalRequestAsync(second);var rejected=Assert.Single(request!.RequestedItems!);
        Assert.Equal(progress[1].RequirementId,rejected.RequirementId);
        await Assert.ThrowsAsync<UnifiedDocumentWorkflowValidationException>(()=>publicWork.CompleteExternalRequestAsync(new(second,"unchanged-answer",new Dictionary<string,string?>{{rejected.RequirementId.ToString("N"),"Original response"}})).AsTask());
        await publicWork.CompleteExternalRequestAsync(new(second,"corrected-answer",new Dictionary<string,string?>{{rejected.RequirementId.ToString("N"),"Corrected response"}})); await Tick(f,runtime);
        review=await f.Task("reviewer"); progress=await f.Progress(instance,review);
        Assert.Equal(WorkflowRequirementStatus.Accepted,progress[0].Status);
        await f.Update(review,progress[1],WorkflowRequirementAction.Accept,actor:"reviewer");
        await runtime.CompleteWorkItemAsync(new(f.Tenant,review.WorkItemId,"reviewer",WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId("reviewer"),new HashSet<string>(),"Completed",null,review.RowVersion));
        Assert.Equal("Completed",await Scalar(f,"SELECT status FROM workflow_instances"));
        Assert.Equal(2L,await Scalar(f,"SELECT count(DISTINCT idempotency_key) FROM workflow_external_requests"));
    }

    [Theory]
    [InlineData("Unverified")]
    [InlineData("Failed")]
    public async Task Unverified_addresses_get_a_gated_invitation_without_becoming_verified_contacts(string verification)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f,verification);
        await Start(f,new(f.Data,new TestProtector()));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_external_requests"));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_communication_deliveries"));
        var view=await new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector()).FindExternalRequestAsync(await Token(f,false));
        Assert.True(view!.VerificationRequired);Assert.Null(view.RequestedItems);
        Assert.Equal(verification,await Scalar(f,"SELECT verification_status FROM workflow_participant_contact_points"));
    }

    [Fact]
    public async Task Cancellation_and_deadline_reject_late_submission_without_changes()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        var instance=await Start(f,runtime);var token=await Token(f);
        var version=(long)(await Scalar(f,"SELECT row_version FROM workflow_instances"))!;
        await runtime.TerminateInstanceAsync(new(f.Tenant,instance.WorkflowInstanceId,version,"admin",null,new HashSet<string>(),true,"Cancel isolated test"));
        Assert.Null(await work.CompleteExternalRequestAsync(new(token,"late-response",new Dictionary<string,string?>())));
        Assert.Null(await work.FindConfiguredExternalEvidenceUploadContextAsync(token,Guid.NewGuid()));
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_external_request_submissions"));
    }

    [Theory]
    [InlineData("Expired")]
    [InlineData("NoResponse")]
    [InlineData("DeliveryFailed")]
    [InlineData("Revoked")]
    public async Task Every_failure_outcome_uses_the_recovery_route_and_notifies_once(string outcome)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());
        await Start(f,runtime);
        await using(var failure=f.Data.CreateCommand("UPDATE workflow_external_requests SET state=@state")){failure.Parameters.AddWithValue("state",outcome);await failure.ExecuteNonQueryAsync();}
        await Tick(f,runtime);await Tick(f,runtime);
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM notification_events WHERE event_type='WorkflowExternalRequestNeedsAttention'"));
        Assert.Equal("Completed",await Scalar(f,"SELECT status FROM workflow_instances"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selected_field_updates_use_stable_ids_and_create_missing_metadata(bool protectedAfterDispatch)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var field=await PrepareField(f);
        var list=f.Graph.Requirements!.Lists[0];var items=list.Items.ToArray();
        items[0]=items[0] with {Kind=WorkflowRequirementKind.InformationUpdate,Field=new(f.Type,field)};
        f.Graph=f.Graph with {Requirements=f.Graph.Requirements with {Lists=[list with {Items=items}]}};
        await SaveGraph(f,setup=>setup with {Permissions=new(true,false,true,true)});
        var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        await Start(f,runtime);var token=await Token(f);
        var view=await work.FindExternalRequestAsync(token);Assert.Equal(2,view!.InformationFields.Count);
        await using(var rename=f.Data.CreateCommand("UPDATE document_type_fields SET field_key='renamed_notes',label='Renamed notes',is_sensitive=@protected"))
        {rename.Parameters.AddWithValue("protected",protectedAfterDispatch);await rename.ExecuteNonQueryAsync();}
        var values=items.ToDictionary(item=>item.RequirementId.ToString("N"),_=>(string?)"New notes");
        if(protectedAfterDispatch)
        {
            await Assert.ThrowsAsync<UnifiedDocumentWorkflowValidationException>(()=>work.CompleteExternalRequestAsync(new(token,"field-submit",values)).AsTask());
            Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_external_request_submissions"));
            Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM document_metadata_values"));
        }
        else
        {
            await work.CompleteExternalRequestAsync(new(token,"field-submit",values));
            Assert.Equal(field,await Scalar(f,"SELECT field_id FROM document_metadata_values"));
            Assert.Equal("renamed_notes",await Scalar(f,"SELECT field_key FROM document_metadata_values"));
            Assert.Equal("New notes",await Scalar(f,"SELECT value_json #>> '{}' FROM document_metadata_values"));
            await Tick(f,runtime);Assert.NotNull(await f.Task("reviewer"));
        }
    }

    [Theory]
    [InlineData("supplier@example.test",false)]
    [InlineData("bad-address",true)]
    [InlineData("unknown@example.test",false)]
    [InlineData(null,true)]
    public async Task Document_email_field_is_resolved_per_document_without_inventing_verified_contacts(string? email,bool fails)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var field=await PrepareField(f,"Email");
        if(email is not null)
        {
            await using var metadata=f.Data.CreateCommand("INSERT INTO document_metadata_values(tenant_id,document_id,field_id,field_key,value_json) VALUES(@tenant,@document,@field,'notes',@value)");
            metadata.Parameters.AddWithValue("tenant",f.Tenant);metadata.Parameters.AddWithValue("document",f.Document);metadata.Parameters.AddWithValue("field",field);metadata.Parameters.AddWithValue("value",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(email));await metadata.ExecuteNonQueryAsync();
        }
        await SaveGraph(f,setup=>setup with {Recipient=new("DocumentField",null,new(f.Type,field))});
        await Start(f,new(f.Data,new TestProtector()));
        Assert.Equal(fails?0L:1L,await Scalar(f,"SELECT count(*) FROM workflow_external_requests"));
        Assert.Equal(email=="unknown@example.test"?2L:1L,await Scalar(f,"SELECT count(*) FROM workflow_document_participants"));
        Assert.Equal(fails?1L:0L,await Scalar(f,"SELECT count(*) FROM notification_events WHERE event_type='WorkflowExternalRequestNeedsAttention'"));
    }

    [Fact]
    public async Task Multiple_documents_are_individually_scoped_and_all_required_files_must_be_current_before_submit()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var list=f.Graph.Requirements!.Lists[0];var items=list.Items.Select(item=>item with {Kind=WorkflowRequirementKind.Document}).ToArray();
        f.Graph=f.Graph with {Requirements=f.Graph.Requirements with {Lists=[list with {Items=items}]}};
        await SaveGraph(f,setup=>setup with {Permissions=new(false,true,false,false)});
        var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        var instance=await Start(f,runtime);var token=await Token(f);
        Assert.Null(await work.FindExternalEvidenceUploadContextAsync(token));
        Assert.Null(await work.FindConfiguredExternalEvidenceUploadContextAsync(token,Guid.NewGuid()));
        var first=await work.FindConfiguredExternalEvidenceUploadContextAsync(token,items[0].RequirementId);
        var second=await work.FindConfiguredExternalEvidenceUploadContextAsync(token,items[1].RequirementId);
        Assert.NotEqual(first!.EvidenceRequirementId,second!.EvidenceRequirementId);Assert.Equal(f.Tenant,first.TenantId);Assert.Equal(f.Document,first.DocumentId);
        await SeedFile(f,first.EvidenceRequirementId);
        await Assert.ThrowsAsync<UnifiedDocumentWorkflowValidationException>(()=>work.CompleteExternalRequestAsync(new(token,"missing-file",new Dictionary<string,string?>())).AsTask());
        var view=await work.FindExternalRequestAsync(token);Assert.Single(view!.RequestedItems!,item=>item.Supplied);
        await SeedFile(f,second.EvidenceRequirementId);
        await work.CompleteExternalRequestAsync(new(token,"all-files",new Dictionary<string,string?>()));await Tick(f,runtime);
        var review=await f.Task("reviewer");var progress=await f.Progress(instance,review);
        Assert.All(progress,item=>Assert.Equal(WorkflowRequirementStatus.AwaitingReview,item.Status));
        await f.Update(review,progress[0],WorkflowRequirementAction.Accept,actor:"reviewer");
        await f.Update(review,progress[1],WorkflowRequirementAction.RequestChanges,reason:"Replace this file",actor:"reviewer");
        await runtime.CompleteWorkItemAsync(new(f.Tenant,review.WorkItemId,"reviewer",WorkflowRequirementRuntimePostgreSqlTests.Fixture.ActorId("reviewer"),new HashSet<string>(),"Completed",null,review.RowVersion));
        var next=await work.FindExternalRequestAsync(await Token(f));
        Assert.Equal(items[1].RequirementId,Assert.Single(next!.RequestedItems!).RequirementId);
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_evidence_requirements WHERE state='Accepted'"));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_evidence_requirements WHERE state='Superseded'"));
        Assert.Null(await work.FindConfiguredExternalEvidenceUploadContextAsync(token,items[1].RequirementId));
    }

    [Fact]
    public async Task Invitation_requires_explicit_confirmation_and_opens_task_without_resetting_deadline_or_reminders()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f,"Unverified");var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        await Start(f,runtime);var token=await Token(f,false);
        var due=await Scalar(f,"SELECT due_at FROM workflow_external_requests");var reminder=await Scalar(f,"SELECT next_reminder_at FROM workflow_external_requests");
        var view=await work.MarkExternalRequestViewedAsync(token);Assert.True(view!.VerificationRequired);Assert.Null(view.Instructions);Assert.Null(view.RequestedItems);Assert.Empty(view.InformationFields);
        Assert.Equal(DBNull.Value,await Scalar(f,"SELECT recipient_verified_at FROM workflow_external_requests"));
        Assert.Null(await work.CompleteExternalRequestAsync(new(token,"premature-submit",new Dictionary<string,string?>())));
        Assert.Null(await work.FindConfiguredExternalEvidenceUploadContextAsync(token,f.Graph.Requirements!.Lists[0].Items[0].RequirementId));
        view=await work.VerifyExternalRequestRecipientAsync(token);Assert.False(view!.VerificationRequired);Assert.Equal(2,view.RequestedItems!.Count);Assert.Equal(2,view.InformationFields.Count);
        await work.VerifyExternalRequestRecipientAsync(token);
        await Task.WhenAll(work.VerifyExternalRequestRecipientAsync(token).AsTask(),work.VerifyExternalRequestRecipientAsync(token).AsTask());
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM audit_events WHERE action='workflow.external_request_recipient_verified'"));
        Assert.Equal("Unverified",await Scalar(f,"SELECT verification_status FROM workflow_participant_contact_points"));
        Assert.Equal(due,await Scalar(f,"SELECT due_at FROM workflow_external_requests"));Assert.Equal(reminder,await Scalar(f,"SELECT next_reminder_at FROM workflow_external_requests"));
        Assert.Equal(0L,await Scalar(f,"SELECT count(*) FROM workflow_external_request_submissions"));
    }

    [Fact]
    public async Task Document_upload_context_and_shared_commit_guard_require_verification()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f,"Unverified");var list=f.Graph.Requirements!.Lists[0];
        f.Graph=f.Graph with {Requirements=f.Graph.Requirements with {Lists=[list with {Items=list.Items.Select(item=>item with {Kind=WorkflowRequirementKind.Document}).ToArray()}]}};
        await SaveGraph(f,setup=>setup with {Permissions=new(false,true,false,false)});await Start(f,new(f.Data,new TestProtector()));
        var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());var token=await Token(f,false);var item=list.Items[0].RequirementId;
        Assert.Null(await work.FindConfiguredExternalEvidenceUploadContextAsync(token,item));
        Assert.Equal(false,await Scalar(f,"SELECT workflow_external_invitation_access(r) FROM workflow_external_requests r"));
        await work.VerifyExternalRequestRecipientAsync(token);
        Assert.NotNull(await work.FindConfiguredExternalEvidenceUploadContextAsync(token,item));
        Assert.Equal(true,await Scalar(f,"SELECT workflow_external_invitation_access(r) FROM workflow_external_requests r"));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("changed-contact")]
    [InlineData("withdrawn")]
    public async Task Expired_changed_or_withdrawn_recipients_cannot_verify_or_use_the_link(string change)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f,"Unverified");var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());await Start(f,new(f.Data,new TestProtector()));var token=await Token(f,false);
        var sql=change switch {"expired"=>"UPDATE workflow_external_requests SET due_at=now()-interval '1 minute'","changed-contact"=>"UPDATE workflow_participant_contact_points SET value_hash=repeat('b',64),normalized_value='changed@example.test'",_=>"UPDATE workflow_document_participants SET consent_status='Withdrawn'"};
        await using(var changed=f.Data.CreateCommand(sql))await changed.ExecuteNonQueryAsync();
        Assert.Null(await work.VerifyExternalRequestRecipientAsync(token));Assert.Null(await work.CompleteExternalRequestAsync(new(token,"blocked-response",new Dictionary<string,string?>())));
        Assert.Equal(DBNull.Value,await Scalar(f,"SELECT recipient_verified_at FROM workflow_external_requests"));
    }

    [Fact]
    public async Task Neutral_invitation_and_reminders_queue_for_new_recipient_without_exposing_task_details()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);await SaveGraph(f,setup=>setup with {Recipient=new("FixedEmail","new@example.test",null)});
        var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());await Start(f,new(f.Data,new TestProtector()));
        await work.ProcessCommunicationDeliveriesAsync("invitation-test","https://example.test/",100);
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM email_notification_jobs"));
        var body=(string)(await Scalar(f,"SELECT body FROM email_notification_jobs"))!;
        Assert.Contains("Verify and open request",body);Assert.DoesNotContain("Supply the requested information",body);Assert.DoesNotContain("Requirements test",body);
        await work.ProcessCommunicationDeliveriesAsync("invitation-test","https://example.test/",100);Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM email_notification_jobs"));
        await using(var due=f.Data.CreateCommand("UPDATE workflow_external_requests SET next_reminder_at=now()-interval '1 minute'"))await due.ExecuteNonQueryAsync();
        await work.ProcessExternalRequestsAsync(100);await work.ProcessCommunicationDeliveriesAsync("invitation-test","https://example.test/",100);
        Assert.Equal(2L,await Scalar(f,"SELECT count(*) FROM email_notification_jobs"));
        Assert.Equal(DBNull.Value,await Scalar(f,"SELECT recipient_verified_at FROM workflow_external_requests"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recipient_field_changes_or_retirement_invalidate_pending_verification(bool retire)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var field=await PrepareField(f,"Email");
        await using(var metadata=f.Data.CreateCommand("INSERT INTO document_metadata_values(tenant_id,document_id,field_id,field_key,value_json) VALUES(@tenant,@document,@field,'notes','\"supplier@example.test\"')"))
        {metadata.Parameters.AddWithValue("tenant",f.Tenant);metadata.Parameters.AddWithValue("document",f.Document);metadata.Parameters.AddWithValue("field",field);await metadata.ExecuteNonQueryAsync();}
        await SaveGraph(f,setup=>setup with {Recipient=new("DocumentField",null,new(f.Type,field))});await Start(f,new(f.Data,new TestProtector()));var token=await Token(f,false);
        await using(var change=f.Data.CreateCommand(retire?"UPDATE document_type_fields SET is_retired=true":"UPDATE document_metadata_values SET value_json='\"changed@example.test\"'"))await change.ExecuteNonQueryAsync();
        Assert.Null(await new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector()).VerifyExternalRequestRecipientAsync(token));
    }

    private static async Task SeedFile(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,Guid evidence)
    {
        await using var seed=f.Data.CreateCommand("""
            UPDATE documents SET current_version_id=COALESCE(current_version_id,@version);
            INSERT INTO document_content_items(content_item_id,tenant_id,document_id) VALUES(@file,@tenant,@document);
            INSERT INTO document_content_item_versions(item_version_id,tenant_id,document_id,content_item_id,artifact_id,name,media_type,size_bytes,plaintext_sha256)
            VALUES(@version,@tenant,@document,@file,@version,'Test.pdf','application/pdf',100,repeat('a',64));
            INSERT INTO document_revision_content_items SELECT @tenant,@document,current_version_id,@file,@version,1 FROM documents WHERE document_id=@document;
            INSERT INTO workflow_evidence_files(evidence_file_id,tenant_id,evidence_requirement_id,document_id,content_item_id,item_version_id,arrival_channel,plaintext_sha256)
            VALUES(@file,@tenant,@evidence,@document,@file,@version,'ExternalRequest',repeat('a',64));
            """);
        seed.Parameters.AddWithValue("tenant",f.Tenant);seed.Parameters.AddWithValue("document",f.Document);seed.Parameters.AddWithValue("evidence",evidence);seed.Parameters.AddWithValue("file",Guid.NewGuid());seed.Parameters.AddWithValue("version",Guid.NewGuid());await seed.ExecuteNonQueryAsync();
    }

    [Theory]
    [InlineData(false,false,true)]
    [InlineData(false,true,false)]
    [InlineData(true,false,true)]
    [InlineData(true,true,false)]
    public async Task Problem_owner_validation_requires_active_same_tenant_room_membership(bool group,bool roomAllowed,bool fails)
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var groupId=Guid.NewGuid();
        await using(var seed=f.Data.CreateCommand("""
            CREATE TABLE repository_groups(tenant_id text,group_id uuid,is_active boolean);
            CREATE TABLE repository_group_memberships(tenant_id text,group_id uuid,user_id uuid);
            INSERT INTO repository_groups VALUES(@tenant,@group,true);
            INSERT INTO repository_group_memberships VALUES(@tenant,@group,'11111111-1111-1111-1111-111111111111');
            INSERT INTO saas_subscriptions VALUES(@tenant);
            INSERT INTO saas_memberships VALUES(@tenant,'11111111-1111-1111-1111-111111111111','Active',false,false);
            INSERT INTO saas_membership_rooms SELECT @tenant,'11111111-1111-1111-1111-111111111111',@room WHERE @allowed;
            """))
        {
            seed.Parameters.AddWithValue("tenant",f.Tenant);seed.Parameters.AddWithValue("group",groupId);seed.Parameters.AddWithValue("room",f.Room);seed.Parameters.AddWithValue("allowed",roomAllowed);await seed.ExecuteNonQueryAsync();
        }
        if(group)await SaveGraph(f,setup=>setup with {ExceptionOwner=new("Group",null,groupId)});
        var command=new SaveWorkflowCommand(null,f.Tenant,"external","External",null,WorkflowRoomScope.SelectedRooms,[f.Room],f.Graph,null,"admin");
        // Exercise the database binding check in isolation; this small runtime fixture has no designer tables.
        var method=typeof(PostgreSqlWorkflowRepository).GetMethod("ValidateExternalSetupBindingsAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        await using var connection=await f.Data.OpenConnectionAsync();await using var transaction=await connection.BeginTransactionAsync();
        async Task Validate(SaveWorkflowCommand value)=>await (ValueTask)method.Invoke(null,[connection,transaction,value,CancellationToken.None])!;
        if(fails)Assert.Contains((await Assert.ThrowsAsync<WorkflowValidationException>(()=>Validate(command))).Errors,error=>error.Code=="WorkflowExternalOwnerUnavailable");
        else await Validate(command);
        Assert.Contains((await Assert.ThrowsAsync<WorkflowValidationException>(()=>Validate(command with {TenantId="other"}))).Errors,error=>error.Code=="WorkflowExternalOwnerUnavailable");
    }

    [Fact]
    public async Task Another_documents_contact_is_not_reused_for_the_new_invitation()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);
        await using(var move=f.Data.CreateCommand("""
            INSERT INTO documents(document_id,tenant_id,room_id,name,status,document_type_id) SELECT @other,tenant_id,room_id,'Other document','Active',document_type_id FROM documents;
            UPDATE workflow_document_participants SET document_id=@other;
            """)){move.Parameters.AddWithValue("other",Guid.NewGuid());await move.ExecuteNonQueryAsync();}
        await Start(f,new(f.Data,new TestProtector()));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM workflow_external_requests"));
        Assert.Equal(2L,await Scalar(f,"SELECT count(*) FROM workflow_document_participants"));
        Assert.Equal("Unverified",await Scalar(f,"SELECT p.verification_status FROM workflow_document_participants p JOIN workflow_external_requests r ON r.participant_id=p.participant_id"));
    }

    private static async Task<Guid> PrepareField(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,string kind="Text")
    {
        var id=Guid.NewGuid();await using var schema=f.Data.CreateCommand("""
            ALTER TABLE document_types ADD COLUMN lifecycle_status text DEFAULT 'Active';
            ALTER TABLE document_type_fields ADD COLUMN label text DEFAULT 'Notes',ADD COLUMN is_required boolean DEFAULT false,
              ADD COLUMN is_sensitive boolean DEFAULT false,ADD COLUMN is_searchable boolean DEFAULT true,ADD COLUMN uniqueness_scope text DEFAULT 'None';
            INSERT INTO document_type_fields(document_type_id,field_id,field_key,field_type) VALUES(@type,@field,'notes',@kind);
            """);
        schema.Parameters.AddWithValue("type",f.Type);schema.Parameters.AddWithValue("field",id);schema.Parameters.AddWithValue("kind",kind);await schema.ExecuteNonQueryAsync();return id;
    }
    private static async Task SaveGraph(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,Func<WorkflowExternalRequestSetup,WorkflowExternalRequestSetup> change)
    {
        var node=f.Graph.Nodes.Single(node=>node.NodeKey=="collect");WorkflowExternalRequestSetupPolicy.TryRead(node,out var setup);
        node=node with {Configuration=new Dictionary<string,string>{{WorkflowExternalRequestSetupPolicy.ConfigurationKey,JsonSerializer.Serialize(change(setup!),Json)}}};
        f.Graph=f.Graph with {Nodes=f.Graph.Nodes.Select(old=>old.NodeId==node.NodeId?node:old).ToArray()};
        await using var save=f.Data.CreateCommand("UPDATE workflow_versions SET graph_json=@graph");save.Parameters.AddWithValue("graph",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(f.Graph,Json));await save.ExecuteNonQueryAsync();
    }

    private static async Task Prepare(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,string verification="Verified")
    {
        var collect=f.Graph.Nodes.Single(node=>node.NodeKey=="collect");var failure=f.Graph.Nodes.Single(node=>node.NodeKey=="attention");
        var setup=new WorkflowExternalRequestSetup(1,new("FixedEmail","supplier@example.test",null),f.Graph.Requirements!.Lists[0].Items.Select(item=>item.RequirementId).ToArray(),
            new(false,false,true,true),"Supply the requested information.",true,24,2,168,new("Users",Guid.Parse("11111111-1111-1111-1111-111111111111"),null));
        collect=collect with {NodeType=WorkflowNodeType.ExternalRequest,Configuration=new Dictionary<string,string>{{WorkflowExternalRequestSetupPolicy.ConfigurationKey,JsonSerializer.Serialize(setup,Json)}}};
        f.Graph=f.Graph with {Nodes=f.Graph.Nodes.Select(node=>node.NodeId==collect.NodeId?collect:node).ToArray(),
            Edges=f.Graph.Edges.Select(edge=>edge.SourceNodeId==collect.NodeId?edge with {Label="Completed"}:edge).Append(new(Guid.NewGuid(),collect.NodeId,failure.NodeId,"Cannot continue","default")).ToArray()};
        await using var seed=f.Data.CreateCommand("""
            UPDATE workflow_versions SET graph_json=@graph;
            INSERT INTO workflow_document_participants(participant_id,tenant_id,document_id,role_code,role_name,participant_type,display_name,preferred_channel,verification_status,consent_status,source_type,created_by,updated_by)
            VALUES (@participant,@tenant,@document,'supplier','Supplier','Person','Test supplier','Email',@verification,'NotRequired','Api','test','test');
            INSERT INTO workflow_participant_contact_points(contact_point_id,tenant_id,participant_id,channel,normalized_value,value_hash,is_primary,verification_status)
            VALUES (@contact,@tenant,@participant,'Email','supplier@example.test',repeat('a',64),true,@verification);
            """);
        seed.Parameters.AddWithValue("graph",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(f.Graph,Json));seed.Parameters.AddWithValue("participant",Guid.NewGuid());seed.Parameters.AddWithValue("contact",Guid.NewGuid());
        seed.Parameters.AddWithValue("tenant",f.Tenant);seed.Parameters.AddWithValue("document",f.Document);seed.Parameters.AddWithValue("verification",verification);await seed.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Reminders_stop_at_the_cap_then_the_existing_deadline_processor_closes_the_request()
    {
        await using var f=await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync();if(f is null)return;
        await Prepare(f);var runtime=new PostgreSqlWorkflowRuntimeRepository(f.Data,new TestProtector());var work=new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector());
        await Start(f,runtime);
        for(var attempt=0;attempt<2;attempt++)
        {
            await using(var due=f.Data.CreateCommand("UPDATE workflow_external_requests SET next_reminder_at=now()-interval '1 minute'"))await due.ExecuteNonQueryAsync();
            await work.ProcessExternalRequestsAsync(100);
        }
        await work.ProcessExternalRequestsAsync(100);
        Assert.Equal(2,await Scalar(f,"SELECT reminder_count FROM workflow_external_requests"));
        Assert.Equal(DBNull.Value,await Scalar(f,"SELECT next_reminder_at FROM workflow_external_requests"));
        Assert.Equal(3L,await Scalar(f,"SELECT count(*) FROM workflow_communication_deliveries")); // initial plus two, never a third reminder
        await using(var deadline=f.Data.CreateCommand("UPDATE workflow_external_requests SET due_at=now()-interval '1 minute'"))await deadline.ExecuteNonQueryAsync();
        await work.ProcessExternalRequestsAsync(100);await Tick(f,runtime);
        Assert.Equal("NoResponse",await Scalar(f,"SELECT state FROM workflow_external_requests"));
        Assert.Equal(1L,await Scalar(f,"SELECT count(*) FROM notification_events WHERE event_type='WorkflowExternalRequestNeedsAttention'"));
    }
    private static async Task<WorkflowInstance> Start(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,PostgreSqlWorkflowRuntimeRepository runtime)
        => (await runtime.StartForDocumentAsync(new(f.Tenant,f.Room,f.Document,"External request test",f.Type,"collector",WorkflowStartSource.DocumentCreated)))!;
    private static async Task<string> Token(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,bool verify=true)
    {
        var token=(string)(await Scalar(f,"SELECT protected_capability FROM workflow_external_requests ORDER BY created_at DESC LIMIT 1"))!;
        if(verify)await new PostgreSqlUnifiedDocumentWorkflowRepository(f.Data,new TestProtector()).VerifyExternalRequestRecipientAsync(token);
        return token;
    }
    private static async Task<object?> Scalar(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,string sql){await using var command=f.Data.CreateCommand(sql);return await command.ExecuteScalarAsync();}
    private static async Task Tick(WorkflowRequirementRuntimePostgreSqlTests.Fixture f,PostgreSqlWorkflowRuntimeRepository runtime)
    {
        await using(var due=f.Data.CreateCommand("UPDATE workflow_scheduled_actions SET due_at=now()-interval '1 minute',available_at=now() WHERE status='Pending'"))await due.ExecuteNonQueryAsync();
        var result=await runtime.ProcessDueActionsAsync("external-request-test",100);
        if(result.Failed>0)throw new Exception((string?)await Scalar(f,"SELECT last_error FROM workflow_scheduled_actions WHERE last_error IS NOT NULL LIMIT 1"));
    }
}
