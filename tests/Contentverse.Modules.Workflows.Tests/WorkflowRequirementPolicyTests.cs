namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowRequirementPolicyTests
{
    [Theory]
    [InlineData(WorkflowRequirementSimulationScenario.AcceptAll,"Satisfied")]
    [InlineData(WorkflowRequirementSimulationScenario.CorrectOnce,"Satisfied")]
    [InlineData(WorkflowRequirementSimulationScenario.LimitReached,"LimitReached")]
    [InlineData(WorkflowRequirementSimulationScenario.TimedOut,"TimedOut")]
    [InlineData(WorkflowRequirementSimulationScenario.NeedsAttention,"NeedsAttention")]
    public void Full_simulation_covers_every_governed_exit(WorkflowRequirementSimulationScenario scenario,string exit)
    {
        var graph=WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();
        var simulation=WorkflowSimulator.Simulate(new(graph,new Dictionary<string,string?>(),scenario));
        Assert.True(simulation.Completed,string.Join("; ",simulation.Problems));
        var label = exit switch { "Satisfied" => "Yes — continue", "LimitReached" => "Maximum attempts reached", "TimedOut" => "Time ran out", _ => "Something went wrong" };
        Assert.Contains(simulation.Steps,s=>s.NodeType==WorkflowNodeType.RepeatUntil && s.Detail.StartsWith(label+";"));
        if(scenario==WorkflowRequirementSimulationScenario.CorrectOnce) Assert.Equal(2,simulation.Steps.Count(s=>s.NodeName=="collect"));
    }
    [Fact]
    public void Supported_internal_graph_is_ready_but_unbound_items_remain_blocked()
    {
        var graph = WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();
        Assert.Empty(WorkflowRequirementRuntimeValidator.Validate(graph));
        Assert.Empty(WorkflowDefinitionValidator.Validate(new(null,"test","requirements","Requirements",null,WorkflowRoomScope.AllRooms,[],graph,null,"tester")));
        Assert.Contains(WorkflowRequirementRuntimeValidator.Validate(graph with { Requirements = graph.Requirements! with { Bindings = [] } }), e => e.Code == "RequirementFulfillerRequired");
    }
    [Theory]
    [InlineData(WorkflowRequirementStatus.Missing)]
    [InlineData(WorkflowRequirementStatus.ChangesRequested)]
    [InlineData(WorkflowRequirementStatus.Accepted)]
    public void Review_requires_a_current_submission(WorkflowRequirementStatus state)
    {
        var item = WorkflowRequirementRuntimePostgreSqlTests.MakeGraph().Requirements!.Lists[0].Items[0];
        Assert.Throws<WorkflowConcurrencyException>(() => WorkflowRequirementPolicy.Apply(item,state,WorkflowRequirementAction.Accept,false,true,true,null));
    }
    [Fact]
    public void Completion_is_not_presence_and_corrections_require_an_explanation()
    {
        var item = WorkflowRequirementRuntimePostgreSqlTests.MakeGraph().Requirements!.Lists[0].Items[0];
        Assert.Equal(WorkflowRequirementStatus.AwaitingReview,WorkflowRequirementPolicy.Submitted(item));
        Assert.False(WorkflowRequirementPolicy.IsSatisfied(WorkflowRequirementStatus.AwaitingReview));
        Assert.Throws<WorkflowRuntimeException>(()=>WorkflowRequirementPolicy.Apply(item,WorkflowRequirementStatus.AwaitingReview,WorkflowRequirementAction.RequestChanges,false,true,true," "));
        Assert.Throws<WorkflowTaskAccessException>(()=>WorkflowRequirementPolicy.Apply(item,WorkflowRequirementStatus.AwaitingReview,WorkflowRequirementAction.Accept,true,false,true,null));
    }
    [Fact]
    public void Simulation_corrects_once_and_optional_items_do_not_block()
    {
        var graph = WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();
        var simulation = new WorkflowRequirementSimulation(graph,WorkflowRequirementSimulationScenario.CorrectOnce);
        var collect=graph.Nodes.Single(n=>n.NodeKey=="collect"); var review=graph.Nodes.Single(n=>n.NodeKey=="review"); var loop=graph.Nodes.Single(n=>n.NodeKey=="check");
        simulation.Visit(collect,null); simulation.Visit(review,null);
        Assert.False(simulation.IsComplete(loop.NodeId));
        simulation.Visit(collect,null); simulation.Visit(review,null);
        Assert.True(simulation.IsComplete(loop.NodeId));
        var optional = graph with { Requirements = graph.Requirements! with { Lists = graph.Requirements.Lists.Select(l=>l with {Items=l.Items.Select(i=>i with {Required=false}).ToArray()}).ToArray() } };
        WorkflowRequirementPolicy.EnsureCheckpoint(optional,Guid.NewGuid(),new Dictionary<Guid,WorkflowRequirementStatus>(),true);
    }
    [Fact]
    public void Checkpoint_cannot_be_its_own_collector_or_repeat()
    {
        var graph=WorkflowRequirementRuntimePostgreSqlTests.MakeGraph();
        foreach(var key in new[]{"check","collect","review"})
        {
            var invalid=graph with {Requirements=graph.Requirements! with {Lists=[graph.Requirements.Lists[0] with {BeforeNodeId=graph.Nodes.Single(n=>n.NodeKey==key).NodeId}]}};
            Assert.Contains(WorkflowRequirementRuntimeValidator.Validate(invalid),e=>e.Code=="RequirementCheckpointCircular");
        }
    }
}
