using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowBlockTemplateValidatorTests
{
    [Fact]
    public void Accepts_a_connected_customer_owned_block()
    {
        var first = Node("collect");
        var second = Node("review");
        var command = Command([first, second], [Edge(first, second)], first.NodeId, [second.NodeId]);

        Assert.Empty(WorkflowBlockTemplateValidator.Validate(command));
    }

    [Fact]
    public void Rejects_start_end_and_disconnected_steps_with_friendly_errors()
    {
        var first = Node("collect", WorkflowNodeType.Start);
        var orphan = Node("orphan");
        var command = Command([first, orphan], [], first.NodeId, [orphan.NodeId]);

        var errors = WorkflowBlockTemplateValidator.Validate(command);

        Assert.Contains(errors, error => error.Code == "BlockBoundaryNode");
        Assert.Contains(errors, error => error.Code == "BlockDisconnected");
        Assert.Contains(errors, error => error.Code == "BlockCannotExit");
    }

    [Fact]
    public void Rejects_connections_to_nodes_outside_the_snapshot()
    {
        var first = Node("collect");
        var external = Node("external");
        var command = Command([first], [Edge(first, external)], first.NodeId, [first.NodeId]);

        Assert.Contains(WorkflowBlockTemplateValidator.Validate(command), error => error.Code == "BlockExternalEdge");
    }

    private static WorkflowNodeDefinition Node(string key, WorkflowNodeType type = WorkflowNodeType.HumanTask)
        => new(Guid.NewGuid(), key, key, type, 0, 0, new Dictionary<string, string>());

    private static WorkflowEdgeDefinition Edge(WorkflowNodeDefinition source, WorkflowNodeDefinition target)
        => new(Guid.NewGuid(), source.NodeId, target.NodeId, null, null);

    private static SaveWorkflowBlockTemplateCommand Command(
        IReadOnlyList<WorkflowNodeDefinition> nodes,
        IReadOnlyList<WorkflowEdgeDefinition> edges,
        Guid entry,
        IReadOnlyList<Guid> exits)
        => new("tenant", "collect-review", "Collect and review", null,
            new(nodes, edges, entry, exits), "tester");
}
