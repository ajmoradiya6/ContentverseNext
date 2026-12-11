using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowExternalRequestSetupTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly Guid ItemId = Guid.NewGuid();

    [Fact]
    public void Configured_request_is_normal_graph_json_with_stable_requirement_and_owner_ids()
    {
        var setup = Setup();
        var graph = Graph(setup);
        var restored = JsonSerializer.Deserialize<WorkflowGraphDefinition>(JsonSerializer.Serialize(graph, Json), Json)!;
        Assert.True(WorkflowExternalRequestSetupPolicy.TryRead(restored.Nodes[0], out var read));
        Assert.Equal(setup.ExceptionOwner.UserId, read!.ExceptionOwner.UserId);
        Assert.Equal(ItemId, Assert.Single(read.RequirementIds));
        Assert.Empty(WorkflowExternalRequestSetupPolicy.Validate(restored, restored.Nodes[0]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("name <supplier@example.com>")]
    [InlineData("a@example.com,b@example.com")]
    [InlineData("a@example.com\r\nbcc: b@example.com")]
    public void Recipient_requires_one_plain_valid_address(string email)
        => Assert.Contains(Errors(Setup() with { Recipient = new("FixedEmail", email, null) }), e => e.Path.EndsWith("recipient.email"));

    [Fact]
    public void Recipient_field_and_fixed_address_are_mutually_exclusive()
    {
        var field = new WorkflowRequirementField(Guid.NewGuid(), Guid.NewGuid());
        Assert.Empty(Errors(Setup() with { Recipient = new("DocumentField", null, field) }));
        Assert.Contains(Errors(Setup() with { Recipient = new("DocumentField", "a@example.com", field) }), e => e.Path.EndsWith("recipient.email"));
        Assert.Contains(Errors(Setup() with { Recipient = new("DocumentField", null, field with { FieldId = Guid.Empty }) }), e => e.Path.EndsWith("recipient.field"));
    }

    [Theory]
    [InlineData(0, 24, 168)]
    [InlineData(21, 24, 168)]
    [InlineData(3, 0, 168)]
    [InlineData(3, 168, 168)]
    [InlineData(3, 24, 2161)]
    public void Reminder_and_deadline_limits_are_bounded(int reminders, int interval, int deadline)
        => Assert.NotEmpty(Errors(Setup() with { RemindersEnabled = true, MaximumReminders = reminders, ReminderIntervalHours = interval, DeadlineHours = deadline }));

    [Fact]
    public void Disabled_reminders_require_zero_attempts()
        => Assert.Contains(Errors(Setup() with { MaximumReminders = 1 }), e => e.Path.EndsWith("maximumReminders"));

    [Fact]
    public void Permission_is_explicit_and_cannot_enable_approval_or_signing()
    {
        Assert.Contains(Errors(Setup() with { Permissions = new(false, false, false, false) }), e => e.Path.EndsWith("permissions"));
        var all = new WorkflowExternalRequestPermissions(true, true, true, true);
        Assert.False(WorkflowExternalRequestSetupPolicy.Allows(all, WorkflowRequirementKind.Approval));
        Assert.False(WorkflowExternalRequestSetupPolicy.Allows(all, WorkflowRequirementKind.Signature));
    }

    [Fact]
    public void Missing_or_duplicate_requirement_binding_is_not_silently_accepted()
    {
        Assert.NotEmpty(Errors(Setup() with { RequirementIds = [ItemId, ItemId] }));
        var graph = Graph(Setup());
        graph = graph with { Requirements = graph.Requirements! with { Bindings = [] } };
        Assert.Contains(WorkflowExternalRequestSetupPolicy.Validate(graph, graph.Nodes[0]), e => e.Message.Contains("collection step"));
    }

    [Fact]
    public void Owner_requires_stable_user_or_group_and_not_both()
    {
        Assert.NotEmpty(Errors(Setup() with { ExceptionOwner = new("Users", null, null) }));
        Assert.NotEmpty(Errors(Setup() with { ExceptionOwner = new("Users", Guid.NewGuid(), Guid.NewGuid()) }));
        Assert.Empty(Errors(Setup() with { ExceptionOwner = new("Group", null, Guid.NewGuid()) }));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("not json")]
    public void Incomplete_contracts_produce_a_friendly_setting_path(string json)
    {
        var graph = Graph(Setup());
        var node = graph.Nodes[0] with { Configuration = new Dictionary<string, string> { [WorkflowExternalRequestSetupPolicy.ConfigurationKey] = json } };
        Assert.Contains(WorkflowExternalRequestSetupPolicy.Validate(graph, node), e => e.Path.Contains("externalRequestSetupJson") && e.Message.Contains("Complete"));
    }

    [Fact]
    public void Unknown_settings_and_future_versions_are_rejected()
    {
        Assert.NotEmpty(Errors(Setup() with { Version = 2 }));
        var graph = Graph(Setup());
        var json = JsonSerializer.Serialize(Setup(), Json);
        var node = graph.Nodes[0] with { Configuration = new Dictionary<string,string> { [WorkflowExternalRequestSetupPolicy.ConfigurationKey] = json[..^1]+",\"allowDelete\":true}" } };
        Assert.False(WorkflowExternalRequestSetupPolicy.TryRead(node, out _));
    }

    [Fact]
    public void Combined_setup_is_executable_but_missing_requirements_still_fail_closed()
    {
        var graph = Graph(Setup());
        Assert.Empty(WorkflowRequirementValidator.ExecutionErrors(graph));
        Assert.Contains(WorkflowRequirementValidator.ExecutionErrors(graph with { Requirements = null }), e => e.Code == "WorkflowExternalSetupInvalid");
        var legacy = graph with { Requirements = null, Nodes = [graph.Nodes[0] with { Configuration = new Dictionary<string,string>() }] };
        Assert.DoesNotContain(WorkflowRequirementValidator.ExecutionErrors(legacy), e => e.Code == "ExternalRequestSetupDraftOnly");
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("NoResponse")]
    [InlineData("DeliveryFailed")]
    [InlineData("Expired")]
    [InlineData("Revoked")]
    public void Fully_connected_configured_graph_simulates_every_route_without_external_actions(string outcome)
    {
        var graph = Graph(Setup());
        var request = graph.Nodes[0];
        var start = new WorkflowNodeDefinition(Guid.NewGuid(),"start","Start",WorkflowNodeType.Start,0,0,new Dictionary<string,string>());
        var end = new WorkflowNodeDefinition(Guid.NewGuid(),"end","Finish",WorkflowNodeType.End,300,0,new Dictionary<string,string>());
        var failure = end with { NodeId = Guid.NewGuid(), NodeKey = "failure", Name = "Needs attention", Configuration = new Dictionary<string,string>{{"finalOutcome","Rejected"}} };
        graph = graph with { Nodes = [start,request,end,failure], Edges = [
            new(Guid.NewGuid(),start.NodeId,request.NodeId,null,null),
            new(Guid.NewGuid(),request.NodeId,end.NodeId,"Completed","Completed"),
            new(Guid.NewGuid(),request.NodeId,failure.NodeId,"Needs attention","default")] };
        var command = new SaveWorkflowCommand(null,"tenant-a","configured-request","Configured request",null,WorkflowRoomScope.AllRooms,[],graph,null,"tester");
        Assert.Empty(WorkflowDefinitionValidator.Validate(command));
        var simulation = WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?>{{"external.external.outcome",outcome}}));
        Assert.True(simulation.Completed, string.Join(";",simulation.Problems));
        Assert.Equal(outcome=="Completed"?end.NodeId:failure.NodeId,simulation.Steps[^1].NodeId);
        Assert.Contains(simulation.Steps,step=>step.Detail.Contains("No request is sent"));
    }

    private static IReadOnlyList<WorkflowValidationError> Errors(WorkflowExternalRequestSetup setup)
    {
        var graph = Graph(setup);
        return WorkflowExternalRequestSetupPolicy.Validate(graph, graph.Nodes[0]);
    }
    private static WorkflowExternalRequestSetup Setup() => new(1, new("FixedEmail", "supplier@example.com", null), [ItemId], new(false, true, false, false), "Provide the delivery receipt.", false, 48, 0, 168, new("Users", Guid.NewGuid(), null));
    private static WorkflowGraphDefinition Graph(WorkflowExternalRequestSetup setup)
    {
        var node = new WorkflowNodeDefinition(Guid.NewGuid(), "external", "Request delivery information", WorkflowNodeType.ExternalRequest, 0, 0,
            new Dictionary<string, string> { [WorkflowExternalRequestSetupPolicy.ConfigurationKey] = JsonSerializer.Serialize(setup, Json) });
        var list = new WorkflowRequirementList(Guid.NewGuid(), "Delivery information", [new(ItemId, "Delivery receipt", WorkflowRequirementKind.Document, true, WorkflowRequirementCompletion.Submitted)]);
        return new([node], []) { Requirements = new(1, [list], [new(node.NodeId, list.ListId, [ItemId], WorkflowRequirementBindingPurpose.Fulfil)]) };
    }
}
