using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowInternalWorkTests
{
    [Theory]
    [InlineData("Task")]
    [InlineData("Approval")]
    [InlineData("Both")]
    public void Modes_are_normal_versioned_graphs_with_optional_requirements(string mode)
    {
        var graph = Graph(mode);
        Assert.Empty(WorkflowInternalWorkPolicy.Validate(graph));
        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(graph)));
        Assert.Empty(WorkflowRequirementRuntimeValidator.Validate(graph));
        Assert.Null(graph.Requirements);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        var saved = JsonSerializer.Deserialize<WorkflowGraphDefinition>(JsonSerializer.Serialize(graph, options), options)!;
        Assert.Empty(WorkflowInternalWorkPolicy.Validate(saved));
        Assert.Equal(mode, saved.Authoring!.Blocks[0].Configuration["mode"]);
    }

    [Theory]
    [InlineData("Approved", "approved")]
    [InlineData("Rejected", "rejected")]
    public void Both_simulates_task_then_independent_approval_route(string outcome, string end)
    {
        var graph = Graph("Both");
        var result = WorkflowSimulator.Simulate(new(graph, new Dictionary<string, string?> { ["task.outcome"] = "Completed", ["task.approval.outcome"] = outcome }));
        Assert.True(result.Completed, string.Join("; ", result.Problems));
        Assert.Equal(new[] { "start", "task", "approval", end }, result.Steps.Select(s => s.NodeName));
    }

    [Fact]
    public void Rejects_mismatched_mode_unsupported_version_and_bypassing_the_task()
    {
        var graph = Graph("Both");
        var block = graph.Authoring!.Blocks[0];
        Assert.Contains(WorkflowInternalWorkPolicy.Validate(graph with { Authoring = graph.Authoring with { Blocks = [block with { BlockVersion = 2 }] } }), e => e.Code == "InternalWorkVersionUnsupported");
        Assert.Contains(WorkflowInternalWorkPolicy.Validate(graph with { Authoring = graph.Authoring with { Blocks = [block with { Configuration = new Dictionary<string, string> { ["mode"] = "Task" } }] } }), e => e.Code == "InternalWorkModeInvalid");
        var approval = graph.Nodes.Single(n => n.NodeKey == "approval");
        var invalid = graph with { Edges = graph.Edges.Select(e => e.TargetNodeId == block.EntryNodeId ? e with { TargetNodeId = approval.NodeId } : e).ToArray() };
        Assert.Contains(WorkflowInternalWorkPolicy.Validate(invalid), e => e.Code == "InternalWorkSequenceInvalid");
        Assert.False(WorkflowSimulator.Simulate(new(invalid, new Dictionary<string, string?>())).Completed);
    }

    [Fact]
    public void Instruction_and_order_validation_is_friendly_and_legacy_graph_is_unchanged()
    {
        var graph = Graph("Task");
        var task = graph.Nodes.Single(n => n.NodeType == WorkflowNodeType.HumanTask);
        var invalid = graph with { Nodes = graph.Nodes.Select(n => n.NodeId == task.NodeId ? n with { Configuration = new Dictionary<string, string> { ["taskInstructions"] = new('x', 2001), ["participantSequence"] = "editable-name" } } : n).ToArray() };
        var errors = WorkflowDefinitionValidator.Validate(Command(invalid));
        Assert.Contains(errors, e => e.Code == "TaskInstructionsTooLong");
        Assert.Contains(errors, e => e.Code == "ParticipantSequenceInvalid");
        Assert.Empty(WorkflowInternalWorkPolicy.Validate(graph with { Authoring = null }));
    }

    internal static SaveWorkflowCommand Command(WorkflowGraphDefinition graph) => new(null, "test", "internal-work", "Internal work", null, WorkflowRoomScope.AllRooms, [], graph, null, "tester");
    internal static WorkflowGraphDefinition Graph(string mode = "Both")
    {
        WorkflowNodeDefinition Node(string name, WorkflowNodeType type) => new(Guid.NewGuid(), name, name, type, 0, 0, new Dictionary<string, string>());
        var start = Node("start", WorkflowNodeType.Start);
        var task = Node("task", WorkflowNodeType.HumanTask);
        var approval = Node("approval", WorkflowNodeType.Approval);
        var yes = Node("approved", WorkflowNodeType.End) with { Configuration = new Dictionary<string, string> { ["finalOutcome"] = "Completed" } };
        var no = Node("rejected", WorkflowNodeType.End) with { Configuration = new Dictionary<string, string> { ["finalOutcome"] = "Rejected" } };
        var members = mode switch { "Task" => new[] { task }, "Approval" => [approval], _ => [task, approval] };
        WorkflowEdgeDefinition Edge(WorkflowNodeDefinition source, WorkflowNodeDefinition target, string? label = null) => new(Guid.NewGuid(), source.NodeId, target.NodeId, label, null);
        var edges = new List<WorkflowEdgeDefinition> { Edge(start, members[0]), Edge(members[^1], yes, mode == "Task" ? "Completed" : "Approved") };
        if (mode != "Task") edges.Add(Edge(approval, no, "Rejected"));
        if (mode == "Both") edges.Add(Edge(task, approval, "Completed"));
        return new([start, ..members, yes, ..(mode == "Task" ? Array.Empty<WorkflowNodeDefinition>() : [no])], edges)
        { Authoring = new(1, [], [new(Guid.NewGuid(), "internal-work", 1, "Internal work", members.Select(n => n.NodeId).ToArray(), members[0].NodeId, [members[^1].NodeId], new Dictionary<string, string> { ["mode"] = mode })], new Dictionary<string, string>()) };
    }
}
