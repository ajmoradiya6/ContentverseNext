namespace Contentverse.Modules.Workflows;

public static class WorkflowIntegrationRepeatPolicy
{
    public const string Key = "integrationRepeatVersion";
    public static bool Enabled(WorkflowNodeDefinition node) => node.Configuration.GetValueOrDefault(Key)=="1"
        && node.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall;
    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph)
    {
        var errors=new List<WorkflowValidationError>();
        foreach(var node in graph.Nodes.Where(n=>n.Configuration.ContainsKey(Key))) {
            var owners=graph.Nodes.Where(WorkflowAutomaticDeadlinePolicy.Enabled).Where(loop=>WorkflowAutomaticDeadlinePolicy.Body(graph,loop).Contains(node.NodeId)).ToArray();
            if(!Enabled(node) || owners.Length!=1 || graph.Nodes.Any(n=>n.NodeType is WorkflowNodeType.ParallelSplit or WorkflowNodeType.ParallelJoin))
                errors.Add(new("IntegrationRepeatUnsafe",$"graph.nodes[{node.NodeKey}].configuration.{Key}",
                    "Put this read-only check inside one automatically bounded, sequential repeat path before enabling a new check each attempt."));
            if(graph.Requirements?.Lists.SelectMany(l=>l.Items).Any(i=>i.SourceNodeId==node.NodeId)==true)
                errors.Add(new("IntegrationRepeatUnsafe",$"graph.nodes[{node.NodeKey}].configuration.{Key}",
                    "Use the integration-result condition for this repeated check; requirement-source snapshots do not yet support repeated jobs."));
        }
        return errors;
    }
}
