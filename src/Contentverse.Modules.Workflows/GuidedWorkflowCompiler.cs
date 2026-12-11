using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Contentverse.Modules.Workflows;

public static class GuidedWorkflowCompiler
{
    public static GuidedWorkflowGenerationResult Generate(
        GuidedWorkflowGenerationRequest request,
        WorkflowBlockTemplate? reusableBlock = null)
    {
        if (request.Version != WorkflowAuthoringContractVersions.Current)
            throw new ArgumentException($"Guided Workflow answers version {request.Version} is not supported.");

        var nodes = new List<WorkflowNodeDefinition>();
        var edges = new List<WorkflowEdgeDefinition>();
        WorkflowNodeDefinition Node(string key, string name, WorkflowNodeType type, decimal x,
            IReadOnlyDictionary<string, string>? configuration = null, decimal y = 120)
        {
            var value = new WorkflowNodeDefinition(Guid.NewGuid(), key, name, type, x, y,
                configuration ?? new Dictionary<string, string>());
            nodes.Add(value);
            return value;
        }
        void Edge(WorkflowNodeDefinition source, WorkflowNodeDefinition target, string? label = null) =>
            edges.Add(new(Guid.NewGuid(), source.NodeId, target.NodeId, label, null));

        var start = Node("start", request.TriggerDescription.Trim(), WorkflowNodeType.Start, 0,
            TriggerConfiguration(request.TriggerDescription), request.RepeatWhenUnsuccessful ? 160 : 120);
        var assignment = AssignmentConfiguration(request);
        WorkflowNodeDefinition blockEntry;
        IReadOnlyList<WorkflowNodeDefinition> blockExits;
        IReadOnlyList<Guid> blockNodeIds;
        if (reusableBlock is null)
        {
            blockEntry = Node("collect-and-validate", request.CollectionDescription.Trim(),
                WorkflowNodeType.HumanTask, request.RepeatWhenUnsuccessful ? 300 : 260,
                assignment, request.RepeatWhenUnsuccessful ? 390 : 120);
            blockExits = [blockEntry];
            blockNodeIds = [blockEntry.NodeId];
        }
        else
        {
            var idMap = reusableBlock.Content.Nodes.ToDictionary(node => node.NodeId, _ => Guid.NewGuid());
            var minX = reusableBlock.Content.Nodes.Min(node => node.PositionX);
            var minY = reusableBlock.Content.Nodes.Min(node => node.PositionY);
            var cloned = reusableBlock.Content.Nodes.Select(node =>
            {
                var configuration = node.NodeType is WorkflowNodeType.HumanTask or WorkflowNodeType.Approval
                    ? new Dictionary<string, string>(node.Configuration.Concat(assignment).GroupBy(value => value.Key).Select(group => group.Last()), StringComparer.Ordinal)
                    : node.Configuration;
                return new WorkflowNodeDefinition(idMap[node.NodeId], node.NodeKey, node.Name, node.NodeType,
                    (request.RepeatWhenUnsuccessful ? 300 : 260) + node.PositionX - minX,
                    (request.RepeatWhenUnsuccessful ? 390 : 120) + node.PositionY - minY,
                    configuration);
            }).ToArray();
            nodes.AddRange(cloned);
            foreach (var edge in reusableBlock.Content.Edges)
                edges.Add(edge with
                {
                    EdgeId = Guid.NewGuid(),
                    SourceNodeId = idMap[edge.SourceNodeId],
                    TargetNodeId = idMap[edge.TargetNodeId],
                    Waypoints = edge.Waypoints?.Select(point => new WorkflowEdgeWaypoint(
                        (request.RepeatWhenUnsuccessful ? 300 : 260) + point.X - minX,
                        (request.RepeatWhenUnsuccessful ? 390 : 120) + point.Y - minY)).ToArray()
                });
            blockEntry = cloned.Single(node => node.NodeId == idMap[reusableBlock.Content.EntryNodeId]);
            blockExits = reusableBlock.Content.ExitNodeIds.Select(id => cloned.Single(node => node.NodeId == idMap[id])).ToArray();
            blockNodeIds = cloned.Select(node => node.NodeId).ToArray();
        }
        var approvedEnd = Node("complete", request.CompletionDescription.Trim(),
            WorkflowNodeType.End, request.RepeatWhenUnsuccessful ? 680 : 780,
            new Dictionary<string, string> { ["finalOutcome"] = request.ApprovalRequired ? "Approved" : "Completed" },
            request.RepeatWhenUnsuccessful ? 160 : 120);
        var attentionEnd = request.ApprovalRequired || request.RepeatWhenUnsuccessful
            || request.IntegrationConnectionId is not null
            ? Node("needs-attention", request.LimitReachedAction == "Escalate"
                    ? "Escalate unresolved work" : request.RejectedAction == "NotifyAndEnd"
                        ? "Notify the requester and end" : "Assign for human resolution",
                WorkflowNodeType.End, request.RepeatWhenUnsuccessful ? 680 : 780,
                new Dictionary<string, string> { ["finalOutcome"] = "ChangesRequested" },
                request.RepeatWhenUnsuccessful ? 390 : 300)
            : null;
        var integration = request.IntegrationConnectionId is Guid connectionId
            && !string.IsNullOrWhiteSpace(request.IntegrationOperationKey)
            ? Node("integration-action", $"Run {request.IntegrationDescription ?? "the selected integration"}",
                WorkflowNodeType.IntegrationAction, request.RepeatWhenUnsuccessful ? 520 : 680,
                new Dictionary<string, string>
                {
                    ["connectionId"] = connectionId.ToString(),
                    ["actionKey"] = request.IntegrationOperationKey,
                    ["maximumAttempts"] = "5",
                    ["idempotencyPolicy"] = "PerWorkflowNode"
                }, 120)
            : null;
        if (integration is not null)
        {
            Edge(integration, approvedEnd, "Succeeded");
            Edge(integration, attentionEnd!, "NeedsResolution");
        }
        var successTarget = integration ?? approvedEnd;

        WorkflowNodeDefinition? approval = null;
        if (request.ApprovalRequired)
        {
            approval = Node("approval", "Approve the collected work", WorkflowNodeType.Approval,
                request.RepeatWhenUnsuccessful ? 300 : 520,
                new Dictionary<string, string>(assignment)
                {
                    ["rejectionRule"] = "AnyRejects"
                }, request.RepeatWhenUnsuccessful ? 540 : 120);
        }

        WorkflowNodeDefinition? repeat = null;
        if (request.RepeatWhenUnsuccessful)
        {
            repeat = Node("repeat-until-accepted",
                request.ApprovalRequired ? "Is the collected work accepted?" : "Is the work complete?",
                WorkflowNodeType.RepeatUntil, 300,
                new Dictionary<string, string>
                {
                    ["successCondition"] = request.ApprovalRequired
                        ? """{"version":1,"logic":"And","rules":[{"field":"task.outcome","operator":"Equals","value":"Approved"}],"groups":[]}"""
                        : """{"version":1,"logic":"And","rules":[{"field":"task.outcome","operator":"Equals","value":"Completed"}],"groups":[]}""",
                    ["maximumIterations"] = Math.Clamp(request.MaximumIterations, 1, 20).ToString(),
                    ["overallDeadline"] = request.OverallDeadline,
                    ["delayBetweenIterations"] = request.DelayBetweenIterations ?? string.Empty,
                    ["reminderInterval"] = request.ReminderInterval ?? string.Empty,
                    ["maximumReminders"] = Math.Clamp(request.MaximumReminders, 0, 20).ToString(),
                    ["repeatTargetNodeId"] = Guid.Empty.ToString(),
                    ["idempotencyPolicy"] = "PerIteration"
                }, 160);
            Edge(start, repeat);
            var correction = Node("request-correction",
                request.IncompleteAction == "AssignReview" ? "Assign incomplete work for review" : "Request missing or corrected information",
                WorkflowNodeType.HumanTask, 40, assignment, 390);
            repeat = repeat with { Configuration = new Dictionary<string, string>(repeat.Configuration) { ["repeatTargetNodeId"] = correction.NodeId.ToString() } };
            nodes[nodes.FindIndex(node => node.NodeId == repeat.NodeId)] = repeat;
            Edge(repeat, correction, "Repeat");
            Edge(correction, blockEntry);
            Edge(repeat, successTarget, "Satisfied");
            Edge(repeat, attentionEnd!, "LimitReached");
            Edge(repeat, attentionEnd!, "TimedOut");
            Edge(repeat, attentionEnd!, "NeedsAttention");
            foreach (var blockExit in blockExits) Edge(blockExit, approval ?? repeat!);
            if (approval is not null)
            {
                Edge(approval, repeat, "Approved");
                Edge(approval, repeat, "Rejected");
            }
        }
        else
        {
            Edge(start, blockEntry);
            if (approval is null) foreach (var blockExit in blockExits) Edge(blockExit, successTarget);
            else
            {
                foreach (var blockExit in blockExits) Edge(blockExit, approval);
                Edge(approval, successTarget, "Approved");
                Edge(approval, attentionEnd!, "Rejected");
            }
        }

        var answers = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var graph = new WorkflowGraphDefinition(nodes, edges)
        {
            Authoring = new(1,
                [new("guided-setup", answers)],
                [new(Guid.NewGuid(), reusableBlock is null ? "collect-information" : $"tenant-template:{reusableBlock.TemplateId}", reusableBlock?.Version ?? 1,
                    reusableBlock?.Name ?? request.CollectionDescription.Trim(), blockNodeIds, blockEntry.NodeId,
                    blockExits.Select(node => node.NodeId).ToArray(), reusableBlock is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["templateId"] = reusableBlock.TemplateId.ToString(), ["templateCode"] = reusableBlock.TemplateCode })],
                nodes.ToDictionary(node => node.NodeKey, Fingerprint, StringComparer.OrdinalIgnoreCase))
        };
        var validation = WorkflowDefinitionValidator.Validate(new(null, "guided-preview", "guided-preview",
            request.Name, null, WorkflowRoomScope.AllRooms, [], graph, null, "guided-compiler"));
        return new(graph, Describe(request), validation);
    }

    public static GuidedWorkflowGenerationResult Regenerate(
        GuidedWorkflowGenerationRequest request,
        WorkflowGraphDefinition existing,
        WorkflowBlockTemplate? reusableBlock = null)
    {
        var generated = Generate(request, reusableBlock);
        var requirementErrors = WorkflowRequirementValidator.Validate(existing);
        if (requirementErrors.Count > 0)
            return generated with { Graph = existing, ValidationErrors = requirementErrors };
        if (existing.Authoring is null)
        {
            var replacement = generated.Graph with { Requirements = existing.Requirements };
            return generated with
            {
                Graph = replacement,
                ValidationErrors = WorkflowDefinitionValidator.Validate(new(null, "guided-preview", "guided-preview",
                    request.Name, null, WorkflowRoomScope.AllRooms, [], replacement, null, "guided-compiler"))
            };
        }
        var previousFingerprints = existing.Authoring.GeneratedFingerprints;
        var generatedNodes = generated.Graph.Nodes.ToList();
        var generatedByKey = generatedNodes.ToDictionary(node => node.NodeKey, StringComparer.OrdinalIgnoreCase);
        var oldToNew = new Dictionary<Guid, Guid>();
        foreach (var oldNode in existing.Nodes)
        {
            if (!generatedByKey.TryGetValue(oldNode.NodeKey, out var nextNode)) continue;
            oldToNew[oldNode.NodeId] = nextNode.NodeId;
            if (previousFingerprints.TryGetValue(oldNode.NodeKey, out var fingerprint)
                && !string.Equals(Fingerprint(oldNode), fingerprint, StringComparison.Ordinal))
            {
                var index = generatedNodes.FindIndex(node => node.NodeId == nextNode.NodeId);
                generatedNodes[index] = oldNode with { NodeId = nextNode.NodeId };
            }
            else
            {
                var index = generatedNodes.FindIndex(node => node.NodeId == nextNode.NodeId);
                generatedNodes[index] = nextNode with { PositionX = oldNode.PositionX, PositionY = oldNode.PositionY };
            }
        }

        var customNodes = existing.Nodes.Where(node => !previousFingerprints.ContainsKey(node.NodeKey)).ToArray();
        generatedNodes.AddRange(customNodes.Where(node => generatedNodes.All(next => next.NodeId != node.NodeId)));
        foreach (var node in customNodes) oldToNew[node.NodeId] = node.NodeId;
        var customIds = customNodes.Select(node => node.NodeId).ToHashSet();
        var preservedEdges = existing.Edges.Where(edge => customIds.Contains(edge.SourceNodeId) || customIds.Contains(edge.TargetNodeId))
            .Where(edge => oldToNew.ContainsKey(edge.SourceNodeId) && oldToNew.ContainsKey(edge.TargetNodeId))
            .Select(edge => edge with { SourceNodeId = oldToNew[edge.SourceNodeId], TargetNodeId = oldToNew[edge.TargetNodeId] })
            .Where(edge => generated.Graph.Edges.All(next => next.SourceNodeId != edge.SourceNodeId || next.TargetNodeId != edge.TargetNodeId))
            .ToArray();
        var preservedBlocks = existing.Authoring.Blocks.Where(block => block.NodeIds.All(customIds.Contains)).ToArray();
        var authoring = generated.Graph.Authoring! with
        {
            Blocks = generated.Graph.Authoring!.Blocks.Concat(preservedBlocks).ToArray()
        };
        Guid Remap(Guid id) => oldToNew.GetValueOrDefault(id, id);
        var requirements = existing.Requirements is null ? null : existing.Requirements with
        {
            Lists = existing.Requirements.Lists.Select(list => list with
            {
                BeforeNodeId = list.BeforeNodeId is Guid stage ? Remap(stage) : null,
                Items = list.Items.Select(item => item with
                {
                    SourceNodeId = item.SourceNodeId is Guid source ? Remap(source) : null
                }).ToArray()
            }).ToArray(),
            Bindings = existing.Requirements.Bindings.Select(binding => binding with { NodeId = Remap(binding.NodeId) }).ToArray()
        };
        var graph = new WorkflowGraphDefinition(generatedNodes, generated.Graph.Edges.Concat(preservedEdges).ToArray()) { Authoring = authoring, Requirements = requirements };
        var validation = WorkflowDefinitionValidator.Validate(new(null, "guided-preview", "guided-preview",
            request.Name, null, WorkflowRoomScope.AllRooms, [], graph, null, "guided-compiler"));
        return generated with { Graph = graph, ValidationErrors = validation };
    }

    private static Dictionary<string, string> AssignmentConfiguration(GuidedWorkflowGenerationRequest request)
    {
        var values = new Dictionary<string, string>
        {
            ["assignmentMode"] = request.AssignmentMode,
            ["completionRule"] = request.CompletionRule
        };
        if (request.UserIds.Count > 0) values["participantUserIds"] = string.Join(',', request.UserIds);
        if (request.GroupId is Guid groupId) values["participantGroupId"] = groupId.ToString();
        if (request.MinimumCompletions is int minimum) values["minimumCompletions"] = minimum.ToString();
        if (request.RequiredPercentage is decimal percentage) values["requiredPercentage"] = percentage.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return values;
    }

    private static Dictionary<string, string> TriggerConfiguration(string description)
    {
        if (description.Contains("manually", StringComparison.OrdinalIgnoreCase))
            return new()
            {
                ["triggerMode"] = "Manual", ["triggerEvent"] = "DocumentCreated",
                ["manualStartPermission"] = "RoomMembers", ["terminationPolicy"] = "Initiator"
            };
        return new() { ["triggerMode"] = "Automatic", ["triggerEvent"] = "DocumentCreated", ["terminationPolicy"] = "Initiator" };
    }

    private static string Describe(GuidedWorkflowGenerationRequest request)
    {
        var lines = new List<string>
        {
            $"When {LowerFirst(request.TriggerDescription)}:",
            $"- {request.CollectionDescription.TrimEnd('.')}.",
            $"- {DescribeAssignment(request)}.",
        };
        if (request.ApprovalRequired)
            lines.Add(request.RejectedAction == "NotifyAndEnd"
                ? "- Ask for approval; if rejected, notify the requester and end."
                : "- Ask for approval; if rejected, assign the work for human resolution.");
        if (request.RepeatWhenUnsuccessful)
        {
            lines.Add(request.IncompleteAction == "AssignReview"
                ? $"- If incomplete, assign it for review and repeat up to {Math.Clamp(request.MaximumIterations, 1, 20)} times."
                : $"- If incomplete, request corrections and repeat up to {Math.Clamp(request.MaximumIterations, 1, 20)} times.");
            if (!string.IsNullOrWhiteSpace(request.ReminderInterval))
                lines.Add($"- Send no more than {Math.Clamp(request.MaximumReminders, 0, 20)} reminders while waiting.");
            lines.Add(request.LimitReachedAction == "Escalate"
                ? $"- Stop after {FriendlyDuration(request.OverallDeadline)} and escalate unresolved work."
                : $"- Stop after {FriendlyDuration(request.OverallDeadline)} and assign unresolved work for human resolution.");
        }
        if (!string.IsNullOrWhiteSpace(request.IntegrationDescription))
            lines.Add($"- Run {request.IntegrationDescription.TrimEnd('.')} using the selected configured operation.");
        lines.Add($"- {request.CompletionDescription.TrimEnd('.')}.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string LowerFirst(string value) => string.IsNullOrWhiteSpace(value)
        ? "a document is created" : char.ToLowerInvariant(value.Trim()[0]) + value.Trim()[1..];

    private static string DescribeAssignment(GuidedWorkflowGenerationRequest request) => request.AssignmentMode switch
    {
        "Group" when request.CompletionRule == "Everyone" => "Everyone in the selected group must complete the assigned action",
        "Group" when request.CompletionRule == "Minimum" => $"At least {request.MinimumCompletions ?? 1} people in the selected group must complete the assigned action",
        "Group" when request.CompletionRule == "Percentage" => $"At least {request.RequiredPercentage ?? 50}% of the selected group must complete the assigned action",
        "Group" when request.CompletionRule == "Sequential" => "The selected group completes the assigned action sequentially",
        "Group" => "Anyone in the selected group can complete the assigned action",
        "Users" => "The selected person performs the assigned action",
        _ => "The person who starts the Workflow performs the assigned action"
    };

    private static string FriendlyDuration(string value) => value switch
    {
        "P1D" => "1 day", "P3D" => "3 days", "P7D" => "7 days",
        "P14D" => "14 days", "P30D" => "30 days", _ => value
    };

    private static string Fingerprint(WorkflowNodeDefinition node) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(node)))).ToLowerInvariant();
}
