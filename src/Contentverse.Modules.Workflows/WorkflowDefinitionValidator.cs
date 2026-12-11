using System.Text.Json;
using System.Text;
using System.Xml;

namespace Contentverse.Modules.Workflows;

public static class WorkflowDefinitionValidator
{
    public static IReadOnlyList<WorkflowValidationError> Validate(SaveWorkflowCommand command)
    {
        var errors = new List<WorkflowValidationError>();
        Require(command.WorkflowCode, 80, "workflow.code", "Workflow code", errors);
        if (!string.IsNullOrWhiteSpace(command.WorkflowCode))
        {
            var normalizedCode = command.WorkflowCode.Trim().ToLowerInvariant().Replace(' ', '-');
            if (normalizedCode.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
                Add(errors, "InvalidCode", "workflow.code", "Workflow code may contain letters, numbers, hyphens, and underscores only.");
        }
        Require(command.Name, 160, "workflow.name", "Workflow name", errors);
        if (command.Description?.Trim().Length > 1_000)
            Add(errors, "LengthExceeded", "workflow.description", "Description cannot exceed 1000 characters.");
        if (command.WorkflowId is null && command.ExpectedRowVersion is not null)
            Add(errors, "UnexpectedRowVersion", "workflow.rowVersion", "A new workflow cannot have a row version.");
        if (command.WorkflowId is not null && command.ExpectedRowVersion is null or <= 0)
            Add(errors, "RowVersionRequired", "workflow.rowVersion", "The current workflow row version is required.");
        if (command.RoomScope == WorkflowRoomScope.SelectedRooms && command.RoomIds.Count == 0)
            Add(errors, "RoomRequired", "workflow.roomIds", "Select at least one room for selected-room availability.");
        if (command.RoomIds.Distinct().Count() != command.RoomIds.Count)
            Add(errors, "DuplicateRoom", "workflow.roomIds", "Room assignments must be unique.");
        ValidateGraph(command.Graph, errors);
        return Sort(errors);
    }

    public static void EnsureValid(SaveWorkflowCommand command)
    {
        var errors = Validate(command);
        if (errors.Count > 0) throw new WorkflowValidationException(errors);
    }

    public static string NormalizeCode(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Replace(' ', '-');
        if (normalized.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
            throw new WorkflowValidationException([
                new("InvalidCode", "workflow.code", "Workflow code may contain letters, numbers, hyphens, and underscores only.")
            ]);
        return normalized;
    }

    private static void ValidateGraph(WorkflowGraphDefinition graph, List<WorkflowValidationError> errors)
    {
        var nodes = graph.Nodes ?? [];
        var edges = graph.Edges ?? [];
        if (nodes.Count == 0)
        {
            Add(errors, "GraphEmpty", "graph.nodes", "Add workflow nodes.");
            return;
        }
        var complexityLimitExceeded = false;
        if (nodes.Count > 500)
        {
            Add(errors, "WorkflowNodeLimitExceeded", "graph.nodes",
                "A Workflow cannot contain more than 500 nodes.");
            complexityLimitExceeded = true;
        }
        if (edges.Count > 2_000)
        {
            Add(errors, "WorkflowEdgeLimitExceeded", "graph.edges",
                "A Workflow cannot contain more than 2,000 connections.");
            complexityLimitExceeded = true;
        }
        if (complexityLimitExceeded) return;
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(graph)) > 1_048_576)
        {
            Add(errors, "WorkflowDefinitionTooLarge", "graph",
                "A Workflow definition cannot exceed 1 MB of configuration text.");
            return;
        }

        DuplicateErrors(nodes.GroupBy(node => node.NodeId), "DuplicateNodeId", "graph.nodes", "Node identifiers", errors);
        DuplicateErrors(nodes.GroupBy(node => node.NodeKey, StringComparer.OrdinalIgnoreCase), "DuplicateNodeKey", "graph.nodes", "Node keys", errors);
        DuplicateErrors(edges.GroupBy(edge => edge.EdgeId), "DuplicateEdgeId", "graph.edges", "Edge identifiers", errors);

        foreach (var (node, index) in nodes.Select((value, index) => (value, index)))
        {
            Require(node.NodeKey, 80, $"graph.nodes[{index}].nodeKey", "Node key", errors);
            Require(node.Name, 160, $"graph.nodes[{index}].name", "Node name", errors);
            if (node.Configuration is null)
            {
                Add(errors, "WorkflowNodeConfigurationRequired",
                    $"graph.nodes[{index}].configuration", "Node configuration must be a JSON object.");
                continue;
            }
            ValidateConfigurationShape(node, index, errors);
            if (node.NodeType is WorkflowNodeType.HumanTask or WorkflowNodeType.Approval)
            {
                ValidateAssignment(node, index, errors);
                ValidateTaskSla(node, index, errors);
                ValidateSignatureRequirement(node, index, errors);
                ValidateTaskGovernance(node, index, errors);
                if (node.Configuration.GetValueOrDefault("taskInstructions")?.Length > 2000)
                    Add(errors, "TaskInstructionsTooLong", $"graph.nodes[{index}].configuration.taskInstructions", "Use 2,000 characters or fewer for the task instructions.");
                if (node.Configuration.TryGetValue("participantSequence", out var sequence) && !string.IsNullOrEmpty(sequence))
                {
                    var ids = sequence.Split(',', StringSplitOptions.TrimEntries);
                    if (ids.Length > 500 || ids.Any(id => !Guid.TryParse(id, out var parsed) || parsed == Guid.Empty)
                        || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length)
                        Add(errors, "ParticipantSequenceInvalid", $"graph.nodes[{index}].configuration.participantSequence", "Choose each person once in the completion order using existing internal users.");
                }
            }
            if (node.NodeType == WorkflowNodeType.ParallelJoin)
                ValidateParallelJoin(node, index, errors);
            if (node.NodeType == WorkflowNodeType.Start)
                ValidateTrigger(node, index, errors);
            if (node.NodeType == WorkflowNodeType.End)
                ValidateFinalOutcome(node, index, errors);
            if (node.NodeType == WorkflowNodeType.RepeatUntil)
                ValidateRepeatPolicy(node, index, errors);
            ValidateAutomation(node, index, errors);
            ValidateStageBehavior(node, index, errors);
            if (WorkflowExternalRequestSetupPolicy.IsConfigured(node))
                errors.AddRange(WorkflowExternalRequestSetupPolicy.Validate(graph,node));
            else ValidateAdvancedNode(node, index, errors);
        }
        ValidateAdvancedReferences(nodes, errors);
        errors.AddRange(WorkflowRequirementValidator.Validate(graph));

        var byId = nodes.GroupBy(node => node.NodeId).ToDictionary(group => group.Key, group => group.First());
        ValidateAuthoring(graph.Authoring, byId, errors);
        errors.AddRange(WorkflowInternalWorkPolicy.Validate(graph));
        errors.AddRange(WorkflowRepeatConditionPolicy.Validate(graph));
        errors.AddRange(WorkflowAutomaticDeadlinePolicy.Validate(graph));
        foreach (var (edge, index) in edges.Select((value, index) => (value, index)))
        {
            if (!byId.ContainsKey(edge.SourceNodeId))
                Add(errors, "EdgeSourceMissing", $"graph.edges[{index}].sourceNodeId", "Edge source node does not exist.");
            if (!byId.ContainsKey(edge.TargetNodeId))
                Add(errors, "EdgeTargetMissing", $"graph.edges[{index}].targetNodeId", "Edge target node does not exist.");
            if (edge.SourceNodeId == edge.TargetNodeId)
                Add(errors, "SelfEdge", $"graph.edges[{index}]", "A node cannot connect directly to itself.");
            if (edge.Waypoints is { Count: > 8 })
                Add(errors, "EdgeWaypointLimit", $"graph.edges[{index}].waypoints",
                    "An edge can have no more than eight routing points.");
            if (edge.Waypoints?.Any(point => point.X is < -100000 or > 100000
                    || point.Y is < -100000 or > 100000) == true)
                Add(errors, "EdgeWaypointPositionInvalid", $"graph.edges[{index}].waypoints",
                    "Move edge routing points within the supported canvas area.");
        }

        var starts = nodes.Where(node => node.NodeType == WorkflowNodeType.Start).ToArray();
        var ends = nodes.Where(node => node.NodeType == WorkflowNodeType.End).ToArray();
        if (starts.Length != 1) Add(errors, "StartCount", "graph.nodes", "A workflow requires exactly one start node.");
        if (ends.Length == 0) Add(errors, "EndRequired", "graph.nodes", "A workflow requires at least one end node.");
        if (starts.Length != 1 || ends.Length == 0 || errors.Any(error => error.Code.StartsWith("Edge", StringComparison.Ordinal)))
            return;

        var outgoing = edges.GroupBy(edge => edge.SourceNodeId).ToDictionary(group => group.Key, group => group.ToArray());
        var incoming = edges.GroupBy(edge => edge.TargetNodeId).ToDictionary(group => group.Key, group => group.ToArray());
        foreach (var node in nodes)
        {
            var nodeOutgoing = outgoing.GetValueOrDefault(node.NodeId) ?? [];
            var nodeIncoming = incoming.GetValueOrDefault(node.NodeId) ?? [];
            if (node.NodeType == WorkflowNodeType.Start && nodeIncoming.Length > 0)
                Add(errors, "StartHasIncoming", $"graph.nodes[{node.NodeKey}]", "The start node cannot have incoming connections.");
            if (node.NodeType == WorkflowNodeType.End && nodeOutgoing.Length > 0)
                Add(errors, "EndHasOutgoing", $"graph.nodes[{node.NodeKey}]", "End nodes cannot have outgoing connections.");
            if (node.NodeType != WorkflowNodeType.Start && nodeIncoming.Length == 0)
                Add(errors, "NodeHasNoIncoming", $"graph.nodes[{node.NodeKey}]", "The node requires an incoming connection.");
            if (node.NodeType != WorkflowNodeType.End && nodeOutgoing.Length == 0)
                Add(errors, "NodeHasNoOutgoing", $"graph.nodes[{node.NodeKey}]", "The node requires an outgoing connection.");
            if (node.NodeType == WorkflowNodeType.Decision)
            {
                if (nodeOutgoing.Length < 2)
                    Add(errors, "DecisionBranchesRequired", $"graph.nodes[{node.NodeKey}]", "A decision requires at least two outgoing branches.");
                foreach (var edge in nodeOutgoing.Where(edge => string.IsNullOrWhiteSpace(edge.Condition)))
                    Add(errors, "DecisionConditionRequired", $"graph.edges[{edge.EdgeId}].condition", "Every decision branch requires a condition.");
                foreach (var edge in nodeOutgoing.Where(edge => !WorkflowDecisionEvaluator.IsValidStructuredCondition(edge.Condition)))
                    Add(errors, "DecisionConditionInvalid", $"graph.edges[{edge.EdgeId}].condition", "The structured decision condition is incomplete or invalid.");
                if (nodeOutgoing.Count(edge => WorkflowDecisionEvaluator.IsDefault(edge.Condition)) > 1)
                    Add(errors, "DecisionDefaultDuplicate", $"graph.nodes[{node.NodeKey}]", "A decision can have only one Otherwise branch.");
            }
            if (node.NodeType == WorkflowNodeType.InsuranceClaimDecision)
            {
                foreach (var route in new[] { "Proceed", "ManualReview", "Reject" })
                {
                    var count = nodeOutgoing.Count(edge => string.Equals(
                        edge.Label?.Trim(), route, StringComparison.OrdinalIgnoreCase));
                    if (count == 0)
                        Add(errors, "InsuranceDecisionRouteRequired",
                            $"graph.nodes[{node.NodeKey}]",
                            $"An insurance claim decision requires one outgoing connection labelled {route}.");
                    else if (count > 1)
                        Add(errors, "InsuranceDecisionRouteDuplicate",
                            $"graph.nodes[{node.NodeKey}]",
                            $"An insurance claim decision can have only one {route} route.");
                }
            }
            if (node.NodeType == WorkflowNodeType.Approval)
            {
                var approvedRoutes = nodeOutgoing.Count(edge =>
                    string.Equals(edge.Label?.Trim(), "Approved", StringComparison.OrdinalIgnoreCase));
                var rejectedRoutes = nodeOutgoing.Count(edge =>
                    string.Equals(edge.Label?.Trim(), "Rejected", StringComparison.OrdinalIgnoreCase));
                if (approvedRoutes == 0)
                    Add(errors, "ApprovalApprovedRouteRequired", $"graph.nodes[{node.NodeKey}]", "An approval requires one outgoing connection labelled Approved.");
                else if (approvedRoutes > 1)
                    Add(errors, "ApprovalApprovedRouteDuplicate", $"graph.nodes[{node.NodeKey}]", "An approval can have only one outgoing connection labelled Approved.");
                if (rejectedRoutes == 0)
                    Add(errors, "ApprovalRejectedRouteRequired", $"graph.nodes[{node.NodeKey}]", "An approval requires one outgoing connection labelled Rejected.");
                else if (rejectedRoutes > 1)
                    Add(errors, "ApprovalRejectedRouteDuplicate", $"graph.nodes[{node.NodeKey}]", "An approval can have only one outgoing connection labelled Rejected.");

                var requestChangesEnabled = string.Equals(
                    node.Configuration.GetValueOrDefault("requestChangesEnabled"), "true",
                    StringComparison.OrdinalIgnoreCase);
                if (requestChangesEnabled)
                {
                    var target = node.Configuration.GetValueOrDefault("requestChangesTarget") ?? "Originator";
                    if (target is not ("Originator" or "Node"))
                        Add(errors, "RequestChangesTargetInvalid", $"graph.nodes[{node.NodeKey}].configuration.requestChangesTarget",
                            "Send requested changes to the originator or a configured earlier stage.");
                    if (target == "Node")
                    {
                        if (!Guid.TryParse(node.Configuration.GetValueOrDefault("requestChangesTargetNodeId"), out var targetNodeId)
                            || !byId.TryGetValue(targetNodeId, out var targetNode))
                            Add(errors, "RequestChangesNodeRequired", $"graph.nodes[{node.NodeKey}].configuration.requestChangesTargetNodeId",
                                "Choose an earlier human task or approval stage.");
                        else if (targetNode.NodeType is not (WorkflowNodeType.HumanTask or WorkflowNodeType.Approval))
                            Add(errors, "RequestChangesNodeInvalid", $"graph.nodes[{node.NodeKey}].configuration.requestChangesTargetNodeId",
                                "Requested changes can return only to a human task or approval stage.");
                        else if (targetNodeId == node.NodeId
                                 || !Traverse(targetNodeId, outgoing, edge => edge.TargetNodeId).Contains(node.NodeId))
                            Add(errors, "RequestChangesNodeNotEarlier", $"graph.nodes[{node.NodeKey}].configuration.requestChangesTargetNodeId",
                                "The requested-changes target must be an earlier stage that leads to this approval.");
                    }
                }
            }
            if (node.NodeType is WorkflowNodeType.ExternalRequest or WorkflowNodeType.RequestCorrection)
            {
                static bool Route(WorkflowEdgeDefinition edge, string outcome) =>
                    string.Equals(edge.Label?.Trim(), outcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition?.Trim(), outcome, StringComparison.OrdinalIgnoreCase);
                if (nodeOutgoing.Count(edge => Route(edge, "Completed")) != 1)
                    Add(errors, "WorkflowExternalCompletedRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "External requests require exactly one Completed route.");
                var hasDefault = nodeOutgoing.Any(edge =>
                    WorkflowDecisionEvaluator.IsDefault(edge.Condition));
                if (!hasDefault && !nodeOutgoing.Any(edge => Route(edge, "NoResponse")))
                    Add(errors, "WorkflowExternalNoResponseRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "External requests require a NoResponse route or governed default route.");
                if (!hasDefault && !nodeOutgoing.Any(edge => Route(edge, "DeliveryFailed")))
                    Add(errors, "WorkflowExternalFailureRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "External requests require a DeliveryFailed route or governed default route.");
                if (node.NodeType == WorkflowNodeType.RequestCorrection
                    && !hasDefault
                    && !nodeOutgoing.Any(edge => Route(edge, "CorrectionLimitReached")))
                    Add(errors, "WorkflowCorrectionLimitRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Correction requests require a CorrectionLimitReached route or governed default route.");
            }
            if (node.NodeType == WorkflowNodeType.RequestSignature)
            {
                static bool SignatureRoute(WorkflowEdgeDefinition edge, string outcome) =>
                    string.Equals(edge.Label?.Trim(), outcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition?.Trim(), outcome, StringComparison.OrdinalIgnoreCase);
                if (nodeOutgoing.Count(edge => SignatureRoute(edge, "Completed")) != 1)
                    Add(errors, "WorkflowSignatureCompletedRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Signature requests require exactly one Completed route.");
                var hasDefault = nodeOutgoing.Any(edge =>
                    WorkflowDecisionEvaluator.IsDefault(edge.Condition));
                if (!hasDefault && !nodeOutgoing.Any(edge =>
                        SignatureRoute(edge, "Declined") || SignatureRoute(edge, "NeedsResolution")))
                    Add(errors, "WorkflowSignatureFailureRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Signature requests require a Declined or NeedsResolution route, or a governed default route.");
            }
            if (node.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall)
            {
                static bool IntegrationRoute(WorkflowEdgeDefinition edge, string outcome) =>
                    string.Equals(edge.Label?.Trim(), outcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition?.Trim(), outcome, StringComparison.OrdinalIgnoreCase);
                if (nodeOutgoing.Count(edge => IntegrationRoute(edge, "Succeeded")) != 1)
                    Add(errors, "WorkflowIntegrationSuccessRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Integration nodes require exactly one Succeeded route.");
                if (!nodeOutgoing.Any(edge => WorkflowDecisionEvaluator.IsDefault(edge.Condition))
                    && !nodeOutgoing.Any(edge => IntegrationRoute(edge, "NeedsResolution")))
                    Add(errors, "WorkflowIntegrationFailureRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Integration nodes require a NeedsResolution route or governed default route.");
            }
            if (node.NodeType == WorkflowNodeType.GenerateDocument)
            {
                static bool GenerationRoute(WorkflowEdgeDefinition edge, string outcome) =>
                    string.Equals(edge.Label?.Trim(), outcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition?.Trim(), outcome, StringComparison.OrdinalIgnoreCase);
                if (nodeOutgoing.Count(edge => GenerationRoute(edge, "Succeeded")) != 1)
                    Add(errors, "WorkflowGenerationSuccessRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Document generation requires exactly one Succeeded route.");
                if (!nodeOutgoing.Any(edge => WorkflowDecisionEvaluator.IsDefault(edge.Condition))
                    && !nodeOutgoing.Any(edge => GenerationRoute(edge, "NeedsResolution")))
                    Add(errors, "WorkflowGenerationFailureRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Document generation requires a NeedsResolution route or governed default route.");
            }
            if (node.NodeType == WorkflowNodeType.SlaGate)
            {
                static bool SlaRoute(WorkflowEdgeDefinition edge, string outcome) =>
                    string.Equals(edge.Label?.Trim(), outcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition?.Trim(), outcome, StringComparison.OrdinalIgnoreCase);
                if (nodeOutgoing.Count(edge => SlaRoute(edge, "WithinSla")) != 1)
                    Add(errors, "WorkflowSlaWithinRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "SLA gates require exactly one WithinSla route.");
                if (!nodeOutgoing.Any(edge => WorkflowDecisionEvaluator.IsDefault(edge.Condition))
                    && nodeOutgoing.Count(edge => SlaRoute(edge, "Breached")) != 1)
                    Add(errors, "WorkflowSlaBreachRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "SLA gates require a Breached route or governed default route.");
            }
            if (node.NodeType == WorkflowNodeType.ValidateEvidence)
            {
                static bool EvidenceRoute(WorkflowEdgeDefinition edge, string outcome) =>
                    string.Equals(edge.Label?.Trim(), outcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition?.Trim(), outcome, StringComparison.OrdinalIgnoreCase);
                if (nodeOutgoing.Count(edge => EvidenceRoute(edge, "Accepted")) != 1)
                    Add(errors, "WorkflowEvidenceAcceptedRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Evidence validation requires exactly one Accepted route.");
                var hasDefault = nodeOutgoing.Any(edge =>
                    WorkflowDecisionEvaluator.IsDefault(edge.Condition));
                if (!hasDefault && !nodeOutgoing.Any(edge => EvidenceRoute(edge, "Rejected")))
                    Add(errors, "WorkflowEvidenceRejectedRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Evidence validation requires a Rejected route or governed default route.");
                if (!hasDefault && !nodeOutgoing.Any(edge => EvidenceRoute(edge, "NeedsReview")))
                    Add(errors, "WorkflowEvidenceReviewRouteRequired",
                        $"graph.nodes[{node.NodeKey}]",
                        "Evidence validation requires a NeedsReview route or governed default route.");
            }
            if (node.NodeType == WorkflowNodeType.ParallelSplit && nodeOutgoing.Length < 2)
                Add(errors, "ParallelBranchesRequired", $"graph.nodes[{node.NodeKey}]", "A parallel split requires at least two outgoing branches.");
            if (node.NodeType == WorkflowNodeType.ParallelJoin)
            {
                if (nodeIncoming.Length < 2)
                    Add(errors, "ParallelJoinInputsRequired", $"graph.nodes[{node.NodeKey}]", "A parallel join requires at least two incoming branches.");
                if (nodeOutgoing.Length != 1)
                    Add(errors, "ParallelJoinOutputRequired", $"graph.nodes[{node.NodeKey}]", "A parallel join requires exactly one outgoing connection.");
            }
            if (node.NodeType == WorkflowNodeType.RepeatUntil)
                ValidateRepeatRoutes(node, nodeOutgoing, byId, outgoing, edges, errors);
        }

        var reachable = Traverse(starts[0].NodeId, outgoing, edge => edge.TargetNodeId);
        foreach (var node in nodes.Where(node => !reachable.Contains(node.NodeId)))
            Add(errors, "NodeUnreachable", $"graph.nodes[{node.NodeKey}]", "The node is not reachable from the start.");

        var reverse = edges.GroupBy(edge => edge.TargetNodeId).ToDictionary(group => group.Key, group => group.ToArray());
        var canReachEnd = new HashSet<Guid>();
        foreach (var end in ends)
            canReachEnd.UnionWith(Traverse(end.NodeId, reverse, edge => edge.SourceNodeId));
        foreach (var node in nodes.Where(node => !canReachEnd.Contains(node.NodeId)))
            Add(errors, "NoPathToEnd", $"graph.nodes[{node.NodeKey}]", "The node has no path to an end node.");

        var ungovernedEdges = edges.Where(edge => !IsGovernedRepeatEdge(edge, byId)).ToArray();
        var ungovernedOutgoing = ungovernedEdges.GroupBy(edge => edge.SourceNodeId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        if (HasCycle(starts[0].NodeId, ungovernedOutgoing))
            Add(errors, "WorkflowCycleUnsupported", "graph.edges", "Workflow cycles are not supported. Use a governed retry or escalation instead.");
        foreach (var split in nodes.Where(node => node.NodeType == WorkflowNodeType.ParallelSplit))
        {
            var branches = (outgoing.GetValueOrDefault(split.NodeId) ?? [])
                .Select(edge => Traverse(edge.TargetNodeId, outgoing, candidate => candidate.TargetNodeId)).ToArray();
            if (branches.Length < 2) continue;
            var common = new HashSet<Guid>(branches[0]);
            foreach (var branch in branches.Skip(1)) common.IntersectWith(branch);
            if (!nodes.Any(node => node.NodeType == WorkflowNodeType.ParallelJoin && common.Contains(node.NodeId)))
                Add(errors, "ParallelJoinRequired", $"graph.nodes[{split.NodeKey}]", "Every parallel branch must converge at a common parallel join.");
        }
    }

    private static void ValidateAuthoring(
        WorkflowAuthoringMetadata? authoring,
        IReadOnlyDictionary<Guid, WorkflowNodeDefinition> nodes,
        List<WorkflowValidationError> errors)
    {
        if (authoring is null) return;
        if (authoring.Version != WorkflowAuthoringContractVersions.Current)
            Add(errors, "WorkflowAuthoringVersionUnsupported", "graph.authoring.version",
                "This Workflow's visual authoring information uses an unsupported version.");
        if (authoring.Blocks.Count > 100)
            Add(errors, "WorkflowBlockLimitExceeded", "graph.authoring.blocks",
                "A Workflow may contain at most 100 reusable blocks.");

        var claimedNodes = new HashSet<Guid>();
        foreach (var (block, index) in authoring.Blocks.Select((value, index) => (value, index)))
        {
            var path = $"graph.authoring.blocks[{index}]";
            if (string.IsNullOrWhiteSpace(block.Name) || block.Name.Trim().Length > 120)
                Add(errors, "WorkflowBlockNameInvalid", $"{path}.name", "Give the reusable block a name with 120 characters or fewer.");
            if (block.NodeIds.Count == 0 || block.NodeIds.Any(id => !nodes.ContainsKey(id)))
                Add(errors, "WorkflowBlockNodeMissing", $"{path}.nodeIds", "Every step in this reusable block must exist in the Workflow.");
            if (!block.NodeIds.Contains(block.EntryNodeId))
                Add(errors, "WorkflowBlockEntryMissing", $"{path}.entryNodeId", "Choose a first step that belongs to this reusable block.");
            if (block.ExitNodeIds.Count == 0 || block.ExitNodeIds.Any(id => !block.NodeIds.Contains(id)))
                Add(errors, "WorkflowBlockExitMissing", $"{path}.exitNodeIds", "Choose at least one final step that belongs to this reusable block.");
            foreach (var nodeId in block.NodeIds)
                if (!claimedNodes.Add(nodeId))
                    Add(errors, "WorkflowBlockOverlap", $"{path}.nodeIds", "A step can belong to only one reusable block.");
        }
        if (authoring.Blocks.Select(block => block.BlockInstanceId).Distinct().Count() != authoring.Blocks.Count)
            Add(errors, "WorkflowBlockIdDuplicate", "graph.authoring.blocks", "Every reusable block on the canvas must have a unique identity.");
    }

    private static bool IsGovernedRepeatEdge(
        WorkflowEdgeDefinition edge,
        IReadOnlyDictionary<Guid, WorkflowNodeDefinition> nodes) =>
        nodes.TryGetValue(edge.SourceNodeId, out var source)
        && source.NodeType == WorkflowNodeType.RepeatUntil
        && string.Equals(edge.Label?.Trim(), "Repeat", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParse(source.Configuration.GetValueOrDefault("repeatTargetNodeId"), out var target)
        && target == edge.TargetNodeId;

    private static void ValidateRepeatPolicy(
        WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        var condition = node.Configuration.GetValueOrDefault("successCondition");
        if (string.IsNullOrWhiteSpace(condition))
            Add(errors, "WorkflowRepeatConditionRequired", $"{path}.successCondition",
                "Describe the condition that means repetition is complete.");
        else if (!WorkflowDecisionEvaluator.IsValidStructuredCondition(condition)
                 || WorkflowDecisionEvaluator.IsDefault(condition))
            Add(errors, "WorkflowRepeatConditionInvalid", $"{path}.successCondition",
                "Complete the repeat-until condition using the governed condition builder.");
        if (!int.TryParse(node.Configuration.GetValueOrDefault("maximumIterations"), out var maximum)
            || maximum is < 1 or > 20)
            Add(errors, "WorkflowRepeatMaximumInvalid", $"{path}.maximumIterations",
                "Choose a maximum of 1 to 20 attempts.");
        var deadline = node.Configuration.GetValueOrDefault("overallDeadline");
        if (string.IsNullOrWhiteSpace(deadline)
            || !ValidDurationWithin(deadline, TimeSpan.FromMinutes(1), TimeSpan.FromDays(365)))
            Add(errors, "WorkflowRepeatDeadlineInvalid", $"{path}.overallDeadline",
                "Choose an overall deadline between one minute and 365 days.");
        var delay = node.Configuration.GetValueOrDefault("delayBetweenIterations");
        if (!string.IsNullOrWhiteSpace(delay)
            && !ValidDurationWithin(delay, TimeSpan.Zero, TimeSpan.FromDays(30)))
            Add(errors, "WorkflowRepeatDelayInvalid", $"{path}.delayBetweenIterations",
                "Choose a delay no longer than 30 days.");
        if (!int.TryParse(node.Configuration.GetValueOrDefault("maximumReminders") ?? "0", out var reminders)
            || reminders is < 0 or > 20)
            Add(errors, "WorkflowRepeatReminderMaximumInvalid", $"{path}.maximumReminders",
                "Choose zero to 20 reminders.");
        var reminderInterval = node.Configuration.GetValueOrDefault("reminderInterval");
        if (reminders > 0 && (string.IsNullOrWhiteSpace(reminderInterval)
                              || !ValidDurationWithin(reminderInterval, TimeSpan.FromMinutes(1), TimeSpan.FromDays(30))))
            Add(errors, "WorkflowRepeatReminderScheduleRequired", $"{path}.reminderInterval",
                "Choose how often bounded reminders are sent.");
        if (!Guid.TryParse(node.Configuration.GetValueOrDefault("repeatTargetNodeId"), out var target)
            || target == Guid.Empty)
            Add(errors, "WorkflowRepeatTargetRequired", $"{path}.repeatTargetNodeId",
                "Choose the first action that should repeat.");
    }

    private static void ValidateRepeatRoutes(
        WorkflowNodeDefinition node,
        IReadOnlyList<WorkflowEdgeDefinition> nodeOutgoing,
        IReadOnlyDictionary<Guid, WorkflowNodeDefinition> nodes,
        IReadOnlyDictionary<Guid, WorkflowEdgeDefinition[]> outgoing,
        IReadOnlyList<WorkflowEdgeDefinition> edges,
        List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{node.NodeKey}]";
        static bool Route(WorkflowEdgeDefinition edge, string label) =>
            string.Equals(edge.Label?.Trim(), label, StringComparison.OrdinalIgnoreCase);
        foreach (var route in new[] { "Satisfied", "Repeat", "LimitReached", "TimedOut", "NeedsAttention" })
            if (nodeOutgoing.Count(edge => Route(edge, route)) != 1)
                Add(errors, $"WorkflowRepeat{route}RouteRequired", path,
                    $"Repeat until requires exactly one {route} route.");
        if (!Guid.TryParse(node.Configuration.GetValueOrDefault("repeatTargetNodeId"), out var target)
            || !nodes.ContainsKey(target)) return;
        var repeatEdge = nodeOutgoing.FirstOrDefault(edge => Route(edge, "Repeat"));
        if (repeatEdge is null || repeatEdge.TargetNodeId != target)
            Add(errors, "WorkflowRepeatTargetMismatch", $"{path}.configuration.repeatTargetNodeId",
                "The Repeat route must return to the selected first action.");

        var nonRepeatEdges = edges.Where(edge => !IsGovernedRepeatEdge(edge, nodes)).ToArray();
        var forward = nonRepeatEdges.GroupBy(edge => edge.SourceNodeId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        if (!Traverse(target, forward, edge => edge.TargetNodeId).Contains(node.NodeId))
            Add(errors, "WorkflowRepeatBodyDoesNotReturn", path,
                "The selected repeat action must lead back to this Repeat until step.");

        var reverse = nonRepeatEdges.GroupBy(edge => edge.TargetNodeId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var reachesRepeat = Traverse(node.NodeId, reverse, edge => edge.SourceNodeId);
        var body = Traverse(target, forward, edge => edge.TargetNodeId);
        body.IntersectWith(reachesRepeat);
        var repeatsExternalEffect = body.Select(id => nodes.GetValueOrDefault(id)).Any(candidate =>
            candidate?.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall
                or WorkflowNodeType.SendEmail or WorkflowNodeType.SendSms
                or WorkflowNodeType.GenerateDocument or WorkflowNodeType.RequestSignature);
        var idempotency = node.Configuration.GetValueOrDefault("idempotencyPolicy");
        if (repeatsExternalEffect && idempotency is not ("PerIteration" or "ExternalKeyRequired"))
            Add(errors, "WorkflowRepeatIdempotencyRequired", $"{path}.configuration.idempotencyPolicy",
                "Choose an idempotency policy before repeating an external action.");
    }

    private static void ValidateParallelJoin(WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var rule = node.Configuration.GetValueOrDefault("joinRule") ?? "Everyone";
        if (rule is not ("Everyone" or "Any" or "Minimum"))
            Add(errors, "ParallelJoinRuleInvalid", $"graph.nodes[{index}].configuration.joinRule", "Choose a supported parallel join rule.");
        if (rule == "Minimum" && (!int.TryParse(node.Configuration.GetValueOrDefault("minimumBranches"), out var minimum) || minimum < 1))
            Add(errors, "ParallelJoinMinimumInvalid", $"graph.nodes[{index}].configuration.minimumBranches", "Minimum branches must be at least one.");
    }

    private static void ValidateFinalOutcome(WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var outcome = node.Configuration.GetValueOrDefault("finalOutcome");
        if (!string.IsNullOrWhiteSpace(outcome)
            && outcome is not ("Completed" or "Approved" or "Rejected" or "ChangesRequested"))
            Add(errors, "WorkflowFinalOutcomeInvalid", $"graph.nodes[{index}].configuration.finalOutcome",
                "Choose Completed, Approved, Rejected, Changes requested, or infer the outcome from the last decision.");
    }

    private static void ValidateTrigger(WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        var policy = WorkflowTriggerPolicy.FromGraph(new([node], []));
        var configuredMode = node.Configuration.GetValueOrDefault("triggerMode");
        if (!string.IsNullOrWhiteSpace(configuredMode)
            && !Enum.TryParse<WorkflowTriggerMode>(configuredMode, true, out _))
            Add(errors, "WorkflowTriggerModeInvalid", $"{path}.triggerMode", "Choose Automatic, Conditional, or Manual start.");
        if (!string.Equals(policy.Event, "DocumentCreated", StringComparison.OrdinalIgnoreCase))
            Add(errors, "WorkflowTriggerEventInvalid", $"{path}.triggerEvent", "Document created is the supported start event.");
        if (policy.Mode == WorkflowTriggerMode.Conditional)
        {
            if (string.IsNullOrWhiteSpace(policy.Condition))
                Add(errors, "WorkflowTriggerConditionRequired", $"{path}.triggerCondition", "Add at least one document start condition.");
            else if (!WorkflowDecisionEvaluator.IsValidStructuredCondition(policy.Condition)
                     || WorkflowDecisionEvaluator.IsDefault(policy.Condition))
                Add(errors, "WorkflowTriggerConditionInvalid", $"{path}.triggerCondition", "The document start condition is incomplete or invalid.");
        }
        var configuredPermission = node.Configuration.GetValueOrDefault("manualStartPermission");
        if (!string.IsNullOrWhiteSpace(configuredPermission)
            && !Enum.TryParse<WorkflowManualStartPermission>(configuredPermission, true, out _))
            Add(errors, "WorkflowManualPermissionInvalid", $"{path}.manualStartPermission", "Choose room members, document managers, or tenant administrators.");
        var terminationPolicy = node.Configuration.GetValueOrDefault("terminationPolicy") ?? "TenantAdministrators";
        if (terminationPolicy is not ("Disabled" or "Initiator" or "Participants" or "TenantAdministrators"))
            Add(errors, "WorkflowTerminationPolicyInvalid", $"{path}.terminationPolicy", "Choose who may terminate a running workflow.");
        var terminationReason = node.Configuration.GetValueOrDefault("terminationReasonRequirement") ?? "Required";
        if (terminationReason is not ("Optional" or "Required"))
            Add(errors, "WorkflowTerminationReasonPolicyInvalid", $"{path}.terminationReasonRequirement", "Choose whether a termination reason is required.");
    }

    private static void ValidateTaskGovernance(
        WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        var configured = node.Configuration.GetValueOrDefault("allowedActions");
        var defaults = node.NodeType == WorkflowNodeType.Approval
            ? string.Equals(node.Configuration.GetValueOrDefault("requestChangesEnabled"), "true", StringComparison.OrdinalIgnoreCase)
                ? new[] { "Approved", "Rejected", "ChangesRequested", "Comment" }
                : new[] { "Approved", "Rejected", "Comment" }
            : new[] { "Completed", "Comment" };
        var actions = string.IsNullOrWhiteSpace(configured)
            ? defaults
            : configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var allowed = node.NodeType == WorkflowNodeType.Approval
            ? new HashSet<string>(["Approved", "Rejected", "ChangesRequested", "Comment"], StringComparer.Ordinal)
            : new HashSet<string>(["Completed", "Comment"], StringComparer.Ordinal);
        if (actions.Length == 0 || actions.Any(action => !allowed.Contains(action)))
            Add(errors, "WorkflowAllowedActionsInvalid", $"{path}.allowedActions", "Choose supported actions for this task.");
        if (!actions.Any(action => action is "Approved" or "Rejected" or "ChangesRequested" or "Completed"))
            Add(errors, "WorkflowCompletionActionRequired", $"{path}.allowedActions", "Enable at least one action that can complete the task.");
        if (actions.Contains("ChangesRequested", StringComparer.Ordinal)
            && !string.Equals(node.Configuration.GetValueOrDefault("requestChangesEnabled"), "true", StringComparison.OrdinalIgnoreCase))
            Add(errors, "WorkflowRequestChangesActionUnavailable", $"{path}.allowedActions", "Enable Request changes before allowing that action.");
        foreach (var key in new[] { "approvedActionLabel", "rejectedActionLabel", "requestChangesActionLabel", "completedActionLabel" })
            if (node.Configuration.GetValueOrDefault(key)?.Trim().Length > 80)
                Add(errors, "WorkflowActionLabelTooLong", $"{path}.{key}", "Action labels cannot exceed 80 characters.");
        var visibility = node.Configuration.GetValueOrDefault("commentVisibility") ?? "ParticipantsAndAdministrators";
        if (visibility is not ("Participants" or "ParticipantsAndAdministrators" or "AllDocumentUsers" or "AdministratorsOnly"))
            Add(errors, "WorkflowCommentVisibilityInvalid", $"{path}.commentVisibility", "Choose a supported comment visibility policy.");
        var notifications = node.Configuration.GetValueOrDefault("previousParticipantNotifications") ?? "OnResubmission";
        if (notifications is not ("Never" or "OnResubmission" or "OnEveryDecision"))
            Add(errors, "WorkflowPreviousParticipantNotificationInvalid", $"{path}.previousParticipantNotifications", "Choose when previous participants are notified.");
    }

    private static void ValidateAutomation(WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        if (node.NodeType == WorkflowNodeType.SetMetadata)
        {
            if (string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("fieldKey")))
                Add(errors, "MetadataFieldRequired", $"{path}.fieldKey", "Choose a metadata field key.");
            var hasLiteral = node.Configuration.ContainsKey("fieldValue");
            var expression = node.Configuration.GetValueOrDefault("fieldExpressionJson");
            var hasExpression = !string.IsNullOrWhiteSpace(expression);
            if (!hasLiteral && !hasExpression)
                Add(errors, "MetadataValueRequired", $"{path}.fieldValue",
                    "Enter a literal value or deterministic metadata expression.");
            if (hasLiteral && hasExpression)
                Add(errors, "MetadataValueSourceConflict", $"{path}.fieldExpressionJson",
                    "Set Metadata must use either a literal value or an expression, not both.");
            if (hasExpression)
            {
                try { _ = WorkflowMetadataExpression.ReferencedFields(expression!); }
                catch (WorkflowMetadataExpressionException exception)
                {
                    Add(errors, "MetadataExpressionInvalid", $"{path}.fieldExpressionJson",
                        exception.Message);
                }
            }
        }
        if (node.NodeType == WorkflowNodeType.ChangeDocumentStatus
            && node.Configuration.GetValueOrDefault("documentStatus") is not ("Active" or "Archived" or "Quarantined"))
            Add(errors, "DocumentStatusInvalid", $"{path}.documentStatus", "Choose Active, Archived, or Quarantined.");
        if (node.NodeType == WorkflowNodeType.MoveDocument
            && !string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("folderId"))
            && !Guid.TryParse(node.Configuration.GetValueOrDefault("folderId"), out _))
            Add(errors, "DocumentFolderInvalid", $"{path}.folderId", "Enter a valid destination folder identifier or leave it empty for room root.");
        if (node.NodeType == WorkflowNodeType.AssignOwner)
        {
            var source = node.Configuration.GetValueOrDefault("ownerSource") ?? "Initiator";
            if (source is not ("Initiator" or "User"))
                Add(errors, "DocumentOwnerSourceInvalid", $"{path}.ownerSource", "Choose the workflow initiator or a specific user.");
            if (source == "User" && string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("ownerUserId")))
                Add(errors, "DocumentOwnerRequired", $"{path}.ownerUserId", "Choose a document owner.");
        }
    }

    private static void ValidateTaskSla(WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        var due = node.Configuration.GetValueOrDefault("dueDuration");
        if (!string.IsNullOrWhiteSpace(due) && !ValidDuration(due))
            Add(errors, "TaskDueDurationInvalid", $"{path}.dueDuration", "Use an ISO-8601 duration such as PT24H.");
        foreach (var key in new[] { "reminderBefore", "escalationAfter" })
        {
            var value = node.Configuration.GetValueOrDefault(key);
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(due))
                Add(errors, "TaskSlaDueRequired", $"{path}.{key}", "Set a due duration before configuring reminders or escalation.");
            else if (!string.IsNullOrWhiteSpace(value) && !ValidDuration(value))
                Add(errors, "TaskSlaDurationInvalid", $"{path}.{key}", "Use an ISO-8601 duration such as PT4H.");
        }

        var overdueAction = node.Configuration.GetValueOrDefault("overdueAction")?.Trim();
        var overdueAfter = node.Configuration.GetValueOrDefault("overdueAfter")?.Trim();
        if (string.IsNullOrWhiteSpace(overdueAction) && !string.IsNullOrWhiteSpace(overdueAfter))
            Add(errors, "TaskSlaOverdueActionRequired", $"{path}.overdueAction", "Choose what happens when the task is overdue.");
        if (string.IsNullOrWhiteSpace(overdueAction)) return;

        var allowedActions = new HashSet<string>(
            ["Notify", "Reassign", "Escalation", "AutoApprove", "AutoReject", "Terminate"],
            StringComparer.Ordinal);
        if (!allowedActions.Contains(overdueAction))
        {
            Add(errors, "TaskSlaOverdueActionInvalid", $"{path}.overdueAction", "Choose a supported overdue action.");
            return;
        }
        if (string.IsNullOrWhiteSpace(due))
            Add(errors, "TaskSlaDueRequired", $"{path}.overdueAction", "Set a due duration before configuring an overdue action.");
        if (string.IsNullOrWhiteSpace(overdueAfter))
            Add(errors, "TaskSlaOverdueDurationRequired", $"{path}.overdueAfter", "Set how long after the due time this action runs.");
        else if (!ValidDuration(overdueAfter))
            Add(errors, "TaskSlaDurationInvalid", $"{path}.overdueAfter", "Use an ISO-8601 duration such as PT2H.");

        if (overdueAction is "Notify" or "Escalation"
            && string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("overdueRecipient")))
            Add(errors, "TaskSlaRecipientRequired", $"{path}.overdueRecipient", "Choose who receives the overdue notification.");
        if (overdueAction == "Reassign"
            && node.Configuration.GetValueOrDefault("overdueRole") is not ("Member" or "Viewer" or "TenantAdministrator"))
            Add(errors, "TaskSlaReassignmentRoleRequired", $"{path}.overdueRole", "Choose the role that receives the overdue task.");

        var isAutomaticDecision = overdueAction is "AutoApprove" or "AutoReject" or "Terminate";
        if (isAutomaticDecision
            && !string.Equals(node.Configuration.GetValueOrDefault("automaticDecisionConfirmed"), "true", StringComparison.OrdinalIgnoreCase))
            Add(errors, "TaskSlaAutomaticDecisionConfirmationRequired", $"{path}.automaticDecisionConfirmed",
                "An administrator must explicitly confirm this automatic decision before activation.");
        if (isAutomaticDecision
            && string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("overdueReason")))
            Add(errors, "TaskSlaAutomaticDecisionReasonRequired", $"{path}.overdueReason",
                "Record the governance reason for this automatic decision.");
        if (node.Configuration.GetValueOrDefault("overdueReason")?.Trim().Length > 1_000)
            Add(errors, "TaskSlaAutomaticDecisionReasonTooLong", $"{path}.overdueReason",
                "The automatic-decision reason cannot exceed 1000 characters.");
        if ((overdueAction is "AutoApprove" or "AutoReject") && node.NodeType != WorkflowNodeType.Approval)
            Add(errors, "TaskSlaAutomaticApprovalRequiresApproval", $"{path}.overdueAction",
                "Automatic approval decisions can only be configured on Approval nodes.");
        if ((overdueAction is "AutoApprove" or "AutoReject")
            && string.Equals(node.Configuration.GetValueOrDefault("signatureRequirement"), "Required", StringComparison.Ordinal))
            Add(errors, "TaskSlaAutomaticDecisionSignatureConflict", $"{path}.overdueAction",
                "A governed signature cannot be bypassed by an automatic approval decision.");
    }

    private static void ValidateAdvancedNode(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        string? Value(string key) => node.Configuration.GetValueOrDefault(key)?.Trim();
        void Required(string key, string code, string message)
        {
            if (string.IsNullOrWhiteSpace(Value(key))) Add(errors, code, $"{path}.{key}", message);
        }

        foreach (var key in new[] { "participantRoleCode", "requirementCode" })
            ValidateStableConfigurationCode(node, index, key, errors);

        switch (node.NodeType)
        {
            case WorkflowNodeType.ResolveParticipant:
                Required("participantRoleCode", "WorkflowParticipantRoleRequired", "Choose the participant role to resolve.");
                Required("resolutionSource", "WorkflowParticipantSourceRequired", "Choose a governed participant resolution source.");
                if (!string.IsNullOrWhiteSpace(Value("resolutionSource"))
                    && Value("resolutionSource") is not ("DocumentField" or "FormSubmission"
                        or "PortalIdentity" or "EmailIngestion" or "Api" or "Integration" or "Employee"))
                    Add(errors, "WorkflowParticipantSourceInvalid", $"{path}.resolutionSource",
                        "Choose DocumentField, FormSubmission, PortalIdentity, EmailIngestion, Api, Integration, or Employee.");
                break;
            case WorkflowNodeType.UpdateParticipant:
                Required("participantRoleCode", "WorkflowParticipantRoleRequired", "Choose the participant role to update.");
                Required("mappingJson", "WorkflowParticipantMappingRequired", "Map at least one governed participant value.");
                ValidateParticipantMapping(node, index, errors);
                break;
            case WorkflowNodeType.ExternalRequest:
                Required("participantRoleCode", "WorkflowParticipantRoleRequired", "Choose the participant role that receives the request.");
                Required("requestTemplateKey", "WorkflowExternalRequestTemplateRequired", "Choose a governed external request template.");
                if (Value("requestKind") == "Evidence")
                    Required("requirementCode", "WorkflowEvidenceRequirementCodeRequired",
                        "Choose the evidence requirement fulfilled by this request.");
                if (Value("requestKind") == "Information")
                    foreach (var message in WorkflowExternalInformationSchema.Validate(
                                 Value("informationFieldsJson")))
                        Add(errors, "WorkflowExternalInformationSchemaInvalid",
                            $"{path}.informationFieldsJson", message);
                if (!string.IsNullOrWhiteSpace(Value("requestKind"))
                    && Value("requestKind") is not ("Information" or "Evidence"))
                    Add(errors, "WorkflowExternalRequestKindInvalid", $"{path}.requestKind",
                        "Choose Information or Evidence. Use Request Correction or Request Signature for those governed outcomes.");
                ValidateBoundedExternalPolicy(node, index, errors);
                break;
            case WorkflowNodeType.EvidenceRequirement:
                Required("requirementCode", "WorkflowEvidenceRequirementCodeRequired", "Choose a stable evidence requirement code.");
                Required("requirementLabel", "WorkflowEvidenceRequirementLabelRequired", "Name the evidence requirement.");
                if (Value("requirementLabel")?.Length > 200)
                    Add(errors, "WorkflowEvidenceRequirementLabelTooLong",
                        $"{path}.requirementLabel", "Evidence requirement labels cannot exceed 200 characters.");
                ValidatePositiveBound(node, index, "minimumFileCount", 0, 100, errors);
                ValidatePositiveBound(node, index, "maximumFileCount", 1, 100, errors);
                ValidatePositiveBound(node, index, "maximumFileSizeBytes", 1, 104_857_600, errors);
                if (int.TryParse(Value("minimumFileCount"), out var minimum)
                    && int.TryParse(Value("maximumFileCount"), out var maximum)
                    && minimum > maximum)
                    Add(errors, "WorkflowEvidenceFileCountRangeInvalid", $"{path}.maximumFileCount",
                        "Maximum file count must be greater than or equal to minimum file count.");
                var mediaTypes = (Value("acceptedMediaTypes") ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (mediaTypes.Length > 50 || mediaTypes.Any(value => value.Length > 200
                        || !value.Contains('/') || value.Any(char.IsWhiteSpace)))
                    Add(errors, "WorkflowEvidenceMediaTypesInvalid", $"{path}.acceptedMediaTypes",
                        "Enter at most 50 bounded comma-separated media types.");
                foreach (var key in new[] { "requirementRuleJson", "destinationJson", "verificationPolicyJson",
                             "reminderPolicyJson", "correctionPolicyJson" })
                    ValidateJsonObjectConfiguration(node, index, key, errors);
                ValidateEvidenceVerificationPolicy(node, index, errors);
                var requirementRule = Value("requirementRuleJson");
                if (!string.IsNullOrWhiteSpace(requirementRule)
                    && !WorkflowDecisionEvaluator.IsValidStructuredCondition(requirementRule))
                    Add(errors, "WorkflowEvidenceRequirementRuleInvalid",
                        $"{path}.requirementRuleJson",
                        "Use a deterministic field condition with at least one bounded rule.");
                var evidenceDue = Value("dueDuration");
                if (!string.IsNullOrWhiteSpace(evidenceDue)
                    && !ValidDurationWithin(evidenceDue, TimeSpan.FromMinutes(1), TimeSpan.FromDays(90)))
                    Add(errors, "WorkflowEvidenceDueDurationInvalid", $"{path}.dueDuration",
                        "Use a bounded ISO-8601 duration such as P5D.");
                break;
            case WorkflowNodeType.WaitForEvidence:
                Required("gateRuleJson", "WorkflowEvidenceGateRequired", "Configure a bounded evidence gate rule.");
                ValidateEvidenceGate(node, index, errors);
                break;
            case WorkflowNodeType.ValidateEvidence:
                Required("requirementCode", "WorkflowEvidenceRequirementCodeRequired", "Choose the evidence requirement to validate.");
                Required("validationPolicyKey", "WorkflowEvidenceValidationPolicyRequired", "Choose a governed validation policy.");
                break;
            case WorkflowNodeType.RequestCorrection:
                Required("requirementCode", "WorkflowEvidenceRequirementCodeRequired", "Choose the evidence requirement that needs correction.");
                ValidateBoundedExternalPolicy(node, index, errors);
                break;
            case WorkflowNodeType.SendEmail:
            case WorkflowNodeType.SendSms:
                Required("participantRoleCode", "WorkflowParticipantRoleRequired", "Choose the participant role that receives the communication.");
                Required("messageTemplateKey", "WorkflowCommunicationTemplateRequired", "Choose a governed communication template.");
                break;
            case WorkflowNodeType.GenerateDocument:
                Required("templateId", "WorkflowDocumentTemplateRequired", "Choose a governed document template.");
                Required("destination", "WorkflowGeneratedDestinationRequired", "Choose the generated content destination.");
                ValidatePositiveBound(node, index, "maximumAttempts", 1, 20, errors);
                break;
            case WorkflowNodeType.OcrClassificationExtraction:
                Required("processingProfileKey", "WorkflowProcessingProfileRequired", "Choose a governed processing profile.");
                break;
            case WorkflowNodeType.InsuranceClaimDecision:
                Required("policyCode", "WorkflowInsuranceDecisionPolicyRequired",
                    "Choose an active tenant-governed insurance decision policy.");
                if (Value("policyCode")?.Length > 80)
                    Add(errors, "WorkflowInsuranceDecisionPolicyInvalid", $"{path}.policyCode",
                        "Insurance decision policy code cannot exceed 80 characters.");
                foreach (var key in new[] { "claimIdFieldKey", "policyInForceFieldKey",
                             "coverageConfirmedFieldKey", "duplicateScoreFieldKey",
                             "fraudScoreFieldKey", "requestedReserveAmountFieldKey",
                             "reserveAuthorityAmountFieldKey", "requestedPaymentAmountFieldKey",
                             "paymentAuthorityAmountFieldKey", "currencyFieldKey",
                             "claimStatusFieldKey", "businessApprovalReferenceFieldKey" })
                    if (Value(key)?.Length > 120)
                        Add(errors, "WorkflowInsuranceDecisionFieldKeyInvalid", $"{path}.{key}",
                            "Insurance decision metadata field keys cannot exceed 120 characters.");
                break;
            case WorkflowNodeType.RequestSignature:
                Required("participantRoleCode", "WorkflowParticipantRoleRequired", "Choose the signer participant role.");
                Required("providerConnectionId", "WorkflowSignatureProviderRequired", "Choose a configured signature provider connection.");
                var signatureSource = Value("source") ?? "PrimaryContent";
                if (signatureSource is not ("PrimaryContent" or "GeneratedDocument" or "ExistingContent"))
                    Add(errors, "WorkflowSignatureSourceInvalid", $"{path}.source",
                        "Choose PrimaryContent, GeneratedDocument, or ExistingContent.");
                if (signatureSource == "GeneratedDocument")
                    Required("sourceNodeKey", "WorkflowSignatureGenerationNodeRequired",
                        "Choose the Generate Document node whose immutable output will be signed.");
                if (signatureSource == "ExistingContent")
                    ValidatePositiveBound(node, index, "contentItemOrdinal", 1, 10_000, errors);
                ValidatePositiveBound(node, index, "maximumAttempts", 1, 20, errors);
                break;
            case WorkflowNodeType.IntegrationAction:
                Required("connectionId", "WorkflowIntegrationConnectionRequired", "Choose an active integration connection.");
                Required("actionKey", "WorkflowIntegrationActionRequired", "Choose an allowlisted integration action.");
                ValidateInsuranceIntegrationFieldKeys(node, index, Value("actionKey"), errors);
                ValidatePositiveBound(node, index, "maximumAttempts", 1, 20, errors);
                break;
            case WorkflowNodeType.WebhookApiCall:
                Required("connectionId", "WorkflowIntegrationConnectionRequired", "Choose an active integration connection.");
                Required("operationKey", "WorkflowIntegrationOperationRequired", "Choose an allowlisted API operation.");
                ValidateInsuranceIntegrationFieldKeys(node, index, Value("operationKey"), errors);
                ValidatePositiveBound(node, index, "maximumAttempts", 1, 20, errors);
                if (!string.IsNullOrWhiteSpace(Value("url")))
                    Add(errors, "WorkflowDynamicDestinationProhibited", $"{path}.url",
                        "Workflow definitions cannot contain arbitrary destinations; use a configured connection operation.");
                break;
            case WorkflowNodeType.SlaGate:
                Required("dueDuration", "WorkflowSlaDurationRequired", "Set the SLA duration.");
                if (!string.IsNullOrWhiteSpace(Value("dueDuration"))
                    && !ValidDurationWithin(Value("dueDuration")!, TimeSpan.FromMinutes(1), TimeSpan.FromDays(365)))
                    Add(errors, "WorkflowSlaDurationInvalid", $"{path}.dueDuration",
                        "Use an ISO-8601 duration from one minute through one year, such as PT24H.");
                break;
            case WorkflowNodeType.AddSupportingFile:
                Required("source", "WorkflowSupportingFileSourceRequired", "Choose a governed source for the supporting file.");
                Required("destination", "WorkflowSupportingFileDestinationRequired", "Choose a content-item destination.");
                if (Value("destination")?.Length > 120)
                    Add(errors, "WorkflowSupportingFileDestinationInvalid", $"{path}.destination",
                        "Supporting-file destination cannot exceed 120 characters.");
                if (!string.IsNullOrWhiteSpace(Value("source"))
                    && Value("source") is not ("GeneratedDocument" or "Evidence" or "ExistingContent"))
                    Add(errors, "WorkflowSupportingFileSourceInvalid", $"{path}.source",
                        "Choose GeneratedDocument, Evidence, or ExistingContent.");
                if (Value("source") == "ExistingContent")
                    ValidatePositiveBound(node, index, "contentItemOrdinal", 1, 10_000, errors);
                break;
        }
    }

    private static void ValidateInsuranceIntegrationFieldKeys(
        WorkflowNodeDefinition node,
        int index,
        string? operation,
        List<WorkflowValidationError> errors)
    {
        if (!WorkflowInsurancePartyReferenceDisclosure.TryParse(
                node.Configuration, operation, out _, out var disclosureError))
            Add(errors, "WorkflowInsurancePartyReferenceDisclosureInvalid",
                $"graph.nodes[{index}].configuration.partyReferenceRoleCodesJson",
                disclosureError!);
        if (operation?.StartsWith("insurance.", StringComparison.Ordinal) != true) return;
        foreach (var key in new[] { "policyNumberFieldKey", "insuredExternalIdFieldKey",
                     "claimantExternalIdFieldKey", "lossDateFieldKey", "policyIdFieldKey",
                     "lossTypeFieldKey", "jurisdictionFieldKey", "claimIdFieldKey",
                     "currentStatusFieldKey", "targetStatusFieldKey", "approvalReferenceFieldKey",
                     "amountFieldKey", "currencyFieldKey", "payeeExternalIdFieldKey",
                     "paymentMethodCodeFieldKey", "paymentIdFieldKey" })
            if (node.Configuration.GetValueOrDefault(key)?.Trim().Length > 120)
                Add(errors, "WorkflowInsuranceIntegrationFieldKeyInvalid",
                    $"graph.nodes[{index}].configuration.{key}",
                    "Insurance integration metadata field keys cannot exceed 120 characters.");
    }

    private static void ValidateConfigurationShape(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        if (node.Configuration.Count > 100)
            Add(errors, "WorkflowNodeConfigurationLimitExceeded", path,
                "A Workflow node cannot contain more than 100 configuration properties.");
        foreach (var property in node.Configuration)
        {
            if (string.IsNullOrWhiteSpace(property.Key) || property.Key.Length > 100)
                Add(errors, "WorkflowNodeConfigurationKeyInvalid", path,
                    "Workflow node configuration keys must contain 1-100 characters.");
            if (property.Value is null || property.Value.Length > 1_000_000)
                Add(errors, "WorkflowNodeConfigurationValueInvalid", $"{path}.{property.Key}",
                    "Workflow node configuration values cannot exceed 1 MB.");
        }
    }

    private static void ValidateEvidenceVerificationPolicy(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var value = node.Configuration.GetValueOrDefault("verificationPolicyJson");
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            using var policy = JsonDocument.Parse(value);
            if (policy.RootElement.ValueKind != JsonValueKind.Object) return;
            var path = $"graph.nodes[{index}].configuration.verificationPolicyJson";
            if (policy.RootElement.TryGetProperty("allowSensitiveFieldMappings", out var allowSensitive)
                && allowSensitive.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                Add(errors, "WorkflowEvidenceSensitiveMappingPolicyInvalid", path,
                    "Sensitive evidence-field mapping permission must be boolean.");
            if (!policy.RootElement.TryGetProperty("fieldMappings", out var mappings)) return;
            if (mappings.ValueKind != JsonValueKind.Object)
            {
                Add(errors, "WorkflowEvidenceFieldMappingsInvalid", path,
                    "Evidence field mappings must be a JSON object.");
                return;
            }
            var configured = mappings.EnumerateObject().Take(51).ToArray();
            if (configured.Length > 50)
                Add(errors, "WorkflowEvidenceFieldMappingsLimitExceeded", path,
                    "Evidence analysis can map at most 50 Document fields.");
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mapping in configured.Take(50))
            {
                var target = mapping.Value.ValueKind == JsonValueKind.String
                    ? mapping.Value.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(mapping.Name) || mapping.Name.Length > 100
                    || string.IsNullOrWhiteSpace(target) || target.Length > 120)
                    Add(errors, "WorkflowEvidenceFieldMappingInvalid", path,
                        "Each evidence mapping requires a bounded analyzer key and Document field key.");
                else if (!targets.Add(target))
                    Add(errors, "WorkflowEvidenceFieldMappingTargetDuplicate", path,
                        $"Document field '{target}' may be targeted only once.");
            }
        }
        catch (JsonException)
        {
            // The shared JSON-object validator reports the syntax error.
        }
    }

    private static void ValidateStableConfigurationCode(
        WorkflowNodeDefinition node,
        int index,
        string key,
        List<WorkflowValidationError> errors)
    {
        var value = node.Configuration.GetValueOrDefault(key)?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return;
        if (value.Length > 80 || !char.IsLetter(value[0])
            || value.Any(character => !(char.IsLetterOrDigit(character)
                || character is '_' or '-' or '.')))
            Add(errors, "WorkflowConfigurationCodeInvalid",
                $"graph.nodes[{index}].configuration.{key}",
                "Use a stable code starting with a letter and containing at most 80 letters, numbers, periods, hyphens, or underscores.");
    }

    private static void ValidateAdvancedReferences(
        IReadOnlyList<WorkflowNodeDefinition> nodes,
        List<WorkflowValidationError> errors)
    {
        var definitions = nodes
            .Select((node, index) => (Node: node, Index: index))
            .Where(item => item.Node.NodeType == WorkflowNodeType.EvidenceRequirement
                && item.Node.Configuration is not null)
            .Select(item => (item.Index,
                Code: item.Node.Configuration.GetValueOrDefault("requirementCode")?.Trim()))
            .Where(item => !string.IsNullOrWhiteSpace(item.Code))
            .ToArray();
        foreach (var duplicate in definitions.GroupBy(item => item.Code!, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
            foreach (var item in duplicate)
                Add(errors, "WorkflowEvidenceRequirementCodeDuplicate",
                    $"graph.nodes[{item.Index}].configuration.requirementCode",
                    $"Evidence requirement code '{item.Code}' must be unique in this Workflow.");

        var known = definitions.Select(item => item.Code!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var generationNodes = nodes.Where(node => node.NodeType == WorkflowNodeType.GenerateDocument)
            .Select(node => node.NodeKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (node, index) in nodes.Select((value, index) => (value, index)))
        {
            if (node.Configuration is null) continue;
            var referenced = node.NodeType switch
            {
                WorkflowNodeType.ExternalRequest when string.Equals(
                    node.Configuration.GetValueOrDefault("requestKind"), "Evidence",
                    StringComparison.Ordinal) => node.Configuration.GetValueOrDefault("requirementCode")?.Trim(),
                WorkflowNodeType.ValidateEvidence or WorkflowNodeType.RequestCorrection =>
                    node.Configuration.GetValueOrDefault("requirementCode")?.Trim(),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(referenced) && !known.Contains(referenced))
                Add(errors, "WorkflowEvidenceRequirementReferenceMissing",
                    $"graph.nodes[{index}].configuration.requirementCode",
                    $"Evidence requirement code '{referenced}' is not defined by an Evidence Requirement node in this Workflow.");

            if (node.NodeType == WorkflowNodeType.RequestSignature
                && string.Equals(node.Configuration.GetValueOrDefault("source"),
                    "GeneratedDocument", StringComparison.Ordinal)
                && node.Configuration.GetValueOrDefault("sourceNodeKey")?.Trim() is { Length: > 0 } sourceNodeKey
                && !generationNodes.Contains(sourceNodeKey))
                Add(errors, "WorkflowSignatureGenerationNodeMissing",
                    $"graph.nodes[{index}].configuration.sourceNodeKey",
                    $"Generate Document node '{sourceNodeKey}' is not defined in this Workflow.");

            if (node.NodeType != WorkflowNodeType.WaitForEvidence) continue;
            foreach (var code in ReadEvidenceGateRequirementCodes(
                         node.Configuration.GetValueOrDefault("gateRuleJson")))
                if (!known.Contains(code))
                    Add(errors, "WorkflowEvidenceRequirementReferenceMissing",
                        $"graph.nodes[{index}].configuration.gateRuleJson",
                        $"Evidence gate requirement code '{code}' is not defined by an Evidence Requirement node in this Workflow.");
        }
    }

    private static IReadOnlyList<string> ReadEvidenceGateRequirementCodes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("requirementCodes", out var codes)
                   && codes.ValueKind == JsonValueKind.Array
                ? codes.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()?.Trim())
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Cast<string>().ToArray()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void ValidateStageBehavior(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var stageKey = node.Configuration.GetValueOrDefault("stageKey")?.Trim();
        if (!string.IsNullOrWhiteSpace(stageKey)
            && (stageKey.Length > 80 || !char.IsLetter(stageKey[0])
                || stageKey.Any(character => !(char.IsLetterOrDigit(character) || character is '_' or '-'))))
            Add(errors, "WorkflowStageKeyInvalid", $"graph.nodes[{index}].configuration.stageKey",
                "Stage key must start with a letter and contain at most 80 letters, numbers, hyphens, or underscores.");
        try
        {
            _ = WorkflowStageFieldPolicyParser.Parse(
                node.Configuration.GetValueOrDefault("fieldPoliciesJson"));
        }
        catch (WorkflowStagePolicyException exception)
        {
            Add(errors, "WorkflowStageFieldPolicyInvalid",
                $"graph.nodes[{index}].configuration.fieldPoliciesJson", exception.Message);
        }
    }

    private static void ValidateBoundedExternalPolicy(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        ValidatePositiveBound(node, index, "maximumReminders", 0, 20, errors);
        ValidatePositiveBound(node, index, "maximumCorrectionRounds", 0, 10, errors);
        foreach (var key in new[] { "dueDuration", "reminderInterval", "capabilityLifetime" })
        {
            var value = node.Configuration.GetValueOrDefault(key)?.Trim();
            if (!string.IsNullOrWhiteSpace(value) && !ValidDuration(value))
                Add(errors, "WorkflowExternalDurationInvalid", $"{path}.{key}",
                    "Use a bounded ISO-8601 duration such as P5D.");
        }
        if (!string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("reminderInterval"))
            && !int.TryParse(node.Configuration.GetValueOrDefault("maximumReminders"), out _))
            Add(errors, "WorkflowMaximumRemindersRequired", $"{path}.maximumReminders",
                "Set a maximum reminder count before configuring a reminder interval.");
    }

    private static void ValidateEvidenceGate(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var value = node.Configuration.GetValueOrDefault("gateRuleJson")?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            if (document.RootElement.TryGetProperty("requirementCodes", out var codes)
                && (codes.ValueKind != JsonValueKind.Array || codes.GetArrayLength() > 100
                    || codes.EnumerateArray().Any(code => code.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(code.GetString()) || code.GetString()!.Length > 100)))
                throw new JsonException();
            if (document.RootElement.TryGetProperty("minimumAccepted", out var minimum)
                && (minimum.ValueKind != JsonValueKind.Number || !minimum.TryGetInt32(out var count)
                    || count is < 1 or > 100))
                throw new JsonException();
        }
        catch (JsonException)
        {
            Add(errors, "WorkflowEvidenceGateInvalid", $"graph.nodes[{index}].configuration.gateRuleJson",
                "Use a bounded JSON object with optional requirementCodes and minimumAccepted values.");
        }
    }

    private static void ValidateParticipantMapping(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var value = node.Configuration.GetValueOrDefault("mappingJson")?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "displayName", "organizationName", "preferredChannel", "languageCode",
                "timeZoneId", "verificationStatus", "consentStatus"
            };
            var count = 0;
            var mapsTrustState = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                count++;
                mapsTrustState |= property.Name.Equals("verificationStatus", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Equals("consentStatus", StringComparison.OrdinalIgnoreCase);
                var expression = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()?.Trim() : null;
                if (!allowed.Contains(property.Name) || string.IsNullOrWhiteSpace(expression)
                    || expression.Length > 240
                    || !(expression.StartsWith("metadata.", StringComparison.OrdinalIgnoreCase)
                         || expression.StartsWith("document.", StringComparison.OrdinalIgnoreCase)
                         || expression.StartsWith("workflow.", StringComparison.OrdinalIgnoreCase)
                         || expression.StartsWith("literal:", StringComparison.OrdinalIgnoreCase)))
                    throw new JsonException();
            }
            if (count is < 1 or > 20) throw new JsonException();
            var configuredTrustPolicy = node.Configuration.GetValueOrDefault("allowTrustStateMappings");
            if (!string.IsNullOrWhiteSpace(configuredTrustPolicy)
                && !bool.TryParse(configuredTrustPolicy, out _))
                Add(errors, "WorkflowParticipantTrustMappingPolicyInvalid",
                    $"graph.nodes[{index}].configuration.allowTrustStateMappings",
                    "Participant trust-state mapping policy must be true or false.");
            if (mapsTrustState
                && !string.Equals(configuredTrustPolicy, "true", StringComparison.OrdinalIgnoreCase))
                Add(errors, "WorkflowParticipantTrustMappingConfirmationRequired",
                    $"graph.nodes[{index}].configuration.allowTrustStateMappings",
                    "Explicitly confirm any automatic consent or verification-state mapping.");
        }
        catch (JsonException)
        {
            Add(errors, "WorkflowParticipantMappingInvalid",
                $"graph.nodes[{index}].configuration.mappingJson",
                "Map one to twenty governed participant properties to metadata, document, workflow, or literal values.");
        }
    }

    private static void ValidatePositiveBound(
        WorkflowNodeDefinition node,
        int index,
        string key,
        int minimum,
        int maximum,
        List<WorkflowValidationError> errors)
    {
        var value = node.Configuration.GetValueOrDefault(key)?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return;
        if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
            Add(errors, "WorkflowBoundedValueInvalid", $"graph.nodes[{index}].configuration.{key}",
                $"Enter a whole number from {minimum} through {maximum}.");
    }

    private static void ValidateJsonObjectConfiguration(
        WorkflowNodeDefinition node,
        int index,
        string key,
        List<WorkflowValidationError> errors)
    {
        var value = node.Configuration.GetValueOrDefault(key)?.Trim();
        if (string.IsNullOrWhiteSpace(value)) return;
        try
        {
            if (value.Length > 8_192) throw new JsonException();
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
        }
        catch (JsonException)
        {
            Add(errors, "WorkflowEvidencePolicyInvalid",
                $"graph.nodes[{index}].configuration.{key}",
                "Use a JSON object no larger than 8 KB.");
        }
    }

    private static void ValidateSignatureRequirement(
        WorkflowNodeDefinition node,
        int index,
        List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        var requirement = node.Configuration.GetValueOrDefault("signatureRequirement") ?? "None";
        if (requirement is not ("None" or "Required"))
        {
            Add(errors, "WorkflowSignatureRequirementInvalid", $"{path}.signatureRequirement",
                "Choose no signature or a required governed signature.");
            return;
        }

        var configured = node.Configuration.GetValueOrDefault("signatureFieldNames") ?? string.Empty;
        var fields = configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (requirement == "None" && fields.Length > 0)
            Add(errors, "WorkflowSignatureFieldsRequireSignature", $"{path}.signatureFieldNames",
                "Enable the governed signature requirement before naming signature fields.");
        if (fields.Length > 20)
            Add(errors, "WorkflowSignatureFieldLimit", $"{path}.signatureFieldNames",
                "Configure no more than 20 signature fields.");
        if (fields.Any(field => field.Length > 100 || field.Any(char.IsControl)))
            Add(errors, "WorkflowSignatureFieldInvalid", $"{path}.signatureFieldNames",
                "Each signature field name must be 100 characters or fewer and contain printable text.");
        if (fields.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Length)
            Add(errors, "WorkflowSignatureFieldDuplicate", $"{path}.signatureFieldNames",
                "Each PDF signature field name must be unique.");

        var outcomeValue = node.Configuration.GetValueOrDefault("signatureRequiredOutcomes")
            ?? (node.NodeType == WorkflowNodeType.Approval ? "Approved" : "Completed");
        var outcomes = outcomeValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var allowed = node.NodeType == WorkflowNodeType.Approval
            ? new HashSet<string>(["Approved", "Rejected"], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(["Completed"], StringComparer.OrdinalIgnoreCase);
        if (requirement == "Required" && (outcomes.Length == 0 || outcomes.Any(outcome => !allowed.Contains(outcome))))
            Add(errors, "WorkflowSignatureOutcomeInvalid", $"{path}.signatureRequiredOutcomes",
                node.NodeType == WorkflowNodeType.Approval
                    ? "Require signatures for Approved, Rejected, or both outcomes."
                    : "Human task signatures apply to the Completed outcome.");
    }

    private static bool ValidDuration(string value)
    {
        try { return XmlConvert.ToTimeSpan(value) >= TimeSpan.Zero; }
        catch (FormatException) { return false; }
    }

    private static bool ValidDurationWithin(string value, TimeSpan minimum, TimeSpan maximum)
    {
        try
        {
            var duration = XmlConvert.ToTimeSpan(value);
            return duration >= minimum && duration <= maximum;
        }
        catch (FormatException) { return false; }
    }

    private static bool HasCycle(Guid start, IReadOnlyDictionary<Guid, WorkflowEdgeDefinition[]> adjacency)
    {
        var visited = new HashSet<Guid>();
        var active = new HashSet<Guid>();
        bool Visit(Guid node)
        {
            if (active.Contains(node)) return true;
            if (!visited.Add(node)) return false;
            active.Add(node);
            foreach (var edge in adjacency.GetValueOrDefault(node) ?? []) if (Visit(edge.TargetNodeId)) return true;
            active.Remove(node);
            return false;
        }
        return Visit(start);
    }

    private static void ValidateAssignment(
        WorkflowNodeDefinition node, int index, List<WorkflowValidationError> errors)
    {
        var path = $"graph.nodes[{index}].configuration";
        var mode = node.Configuration.GetValueOrDefault("assignmentMode");
        if (string.IsNullOrWhiteSpace(mode)) return; // Legacy assignee configuration remains supported.
        if (mode is not ("Initiator" or "Users" or "Group" or "Role" or "RoomMembers"))
            Add(errors, "AssignmentModeInvalid", $"{path}.assignmentMode", "Choose a supported assignment source.");
        if (mode == "Users" && string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("participantUserIds")))
            Add(errors, "AssignmentUsersRequired", $"{path}.participantUserIds", "Select at least one participant.");
        if (mode == "Role" && string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("assigneeRole")))
            Add(errors, "AssignmentRoleRequired", $"{path}.assigneeRole", "Choose a room role.");
        if (mode == "Group"
            && (!Guid.TryParse(node.Configuration.GetValueOrDefault("participantGroupId"), out var groupId)
                || groupId == Guid.Empty))
            Add(errors, "AssignmentGroupRequired", $"{path}.participantGroupId", "Choose who should perform this action.");
        var completion = node.Configuration.GetValueOrDefault("completionRule") ?? "AnyOne";
        if (completion is not ("AnyOne" or "Everyone" or "Minimum" or "Percentage" or "Sequential"))
            Add(errors, "CompletionRuleInvalid", $"{path}.completionRule", "Choose a supported completion rule.");
        if (completion == "Minimum"
            && (!int.TryParse(node.Configuration.GetValueOrDefault("minimumCompletions"), out var minimum) || minimum < 1))
            Add(errors, "MinimumCompletionsInvalid", $"{path}.minimumCompletions", "Minimum completions must be at least one.");
        if (completion == "Percentage"
            && (!decimal.TryParse(node.Configuration.GetValueOrDefault("requiredPercentage"),
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var percentage)
                || percentage is <= 0 or > 100))
            Add(errors, "CompletionPercentageInvalid", $"{path}.requiredPercentage",
                "Enter a required completion percentage greater than zero and no more than 100.");
        var rejection = node.Configuration.GetValueOrDefault("rejectionRule") ?? "AnyRejects";
        if (node.NodeType == WorkflowNodeType.Approval
            && rejection is not ("AnyRejects" or "MinimumRejects" or "WaitForAll"))
            Add(errors, "RejectionRuleInvalid", $"{path}.rejectionRule", "Choose a supported rejection rule.");
        if (node.NodeType == WorkflowNodeType.Approval && rejection == "MinimumRejects"
            && (!int.TryParse(node.Configuration.GetValueOrDefault("minimumRejections"), out var minimumRejections) || minimumRejections < 1))
            Add(errors, "MinimumRejectionsInvalid", $"{path}.minimumRejections", "Minimum rejections must be at least one.");
        var reasonRequirement = node.Configuration.GetValueOrDefault("rejectionReasonRequirement") ?? "Optional";
        if (node.NodeType == WorkflowNodeType.Approval && reasonRequirement is not ("Optional" or "Required"))
            Add(errors, "RejectionReasonRequirementInvalid", $"{path}.rejectionReasonRequirement",
                "Choose whether a rejection reason is optional or required.");
    }

    private static HashSet<Guid> Traverse(
        Guid start,
        IReadOnlyDictionary<Guid, WorkflowEdgeDefinition[]> adjacency,
        Func<WorkflowEdgeDefinition, Guid> next)
    {
        var visited = new HashSet<Guid>();
        var pending = new Stack<Guid>();
        pending.Push(start);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current)) continue;
            foreach (var edge in adjacency.GetValueOrDefault(current) ?? []) pending.Push(next(edge));
        }
        return visited;
    }

    private static void DuplicateErrors<TItem, TKey>(
        IEnumerable<IGrouping<TKey, TItem>> groups,
        string code,
        string path,
        string label,
        List<WorkflowValidationError> errors)
    {
        if (groups.Any(group => group.Count() > 1)) Add(errors, code, path, $"{label} must be unique.");
    }

    private static void Require(string? value, int maximum, string path, string label, List<WorkflowValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) Add(errors, "Required", path, $"{label} is required.");
        else if (value.Trim().Length > maximum) Add(errors, "LengthExceeded", path, $"{label} cannot exceed {maximum} characters.");
    }

    private static void Add(List<WorkflowValidationError> errors, string code, string path, string message)
        => errors.Add(new(code, path, message));

    private static IReadOnlyList<WorkflowValidationError> Sort(List<WorkflowValidationError> errors)
        => errors.OrderBy(error => error.Path, StringComparer.Ordinal)
            .ThenBy(error => error.Code, StringComparer.Ordinal)
            .ToArray();
}
