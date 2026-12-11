namespace Contentverse.Modules.Workflows;

/// <summary>Validates the V1 authoring card against its ordinary executable nodes. No runtime node type is added.</summary>
public static class WorkflowInternalWorkPolicy
{
    public const string BlockType = "internal-work";
    public const int Version = 1;
    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph)
    {
        var errors = new List<WorkflowValidationError>();
        foreach (var (block, index) in (graph.Authoring?.Blocks ?? []).Select((b, i) => (b, i)).Where(x => x.b.BlockType == BlockType))
        {
            var path = $"graph.authoring.blocks[{index}]";
            var members = graph.Nodes.Where(n => block.NodeIds.Contains(n.NodeId)).ToArray();
            var mode = block.Configuration.GetValueOrDefault("mode");
            var valid = mode switch
            {
                "Task" => members.Length == 1 && members[0].NodeType == WorkflowNodeType.HumanTask,
                "Approval" => members.Length == 1 && members[0].NodeType == WorkflowNodeType.Approval,
                "Both" => members.Length == 2 && members.Count(n => n.NodeType == WorkflowNodeType.HumanTask) == 1 && members.Count(n => n.NodeType == WorkflowNodeType.Approval) == 1,
                _ => false
            };
            if (block.BlockVersion != Version)
                errors.Add(new("InternalWorkVersionUnsupported", path + ".blockVersion", "This Internal work card uses an unsupported version. Keep its original settings."));
            if (!valid || block.NodeIds.Count != members.Length)
            { errors.Add(new("InternalWorkModeInvalid", path + ".configuration.mode", "Choose Task, Approval or Both and keep the corresponding internal steps inside this card.")); continue; }
            var entry = members.First(n => mode != "Both" || n.NodeType == WorkflowNodeType.HumanTask);
            var exit = members.First(n => mode != "Both" || n.NodeType == WorkflowNodeType.Approval);
            var internalEdges = graph.Edges.Where(e => block.NodeIds.Contains(e.SourceNodeId) && block.NodeIds.Contains(e.TargetNodeId)).ToArray();
            if (block.EntryNodeId != entry.NodeId || block.ExitNodeIds.Count != 1 || block.ExitNodeIds[0] != exit.NodeId
                || graph.Edges.Any(e => !block.NodeIds.Contains(e.SourceNodeId) && block.NodeIds.Contains(e.TargetNodeId) && e.TargetNodeId != entry.NodeId)
                || graph.Edges.Any(e => block.NodeIds.Contains(e.SourceNodeId) && !block.NodeIds.Contains(e.TargetNodeId) && e.SourceNodeId != exit.NodeId)
                || (mode == "Both" ? internalEdges.Length != 1 || internalEdges[0].SourceNodeId != entry.NodeId || internalEdges[0].TargetNodeId != exit.NodeId
                    || internalEdges[0].Label is not (null or "" or "Completed") || !string.IsNullOrEmpty(internalEdges[0].Condition) : internalEdges.Length != 0))
                errors.Add(new("InternalWorkSequenceInvalid", path, "Internal work must enter the first step, complete the task before approval, and leave through the final step. Ungroup the card before changing this sequence."));
        }
        return errors;
    }
}
