using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowSimulatorTests
{
    [Fact]
    public void Structured_decision_uses_supplied_metadata()
    {
        var start = Node("start", WorkflowNodeType.Start);
        var decision = Node("route", WorkflowNodeType.Decision);
        var high = Node("high-value", WorkflowNodeType.End);
        var standard = Node("standard", WorkflowNodeType.End);
        var condition = """{"logic":"And","rules":[{"field":"metadata.amount","operator":"GreaterThanOrEqual","value":"1000"}]}""";
        var graph = new WorkflowGraphDefinition(
            [start, decision, high, standard],
            [Edge(start, decision), Edge(decision, high, condition), Edge(decision, standard, "{\"default\":true}")]);

        var result = WorkflowSimulator.Simulate(new(graph, new Dictionary<string, string?> { ["metadata.amount"] = "1250" }));

        Assert.True(result.Completed);
        Assert.Equal("high-value", result.Steps[^1].NodeName);
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void Parallel_simulation_waits_for_all_branches()
    {
        var start = Node("start", WorkflowNodeType.Start);
        var split = Node("split", WorkflowNodeType.ParallelSplit);
        var first = Node("first", WorkflowNodeType.Notification);
        var second = Node("second", WorkflowNodeType.Notification);
        var join = Node("join", WorkflowNodeType.ParallelJoin, new Dictionary<string, string> { ["joinRule"] = "Everyone" });
        var end = Node("end", WorkflowNodeType.End);
        var graph = new WorkflowGraphDefinition(
            [start, split, first, second, join, end],
            [Edge(start, split), Edge(split, first), Edge(split, second), Edge(first, join), Edge(second, join), Edge(join, end)]);

        var result = WorkflowSimulator.Simulate(new(graph, new Dictionary<string, string?>()));

        Assert.True(result.Completed);
        Assert.Contains(result.Steps, step => step.NodeId == join.NodeId && step.Detail.Contains("2 of 2"));
    }

    [Theory]
    [InlineData("Proceed", "proceed")]
    [InlineData("ManualReview", "manual-review")]
    [InlineData("Reject", "reject")]
    public void Insurance_decision_simulation_uses_the_explicit_governed_outcome(
        string outcome, string expectedEnd)
    {
        var start = Node("start", WorkflowNodeType.Start);
        var decision = Node("claim-decision", WorkflowNodeType.InsuranceClaimDecision,
            new Dictionary<string, string> { ["policyCode"] = "claims.standard" });
        var proceed = Node("proceed", WorkflowNodeType.End);
        var manualReview = Node("manual-review", WorkflowNodeType.End);
        var reject = Node("reject", WorkflowNodeType.End);
        var graph = new WorkflowGraphDefinition(
            [start, decision, proceed, manualReview, reject],
            [
                Edge(start, decision),
                Edge(decision, proceed, label: "Proceed"),
                Edge(decision, manualReview, label: "ManualReview"),
                Edge(decision, reject, label: "Reject")
            ]);

        var result = WorkflowSimulator.Simulate(new(graph,
            new Dictionary<string, string?> { ["insurance.decision.outcome"] = outcome }));

        Assert.True(result.Completed);
        Assert.Equal(expectedEnd, result.Steps[^1].NodeName);
        Assert.Empty(result.Problems);
    }

    private static WorkflowNodeDefinition Node(string name, WorkflowNodeType type, IReadOnlyDictionary<string, string>? configuration = null)
        => new(Guid.NewGuid(), name, name, type, 0, 0, configuration ?? new Dictionary<string, string>());

    private static WorkflowEdgeDefinition Edge(
        WorkflowNodeDefinition source, WorkflowNodeDefinition target,
        string? condition = null, string? label = null)
        => new(Guid.NewGuid(), source.NodeId, target.NodeId, label, condition);
}
