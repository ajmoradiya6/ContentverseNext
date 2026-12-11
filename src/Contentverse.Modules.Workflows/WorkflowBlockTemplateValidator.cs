namespace Contentverse.Modules.Workflows;

public static class WorkflowBlockTemplateValidator
{
    public static IReadOnlyList<WorkflowValidationError> Validate(SaveWorkflowBlockTemplateCommand command)
    {
        var errors = new List<WorkflowValidationError>();
        if (string.IsNullOrWhiteSpace(command.Name))
            errors.Add(new("BlockNameRequired", "name", "Give this reusable block a name."));
        if (command.Name?.Trim().Length > 120)
            errors.Add(new("BlockNameTooLong", "name", "Use a block name with 120 characters or fewer."));
        if (string.IsNullOrWhiteSpace(command.TemplateCode))
            errors.Add(new("BlockCodeRequired", "templateCode", "A reusable block code is required."));

        var nodes = command.Content.Nodes;
        var edges = command.Content.Edges;
        if (nodes.Count == 0)
            errors.Add(new("BlockNodesRequired", "content.nodes", "Choose at least one workflow step for this block."));
        if (nodes.Count > 50)
            errors.Add(new("BlockTooLarge", "content.nodes", "A reusable block may contain at most 50 steps."));
        if (nodes.Any(node => node.NodeType is WorkflowNodeType.Start or WorkflowNodeType.End))
            errors.Add(new("BlockBoundaryNode", "content.nodes", "Start and End steps cannot be saved inside a reusable block."));

        var nodeIds = nodes.Select(node => node.NodeId).ToHashSet();
        if (nodeIds.Count != nodes.Count)
            errors.Add(new("BlockDuplicateNode", "content.nodes", "Every step in a reusable block must be unique."));
        if (!nodeIds.Contains(command.Content.EntryNodeId))
            errors.Add(new("BlockEntryRequired", "content.entryNodeId", "Choose the first step in this reusable block."));
        if (command.Content.ExitNodeIds.Count == 0 || command.Content.ExitNodeIds.Any(id => !nodeIds.Contains(id)))
            errors.Add(new("BlockExitRequired", "content.exitNodeIds", "Choose at least one valid final step for this reusable block."));
        if (edges.Any(edge => !nodeIds.Contains(edge.SourceNodeId) || !nodeIds.Contains(edge.TargetNodeId)))
            errors.Add(new("BlockExternalEdge", "content.edges", "A reusable block may only contain connections between its selected steps."));

        if (nodes.Count == 0) return errors;

        var outgoing = edges.GroupBy(edge => edge.SourceNodeId)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.TargetNodeId).ToArray());
        var reachable = Traverse(command.Content.EntryNodeId, outgoing);
        if (nodeIds.Any(id => !reachable.Contains(id)))
            errors.Add(new("BlockDisconnected", "content.nodes", "All selected steps must be connected from the block's first step."));

        var reverse = edges.GroupBy(edge => edge.TargetNodeId)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.SourceNodeId).ToArray());
        var canExit = command.Content.ExitNodeIds.SelectMany(id => Traverse(id, reverse)).ToHashSet();
        if (nodeIds.Any(id => !canExit.Contains(id)))
            errors.Add(new("BlockCannotExit", "content.exitNodeIds", "Every path in the reusable block must be able to reach a final step."));
        return errors;
    }

    public static void EnsureValid(SaveWorkflowBlockTemplateCommand command)
    {
        var errors = Validate(command);
        if (errors.Count > 0) throw new WorkflowValidationException(errors);
    }

    private static HashSet<Guid> Traverse(Guid start, IReadOnlyDictionary<Guid, Guid[]> routes)
    {
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(start);
        while (pending.TryPop(out var current) && visited.Add(current))
            if (routes.TryGetValue(current, out var next))
                foreach (var target in next) pending.Push(target);
        return visited;
    }
}
