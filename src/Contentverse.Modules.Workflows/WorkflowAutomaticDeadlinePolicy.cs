namespace Contentverse.Modules.Workflows;

/// <summary>Opt-in versioned semantics; old activated definitions retain legacy deadlines.</summary>
public static class WorkflowAutomaticDeadlinePolicy
{
    public const string Key = "automaticDeadlineVersion";
    public static bool Enabled(WorkflowNodeDefinition node) => node.NodeType == WorkflowNodeType.RepeatUntil
        && node.Configuration.GetValueOrDefault(Key) == "1";

    public static HashSet<Guid> Body(WorkflowGraphDefinition graph, WorkflowNodeDefinition loop)
    {
        var body = new HashSet<Guid>();
        var exits = graph.Edges.Where(e=>e.SourceNodeId==loop.NodeId && e.Label!="Repeat").Select(e=>e.TargetNodeId).ToHashSet();
        var pending = new Stack<Guid>(graph.Edges.Where(e => e.SourceNodeId == loop.NodeId && e.Label == "Repeat").Select(e => e.TargetNodeId));
        while(pending.TryPop(out var id)) {
            if(id == loop.NodeId || exits.Contains(id) || !body.Add(id)) continue;
            foreach(var edge in graph.Edges.Where(e => e.SourceNodeId == id)) pending.Push(edge.TargetNodeId);
        }
        return body;
    }

    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph)
    {
        var errors = new List<WorkflowValidationError>();
        foreach(var loop in graph.Nodes.Where(n => n.Configuration.ContainsKey(Key))) {
            var path = $"graph.nodes[{loop.NodeKey}].configuration.{Key}";
            void Error(string message) => errors.Add(new("WorkflowAutomaticDeadlineInvalid",path,message));
            if(!Enabled(loop)) { Error("Choose a supported automatic deadline setting."); continue; }
            var body = Body(graph,loop);
            if(body.Count == 0) Error("Connect the No path and return its last step to this condition before enabling automatic timeout.");
            if(graph.Edges.Any(e => body.Contains(e.TargetNodeId) && !body.Contains(e.SourceNodeId) && e.SourceNodeId != loop.NodeId)
                || graph.Edges.Any(e => e.SourceNodeId == loop.NodeId && e.Label != "Repeat" && body.Contains(e.TargetNodeId)))
                Error("Keep this loop's repeat steps separate from its exit routes and other branches so timeout only closes work belonging to this loop.");
            foreach(var node in graph.Nodes.Where(n => body.Contains(n.NodeId))) {
                if(node.NodeType is WorkflowNodeType.RepeatUntil or WorkflowNodeType.Start or WorkflowNodeType.End)
                    Error($"Keep '{node.Name}' outside this automatic repeat path. Nested loops and ending inside its repeat path need separate cancellation ownership.");
                if(node.NodeType is WorkflowNodeType.OcrClassificationExtraction or WorkflowNodeType.ValidateEvidence
                    or WorkflowNodeType.SendEmail or WorkflowNodeType.SendSms)
                    Error($"'{node.Name}' starts background operations whose timeout cancellation is not supported yet. Keep it outside the automatic repeat path.");
            }
            if (graph.Nodes.Any(n => body.Contains(n.NodeId) && IsBackgroundOperation(n))) {
                var timeout = graph.Edges.FirstOrDefault(e => e.SourceNodeId == loop.NodeId && e.Label == "TimedOut");
                var resolution = graph.Nodes.FirstOrDefault(n => n.NodeId == timeout?.TargetNodeId);
                if (resolution?.NodeType is not (WorkflowNodeType.HumanTask or WorkflowNodeType.Approval))
                    Error("Connect Time ran out directly to Internal work so someone can check any external result before continuing. A timeout cannot undo a request already sent.");
            }
            ValidateParallelBody(graph, body, Error);
        }
        return errors;
    }

    public static bool IsBackgroundOperation(WorkflowNodeDefinition node) => node.NodeType is
        WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall or WorkflowNodeType.RequestSignature or WorkflowNodeType.GenerateDocument;

    // Deliberately narrow: independent internal-task chains and an Everyone join. The
    // existing engine owns arrivals; the deadline owns only the enclosing body's work.
    private static void ValidateParallelBody(WorkflowGraphDefinition graph, HashSet<Guid> body, Action<string> error)
    {
        var splits = graph.Nodes.Where(n => body.Contains(n.NodeId) && n.NodeType == WorkflowNodeType.ParallelSplit).ToArray();
        var joins = graph.Nodes.Where(n => body.Contains(n.NodeId) && n.NodeType == WorkflowNodeType.ParallelJoin).ToArray();
        if (splits.Length == 0 && joins.Length == 0) return;
        if (splits.Length != 1 || joins.Length != 1) {
            error("Use one set of parallel internal tasks in this loop, followed by one Wait for everyone step. Nested parallel work is not supported here yet.");
            return;
        }
        var split = splits[0];
        var join = joins[0];
        if ((join.Configuration.GetValueOrDefault("joinRule")?.Trim() ?? "Everyone") != "Everyone")
            error($"Set '{join.Name}' to wait for everyone so no unfinished branch can enter the next attempt.");
        var outgoing = graph.Edges.GroupBy(e => e.SourceNodeId).ToDictionary(g => g.Key, g => g.ToArray());
        var byId = graph.Nodes.GroupBy(n => n.NodeId).ToDictionary(g => g.Key, g => g.First());
        var branches = outgoing.GetValueOrDefault(split.NodeId) ?? [];
        var owned = new HashSet<Guid>();
        var arrivals = new HashSet<Guid>();
        var valid = branches.Length >= 2 && (outgoing.GetValueOrDefault(join.NodeId)?.Length ?? 0) == 1;
        foreach (var branch in branches) {
            var previous = split.NodeId;
            var current = branch.TargetNodeId;
            var first = true;
            while (current != join.NodeId) {
                if (!body.Contains(current) || !owned.Add(current) || !byId.TryGetValue(current, out var node)
                    || node.NodeType is not (WorkflowNodeType.HumanTask or WorkflowNodeType.Approval)) {
                    valid = false; break;
                }
                // Sharing a step between branches, or entering a branch midway, makes
                // ownership and Everyone arrival counting ambiguous.
                var incoming = graph.Edges.Where(e => e.TargetNodeId == current).ToArray();
                if (incoming.Length != 1 || incoming[0].SourceNodeId != previous) valid = false;
                var next = outgoing.GetValueOrDefault(current) ?? [];
                if (next.Length != 1) { valid = false; break; }
                first = false;
                previous = current;
                current = next[0].TargetNodeId;
            }
            if (first || current != join.NodeId || !arrivals.Add(previous)) valid = false;
        }
        if (graph.Edges.Any(e => e.TargetNodeId == join.NodeId && !arrivals.Contains(e.SourceNodeId))) valid = false;
        if (!valid)
            error("Connect each parallel branch through its own internal tasks to the same Wait for everyone step. Keep decisions, external requests and early exits outside these parallel branches.");
    }
}
