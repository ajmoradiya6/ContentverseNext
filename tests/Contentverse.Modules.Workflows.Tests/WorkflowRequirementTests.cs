using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowRequirementTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void Requirements_are_optional_and_legacy_json_is_unchanged()
    {
        var graph = Graph();
        var json = JsonSerializer.Serialize(graph, Json);
        Assert.DoesNotContain("requirements", json);
        var restored = JsonSerializer.Deserialize<WorkflowGraphDefinition>(json, Json)!;
        Assert.Null(restored.Requirements);
        Assert.Empty(WorkflowRequirementValidator.Validate(restored));
        Assert.Empty(WorkflowRequirementValidator.ExecutionErrors(restored));
        Assert.True(WorkflowSimulator.Simulate(new(restored, new Dictionary<string, string?>())).Completed);
    }

    [Fact]
    public void Normal_versioned_graph_round_trips_lists_and_stable_field_ids()
    {
        var field = new WorkflowRequirementField(Guid.NewGuid(), Guid.NewGuid());
        var graph = WithItem(Item() with { Kind = WorkflowRequirementKind.InformationUpdate, Field = field });
        var restored = JsonSerializer.Deserialize<WorkflowGraphDefinition>(JsonSerializer.Serialize(graph, Json), Json)!;
        Assert.Equal(1, restored.Requirements!.Version);
        var item = Assert.Single(Assert.Single(restored.Requirements.Lists).Items);
        Assert.Equal(field, item.Field);
        Assert.Equal(graph.Requirements!.Lists[0].Items[0].RequirementId, item.RequirementId);
        Assert.Empty(WorkflowRequirementValidator.Validate(restored));
    }

    [Fact]
    public void Lists_and_items_are_local_to_the_containing_workflow()
    {
        var first = WithItem(Item());
        var second = WithItem(Item());
        second = second with { Requirements = second.Requirements! with
        {
            Bindings = [new(second.Nodes[1].NodeId, first.Requirements!.Lists[0].ListId,
                [first.Requirements.Lists[0].Items[0].RequirementId], WorkflowRequirementBindingPurpose.Check)]
        } };
        Assert.Contains(WorkflowRequirementValidator.Validate(second), error => error.Code == "RequirementBindingListUnavailable");
        Assert.Contains(WorkflowRequirementValidator.Validate(second), error => error.Code == "RequirementBindingItemsInvalid");
    }

    [Fact]
    public void Unavailable_or_other_tenant_fields_fail_without_disclosing_details()
    {
        var field = new WorkflowRequirementField(Guid.NewGuid(), Guid.NewGuid());
        var graph = WithItem(Item() with { Kind = WorkflowRequirementKind.InformationUpdate, Field = field });
        var error = Assert.Single(WorkflowRequirementValidator.ValidateFields(graph, new HashSet<WorkflowRequirementField>()));
        Assert.Equal("RequirementFieldUnavailable", error.Code);
        Assert.Equal("graph.requirements.lists[0].items[0].field", error.Path);
        Assert.DoesNotContain(field.DocumentTypeId.ToString(), error.Message);
        Assert.Empty(WorkflowRequirementValidator.ValidateFields(graph, new HashSet<WorkflowRequirementField> { field }));
    }

    [Fact]
    public void Unknown_version_and_missing_collections_fail_cleanly()
    {
        var graph = Graph() with { Requirements = new(99, null!, null!) };
        Assert.Contains(WorkflowRequirementValidator.Validate(graph), error => error.Code == "RequirementVersionUnsupported");
        Assert.Contains(WorkflowRequirementValidator.Validate(graph), error => error.Code == "RequirementCollectionsRequired");
        Assert.NotEmpty(WorkflowRequirementValidator.ExecutionErrors(graph));
    }

    [Fact]
    public void Null_entries_and_invalid_enums_are_rejected_without_throwing()
    {
        var graph = WithItem(Item() with { Kind = (WorkflowRequirementKind)999 });
        graph = graph with { Requirements = graph.Requirements! with
        {
            Lists = [null!, graph.Requirements.Lists[0] with { Items = [null!, graph.Requirements.Lists[0].Items[0]] }],
            Bindings = [null!]
        } };
        var errors = WorkflowRequirementValidator.Validate(graph);
        Assert.Contains(errors, error => error.Code == "RequirementListRequired");
        Assert.Contains(errors, error => error.Code == "RequirementItemRequired");
        Assert.Contains(errors, error => error.Code == "RequirementKindInvalid");
        Assert.Contains(errors, error => error.Code == "RequirementBindingRequired");
    }

    [Fact]
    public void Duplicate_ids_and_removed_node_references_are_rejected()
    {
        var graph = WithItem(Item());
        var list = graph.Requirements!.Lists[0] with { BeforeNodeId = Guid.NewGuid() };
        graph = graph with { Requirements = graph.Requirements with { Lists = [list, list] } };
        var errors = WorkflowRequirementValidator.Validate(graph);
        Assert.Contains(errors, error => error.Code == "RequirementListIdInvalid");
        Assert.Contains(errors, error => error.Code == "RequirementIdInvalid");
        Assert.Contains(errors, error => error.Code == "RequirementStageUnavailable");
    }

    [Fact]
    public void Removed_item_cannot_remain_in_a_step_selection()
    {
        var graph = WithItem(Item());
        graph = graph with { Requirements = graph.Requirements! with
        {
            Bindings = [new(graph.Nodes[1].NodeId, graph.Requirements.Lists[0].ListId, [Guid.NewGuid()], WorkflowRequirementBindingPurpose.Fulfil)]
        } };
        Assert.Contains(WorkflowRequirementValidator.Validate(graph), error => error.Code == "RequirementBindingItemsInvalid");
    }

    [Theory]
    [InlineData(21, 1)]
    [InlineData(5, 50)]
    public void Overall_complexity_is_bounded(int lists, int items)
    {
        var graph = Graph() with { Requirements = new(1,
            Enumerable.Range(0, lists).Select(_ => new WorkflowRequirementList(Guid.NewGuid(), "Stage",
                Enumerable.Range(0, items).Select(_ => Item()).ToArray())).ToArray(), []) };
        Assert.Contains(WorkflowRequirementValidator.Validate(graph), error => error.Code == "RequirementLimitExceeded");
    }

    [Fact]
    public void Empty_and_oversized_lists_have_friendly_errors()
    {
        var graph = WithItem(Item());
        foreach (var items in new[] { Array.Empty<WorkflowRequirementDefinition>(), Enumerable.Range(0, 51).Select(_ => Item()).ToArray() })
        {
            var changed = graph with { Requirements = graph.Requirements! with { Lists = [graph.Requirements.Lists[0] with { Items = items }] } };
            Assert.Contains(WorkflowRequirementValidator.Validate(changed), error => error.Code == "RequirementItemsInvalid");
        }
    }

    [Theory]
    [InlineData(WorkflowRequirementKind.Approval, WorkflowRequirementCompletion.Submitted)]
    [InlineData(WorkflowRequirementKind.Signature, WorkflowRequirementCompletion.Accepted)]
    [InlineData(WorkflowRequirementKind.IntegrationResult, WorkflowRequirementCompletion.Completed)]
    [InlineData(WorkflowRequirementKind.Document, WorkflowRequirementCompletion.Succeeded)]
    public void Submission_cannot_impersonate_approval_or_a_system_result(WorkflowRequirementKind kind, WorkflowRequirementCompletion completion)
    {
        Assert.Contains(WorkflowRequirementValidator.Validate(WithItem(Item() with { Kind = kind, Completion = completion })), error => error.Code == "RequirementCompletionInvalid");
    }

    [Fact]
    public void Catalog_has_all_eight_generic_types_and_only_supported_completion_rules()
    {
        Assert.Equal(Enum.GetValues<WorkflowRequirementKind>().Length, WorkflowRequirementCatalog.All.Count);
        foreach (var option in WorkflowRequirementCatalog.All)
            foreach (var completion in option.CompletionRules)
            {
                var item = Item() with { Kind = option.Kind, Completion = completion };
                var graph = WithItem(item);
                if (option.Kind == WorkflowRequirementKind.InformationUpdate)
                    graph = WithItem(item with { Field = new(Guid.NewGuid(), Guid.NewGuid()) });
                if (option.Kind is WorkflowRequirementKind.Signature or WorkflowRequirementKind.IntegrationResult)
                {
                    var source = graph.Nodes[1] with { NodeType = option.Kind == WorkflowRequirementKind.Signature ? WorkflowNodeType.RequestSignature : WorkflowNodeType.IntegrationAction };
                    graph = graph with
                    {
                        Nodes = [graph.Nodes[0], source, graph.Nodes[2]],
                        Requirements = graph.Requirements! with { Lists = [graph.Requirements.Lists[0] with { Items = [item with { SourceNodeId = source.NodeId }] }] }
                    };
                }
                Assert.Empty(WorkflowRequirementValidator.Validate(graph));
            }
    }

    [Fact]
    public void Unbound_checklist_drafts_save_structurally_but_cannot_activate_or_simulate()
    {
        var graph = WithItem(Item());
        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(graph)));
        Assert.Contains(WorkflowRequirementValidator.ExecutionErrors(graph), error => error.Code == "RequirementFulfillerRequired");
        var simulation = WorkflowSimulator.Simulate(new(graph, new Dictionary<string, string?>()));
        Assert.False(simulation.Completed);
        Assert.Empty(simulation.Steps);
        Assert.Contains(simulation.Problems, message => message.Contains("Choose exactly one collection step"));
    }

    [Fact]
    public void Removing_all_checklists_restores_normal_execution_eligibility()
    {
        var graph = Graph() with { Requirements = new(1, [], []) };
        Assert.Empty(WorkflowRequirementValidator.ExecutionErrors(graph));
        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(graph)));
    }

    [Fact]
    public void Graph_validator_returns_requirement_setting_paths()
    {
        var graph = WithItem(Item() with { Name = "" });
        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(graph)), error => error.Code == "RequirementNameRequired" && error.Path == "graph.requirements.lists[0].items[0].name");
    }

    private static WorkflowRequirementDefinition Item() => new(Guid.NewGuid(), "Confirm delivery address", WorkflowRequirementKind.Confirmation, true, WorkflowRequirementCompletion.Accepted);
    private static WorkflowGraphDefinition WithItem(WorkflowRequirementDefinition item) => Graph() with { Requirements = new(1, [new(Guid.NewGuid(), "Delivery review", [item])], []) };
    private static SaveWorkflowCommand Command(WorkflowGraphDefinition graph) => new(null, "tenant-a", "requirements-test", "Requirements test", null, WorkflowRoomScope.AllRooms, [], graph, null, "tester");
    private static WorkflowGraphDefinition Graph()
    {
        var start = new WorkflowNodeDefinition(Guid.NewGuid(), "start", "Start", WorkflowNodeType.Start, 0, 0, new Dictionary<string, string>());
        var task = new WorkflowNodeDefinition(Guid.NewGuid(), "task", "Review", WorkflowNodeType.HumanTask, 100, 0, new Dictionary<string, string> { ["assignmentMode"] = "Initiator" });
        var end = new WorkflowNodeDefinition(Guid.NewGuid(), "end", "End", WorkflowNodeType.End, 200, 0, new Dictionary<string, string>());
        return new([start, task, end], [new(Guid.NewGuid(), start.NodeId, task.NodeId, null, null), new(Guid.NewGuid(), task.NodeId, end.NodeId, null, null)]);
    }
}
