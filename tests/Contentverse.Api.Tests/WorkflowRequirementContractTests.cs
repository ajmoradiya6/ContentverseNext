using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Workflows;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class WorkflowRequirementContractTests
{
    [Fact]
    public void Background_confirmation_request_carries_evidence_and_concurrency_without_actor_override()
    {
        var request=new WorkflowRuntimeEndpoints.BackgroundResultRequest("Integration",Guid.NewGuid(),"Succeeded","Checked provider reference ABC123",9);
        var restored=JsonSerializer.Deserialize<WorkflowRuntimeEndpoints.BackgroundResultRequest>(JsonSerializer.Serialize(request,Json),Json)!;
        Assert.Equal(request,restored);
        Assert.DoesNotContain(typeof(WorkflowRuntimeEndpoints.BackgroundResultRequest).GetProperties(),p=>p.Name is "TenantId" or "ActorUserId");
        WorkflowBackgroundResolutionPolicy.Validate(restored.JobKind,restored.ConfirmedOutcome,restored.Evidence);
    }
    [Fact]
    public void Repeat_preset_preserves_stable_field_ids_and_authenticated_save_ownership()
    {
        var setup=new WorkflowRepeatConditionSetup(1,"Date",Field:new(Guid.NewGuid(),Guid.NewGuid()),Operator:"OnOrBeforeNow");
        var node=new WorkflowNodeDefinition(Guid.NewGuid(),"check","Has the date arrived?",WorkflowNodeType.RepeatUntil,0,0,
            new Dictionary<string,string> { [WorkflowRepeatConditionPolicy.Key]=JsonSerializer.Serialize(setup,Json),["successCondition"]=WorkflowRepeatConditionPolicy.Compile(setup),[WorkflowAutomaticDeadlinePolicy.Key]="1" });
        var request=new WorkflowEndpoints.SaveWorkflowRequest("check","Check",null,WorkflowRoomScope.AllRooms,[],new([node],[]),17);
        var restored=JsonSerializer.Deserialize<WorkflowEndpoints.SaveWorkflowRequest>(JsonSerializer.Serialize(request,Json),Json)!;
        var command=restored.ToCommand(Guid.NewGuid(),"authenticated-tenant","authenticated-user");
        Assert.Equal("authenticated-tenant",command.TenantId);Assert.Equal(17,command.ExpectedRowVersion);
        Assert.True(WorkflowRepeatConditionPolicy.TryRead(command.Graph.Nodes[0],out var saved));Assert.Equal(setup,saved);
        Assert.True(WorkflowAutomaticDeadlinePolicy.Enabled(command.Graph.Nodes[0]));
        Assert.Empty(WorkflowRepeatConditionPolicy.Validate(command.Graph));
    }
    [Fact]
    public void Internal_work_card_round_trips_through_existing_save_contract_with_authenticated_ownership()
    {
        var node = new WorkflowNodeDefinition(Guid.NewGuid(), "work", "Complete work", WorkflowNodeType.HumanTask, 0, 0,
            new Dictionary<string,string> { ["assignmentMode"]="Users", ["participantUserIds"]=Guid.NewGuid().ToString(), ["taskInstructions"]="Check the reference." });
        var block = new WorkflowBlockInstance(Guid.NewGuid(), "internal-work", 1, "Internal work", [node.NodeId], node.NodeId, [node.NodeId], new Dictionary<string,string> { ["mode"]="Task" });
        var graph = new WorkflowGraphDefinition([node], []) { Authoring = new(1, [], [block], new Dictionary<string,string>()) };
        var request = new WorkflowEndpoints.SaveWorkflowRequest("work", "Work", null, WorkflowRoomScope.AllRooms, [], graph, 9);
        var restored = JsonSerializer.Deserialize<WorkflowEndpoints.SaveWorkflowRequest>(JsonSerializer.Serialize(request,Json),Json)!;
        var command = restored.ToCommand(Guid.NewGuid(),"authenticated-tenant","authenticated-user");
        Assert.Equal("authenticated-tenant",command.TenantId);
        Assert.Equal(9,command.ExpectedRowVersion);
        Assert.Equal(node.NodeId,command.Graph.Authoring!.Blocks[0].EntryNodeId);
        Assert.Equal("Check the reference.",command.Graph.Nodes[0].Configuration["taskInstructions"]);
        Assert.Empty(WorkflowInternalWorkPolicy.Validate(command.Graph));
    }
    [Fact]
    public void Combined_external_setup_round_trips_in_the_existing_authenticated_save_contract()
    {
        var setup = new WorkflowExternalRequestSetup(1, new("FixedEmail","supplier@example.com",null), [Guid.NewGuid()],
            new(false,true,false,false), "Provide requested items", false, 48, 0, 168, new("Users",Guid.NewGuid(),null));
        var node = new WorkflowNodeDefinition(Guid.NewGuid(),"request","Request documents",WorkflowNodeType.ExternalRequest,0,0,
            new Dictionary<string,string>{{WorkflowExternalRequestSetupPolicy.ConfigurationKey,JsonSerializer.Serialize(setup,Json)}});
        var request = new WorkflowEndpoints.SaveWorkflowRequest("request","Request",null,WorkflowRoomScope.AllRooms,[],new([node],[]),12);
        var restored = JsonSerializer.Deserialize<WorkflowEndpoints.SaveWorkflowRequest>(JsonSerializer.Serialize(request,Json),Json)!;
        var command = restored.ToCommand(Guid.NewGuid(),"authenticated-tenant","authenticated-user");
        Assert.Equal(12,command.ExpectedRowVersion);
        Assert.Equal("authenticated-tenant",command.TenantId);
        Assert.True(WorkflowExternalRequestSetupPolicy.TryRead(command.Graph.Nodes[0],out var persisted));
        Assert.Equal(setup.ExceptionOwner.UserId,persisted!.ExceptionOwner.UserId);
        Assert.Contains(WorkflowRequirementValidator.ExecutionErrors(command.Graph),e=>e.Code=="WorkflowExternalSetupInvalid"); // Missing checklist must still fail closed.
    }
    [Fact]
    public void Progress_action_contract_has_no_caller_supplied_tenant_or_identity_and_requires_explicit_action()
    {
        var request=new WorkflowRuntimeEndpoints.UpdateRequirementRequest(WorkflowRequirementAction.Accept,null,null,null,3,5,9);
        var json=JsonSerializer.Serialize(request,Json);
        Assert.DoesNotContain("tenant",json,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("actor",json,StringComparison.OrdinalIgnoreCase);
        var restored=JsonSerializer.Deserialize<WorkflowRuntimeEndpoints.UpdateRequirementRequest>(json,Json)!;
        Assert.Equal(9,restored.DocumentRowVersion);
        Assert.Equal(5,restored.TaskRowVersion);
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<WorkflowRuntimeEndpoints.UpdateRequirementRequest>("{\"rowVersion\":3}",Json));
    }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void Public_combined_items_expose_no_recipient_field_mapping_or_permission_snapshot()
    {
        var item=new WorkflowExternalRequestedItem(Guid.NewGuid(),"Delivery receipt",WorkflowRequirementKind.Document,true,"Upload a legible copy",false);
        var json=JsonSerializer.Serialize(item,Json);
        Assert.Contains("\"kind\":\"Document\"",json);
        Assert.DoesNotContain("tenant",json,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("recipient",json,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fieldId",json,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("permissions",json,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Invitation_verification_flag_is_additive_and_legacy_public_views_keep_their_shape()
    {
        var view=new WorkflowExternalRequestPublicView(Guid.NewGuid(),WorkflowExternalRequestKind.Information,WorkflowExternalRequestState.Viewed,
            "VerifyRecipient",null,0,0,DateTimeOffset.UtcNow.AddDays(2),DateTimeOffset.UtcNow.AddDays(3),null,[]);
        Assert.DoesNotContain("verificationRequired",JsonSerializer.Serialize(view,Json));
        var json=JsonSerializer.Serialize(view with {VerificationRequired=true},Json);
        Assert.Contains("\"verificationRequired\":true",json);Assert.DoesNotContain("recipientContact",json);Assert.DoesNotContain("valueHash",json);
    }

    [Fact]
    public void Save_request_keeps_local_requirements_and_uses_authenticated_tenant()
    {
        var listId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var request = new WorkflowEndpoints.SaveWorkflowRequest("simple", "Simple", null,
            WorkflowRoomScope.AllRooms, [], new([], [])
            {
                Requirements = new(1, [new(listId, "Confirm details",
                    [new(itemId, "Confirm address", WorkflowRequirementKind.Confirmation, true, WorkflowRequirementCompletion.Accepted)])], [])
            }, 7);
        var json = JsonSerializer.Serialize(request, Json);
        var restored = JsonSerializer.Deserialize<WorkflowEndpoints.SaveWorkflowRequest>(json, Json)!;
        var command = restored.ToCommand(Guid.NewGuid(), "authenticated-tenant", "authenticated-user");
        Assert.Equal("authenticated-tenant", command.TenantId);
        Assert.Equal("authenticated-user", command.ChangedBy);
        Assert.Equal(7, command.ExpectedRowVersion);
        Assert.Equal(listId, Assert.Single(command.Graph.Requirements!.Lists).ListId);
        Assert.Contains("\"kind\":\"Confirmation\"", json);
        Assert.Contains("\"completion\":\"Accepted\"", json);
    }

    [Theory]
    [InlineData("kind")]
    [InlineData("completion")]
    [InlineData("required")]
    public void Omitted_policy_cannot_silently_default(string property)
    {
        var item = new WorkflowRequirementDefinition(Guid.NewGuid(), "Invoice", WorkflowRequirementKind.Document, true, WorkflowRequirementCompletion.Accepted);
        var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(item, Json), Json)!;
        fields.Remove(property);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WorkflowRequirementDefinition>(JsonSerializer.Serialize(fields, Json), Json));
    }

    [Fact]
    public void Legacy_requests_do_not_gain_requirement_properties()
    {
        var request = new WorkflowEndpoints.SaveWorkflowRequest("simple", "Simple", null, WorkflowRoomScope.AllRooms, [], new([], []), null);
        Assert.DoesNotContain("requirements", JsonSerializer.Serialize(request, Json));
    }

    [Fact]
    public void Business_answer_contract_round_trips_without_execution_success_defaults()
    {
        var nodeId=Guid.NewGuid();
        var preset=new WorkflowRepeatConditionSetup(3,"IntegrationResult",Value:"BusinessRejected",IntegrationNodeId:nodeId);
        var restored=JsonSerializer.Deserialize<WorkflowRepeatConditionSetup>(JsonSerializer.Serialize(preset,Json),Json)!;
        Assert.Equal(preset,restored);Assert.Equal(nodeId,restored.IntegrationNodeId);
        var mapping=new WorkflowBusinessResultMapping(1,"decision","approved","declined");
        Assert.True(WorkflowBusinessResultPolicy.TryRead(JsonSerializer.Serialize(mapping,Json),out var result));
        Assert.Equal(mapping,result);
        Assert.Equal("Unknown",WorkflowBusinessResultPolicy.ReadSnapshot("Succeeded",null));
    }

    [Fact]
    public void Connector_job_contract_exposes_iteration_separately_from_delivery_attempt()
    {
        var job=new IntegrationEndpoints.WorkflowConnectorJobResponse(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),1,
            "IntegrationAction","read.status",JsonSerializer.SerializeToElement(new {}),2,5,DateTimeOffset.UtcNow.AddMinutes(1),3);
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(job,Json));
        Assert.Equal(3,json.RootElement.GetProperty("iterationNumber").GetInt32());
        Assert.Equal(2,json.RootElement.GetProperty("attempt").GetInt32());
    }

    [Fact]
    public void Catalog_contract_uses_named_types_and_human_readable_choices()
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(WorkflowRequirementCatalog.All, Json));
        Assert.Equal(8, json.RootElement.GetArrayLength());
        foreach (var type in json.RootElement.EnumerateArray())
        {
            Assert.Equal(JsonValueKind.String, type.GetProperty("kind").ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(type.GetProperty("label").GetString()));
            Assert.True(type.GetProperty("completionRules").GetArrayLength() > 0);
        }
    }
}
