using static Contentverse.Modules.Workflows.Tests.WorkflowAutomaticDeadlineTests;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowParallelDeadlineTests
{
    static WorkflowGraphDefinition Parallel(WorkflowGraphDefinition original)
    {
        var graph = Configure(original);
        var loop = graph.Nodes.Single(n => n.NodeKey == "check");
        var collect = graph.Nodes.Single(n => n.NodeKey == "collect");
        var review = graph.Nodes.Single(n => n.NodeKey == "review");
        var split = new WorkflowNodeDefinition(Guid.NewGuid(), "split", "Do both tasks", WorkflowNodeType.ParallelSplit, 0, 0, new Dictionary<string,string>());
        var join = new WorkflowNodeDefinition(Guid.NewGuid(), "join", "Wait for everyone", WorkflowNodeType.ParallelJoin, 0, 0, new Dictionary<string,string> { ["joinRule"] = "Everyone" });
        return graph with {
            Nodes = graph.Nodes.Concat([split, join]).ToArray(),
            Edges = graph.Edges.Where(e => e.SourceNodeId != collect.NodeId && e.SourceNodeId != review.NodeId && !(e.SourceNodeId == loop.NodeId && e.Label == "Repeat")).Concat([
                new WorkflowEdgeDefinition(Guid.NewGuid(), loop.NodeId, split.NodeId, "Repeat", null),
                new(Guid.NewGuid(), split.NodeId, collect.NodeId, null, null), new(Guid.NewGuid(), split.NodeId, review.NodeId, null, null),
                new(Guid.NewGuid(), collect.NodeId, join.NodeId, null, null), new(Guid.NewGuid(), review.NodeId, join.NodeId, null, null),
                new(Guid.NewGuid(), join.NodeId, loop.NodeId, null, null)
            ]).ToArray()
        };
    }

    static async Task Prepare(WorkflowRequirementRuntimePostgreSqlTests.Fixture f)
    {
        // Extend this fixture's minimal join stub to the production join contract.
        await using var schema = f.Data.CreateCommand("""
            ALTER TABLE workflow_parallel_joins
              ADD COLUMN parallel_join_id uuid PRIMARY KEY,
              ADD COLUMN node_id uuid NOT NULL,
              ADD COLUMN node_name text NOT NULL,
              ADD COLUMN join_rule text NOT NULL,
              ADD COLUMN minimum_branches integer NOT NULL,
              ADD COLUMN required_branches integer NOT NULL,
              ADD COLUMN iteration_number integer NOT NULL DEFAULT 1,
              ADD COLUMN released_at timestamptz,
              ALTER COLUMN status SET DEFAULT 'Waiting',
              ADD UNIQUE(workflow_instance_id,node_id,iteration_number);
            CREATE TABLE workflow_parallel_join_arrivals (
              parallel_join_id uuid REFERENCES workflow_parallel_joins(parallel_join_id),
              source_node_id uuid NOT NULL, PRIMARY KEY(parallel_join_id,source_node_id));
            """);
        await schema.ExecuteNonQueryAsync();
        var graph = Parallel(f.Graph);
        Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(graph));
        await Save(f, graph);
    }

    [Theory]
    [InlineData("Any")]
    [InlineData("Minimum")]
    public void Partial_joins_are_rejected(string rule)
    {
        var graph = Parallel(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        Assert.Empty(WorkflowAutomaticDeadlinePolicy.Validate(graph));
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeKey == "join" ? n with { Configuration = new Dictionary<string,string> { ["joinRule"] = rule } } : n).ToArray() };
        Assert.Contains(WorkflowAutomaticDeadlinePolicy.Validate(graph), e => e.Message.Contains("wait for everyone"));
    }

    [Theory]
    [InlineData(WorkflowNodeType.ExternalRequest)]
    [InlineData(WorkflowNodeType.Decision)]
    [InlineData(WorkflowNodeType.ParallelSplit)]
    public void Unsupported_parallel_branch_steps_remain_blocked(WorkflowNodeType type)
    {
        var graph = Parallel(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeKey == "collect" ? n with { NodeType = type } : n).ToArray() };
        Assert.NotEmpty(WorkflowAutomaticDeadlinePolicy.Validate(graph));
    }

    [Fact]
    public void Branch_cannot_skip_join_or_share_another_branch_task()
    {
        var graph = Parallel(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        var collect = graph.Nodes.Single(n => n.NodeKey == "collect");
        foreach (var target in new[] { "check", "attention", "review" }) {
            var invalid = graph with { Edges = graph.Edges.Select(e => e.SourceNodeId == collect.NodeId ? e with { TargetNodeId = graph.Nodes.Single(n => n.NodeKey == target).NodeId } : e).ToArray() };
            Assert.NotEmpty(WorkflowAutomaticDeadlinePolicy.Validate(invalid));
        }
    }

    [Fact]
    public async Task Timeout_closes_both_parallel_tasks_and_rejects_late_completions()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); await f.Start();
        var collect = await f.Task("collector"); var review = await f.Task("reviewer");
        await Expire(f);
        Assert.Equal(0, (await f.Runtime.ProcessDueActionsAsync("parallel-timeout", 100)).Failed);
        Assert.Equal(2L, await Scalar(f, "SELECT count(*) FROM workflow_work_items WHERE status='Cancelled'"));
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(() => f.Complete(collect, "collector"));
        await Assert.ThrowsAsync<WorkflowConcurrencyException>(() => f.Complete(review, "reviewer"));
        Assert.Equal("attention", (await f.Task("reviewer")).NodeName);
    }

    [Fact]
    public async Task Timeout_preserves_completed_branch_and_closes_waiting_join()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); await f.Start(); await f.Complete(await f.Task("collector"), "collector");
        Assert.Equal("Waiting", await Scalar(f, "SELECT status FROM workflow_parallel_joins"));
        await Expire(f);
        Assert.Equal(0, (await f.Runtime.ProcessDueActionsAsync("parallel-timeout", 100)).Failed);
        Assert.Equal("Cancelled", await Scalar(f, "SELECT status FROM workflow_parallel_joins"));
        Assert.Equal(1L, await Scalar(f, "SELECT count(*) FROM workflow_work_items WHERE status='Completed'"));
        Assert.Equal(1L, await Scalar(f, "SELECT count(*) FROM workflow_work_items WHERE status='Cancelled'"));
    }

    [Fact]
    public async Task All_branches_must_finish_before_next_attempt()
    {
        await using var f = await WorkflowRequirementRuntimePostgreSqlTests.Fixture.CreateAsync(); if (f is null) return;
        await Prepare(f); await f.Start(); await f.Complete(await f.Task("collector"), "collector");
        Assert.Equal(0L, await Scalar(f, "SELECT count(*) FROM workflow_scheduled_actions WHERE action_type='RepeatDelay'"));
        await f.Complete(await f.Task("reviewer"), "reviewer");
        Assert.Equal("Released", await Scalar(f, "SELECT status FROM workflow_parallel_joins"));
        Assert.Equal(1L, await Scalar(f, "SELECT count(*) FROM workflow_scheduled_actions WHERE action_type='RepeatDelay' AND status='Pending'"));
        await using (var due = f.Data.CreateCommand("UPDATE workflow_scheduled_actions SET due_at=now()-interval '1 minute' WHERE action_type='RepeatDelay'")) await due.ExecuteNonQueryAsync();
        Assert.Equal(0, (await f.Runtime.ProcessDueActionsAsync("next-attempt", 100)).Failed);
        await f.Complete(await f.Task("collector"), "collector");
        Assert.Equal(1L, await Scalar(f, "SELECT count(*) FROM workflow_parallel_joins WHERE status='Waiting'"));
        await f.Complete(await f.Task("reviewer"), "reviewer");
        Assert.Equal(2L, await Scalar(f, "SELECT count(*) FROM workflow_parallel_joins WHERE status='Released'"));
    }

    [Fact]
    public void Every_attempt_has_fresh_join_arrivals_in_preview()
    {
        var graph = Parallel(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeKey == "attention" ? n with { NodeType = WorkflowNodeType.End } : n).ToArray() };
        var result = WorkflowSimulator.Simulate(new(graph, new Dictionary<string,string?> { ["repeat.check.outcome"] = "Repeat" }));
        Assert.True(result.Completed, string.Join(";", result.Problems));
        var join = graph.Nodes.Single(n => n.NodeKey == "join");
        Assert.Equal(3, result.Steps.Count(s => s.NodeId == join.NodeId && s.Detail.StartsWith("2 of 2")));
    }

    [Fact]
    public void Timeout_preview_does_not_complete_queued_sibling()
    {
        var graph = Parallel(WorkflowRequirementRuntimePostgreSqlTests.MakeGraph());
        // The fixture resolution task has no outgoing edge; make it terminal for this pure preview.
        graph = graph with { Nodes = graph.Nodes.Select(n => n.NodeKey == "attention" ? n with { NodeType = WorkflowNodeType.End } : n).ToArray() };
        var result = WorkflowSimulator.Simulate(new(graph, new Dictionary<string,string?> { ["repeat.check.timeoutWhileWaiting"] = "true", ["repeat.check.outcome"] = "Repeat" }));
        Assert.True(result.Completed, string.Join(";", result.Problems));
        Assert.DoesNotContain(result.Steps, s => s.NodeId == graph.Nodes.Single(n => n.NodeKey == "review").NodeId);
        Assert.Single(result.Steps, s => s.NodeId == graph.Nodes.Single(n => n.NodeKey == "attention").NodeId);
    }
}
