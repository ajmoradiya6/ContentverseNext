namespace Contentverse.Modules.Workflows;

public static class WorkflowSimulator
{
    public static WorkflowSimulationResult Simulate(WorkflowSimulationRequest request)
    {
        var graph = request.Graph;
        if (!Enum.IsDefined(request.RequirementScenario)) return new(false, [], ["Choose a supported requirement simulation scenario."]);
        var requirementErrors = WorkflowRequirementValidator.Validate(graph)
            .Concat(WorkflowRequirementValidator.ExecutionErrors(graph))
            .Concat(WorkflowAutomaticDeadlinePolicy.Validate(graph)).ToArray();
        if (requirementErrors.Length > 0)
            return new(false, [], requirementErrors.Select(error => error.Message).ToArray());
        var start = graph.Nodes.SingleOrDefault(node => node.NodeType == WorkflowNodeType.Start);
        if (start is null) return new(false, [], ["Simulation requires exactly one Start node."]);
        var steps = new List<WorkflowSimulationStep>();
        var problems = new List<string>();
        var pending = new Queue<(WorkflowNodeDefinition Node, Guid? Source)>();
        var joinArrivals = new Dictionary<Guid, HashSet<Guid>>();
        var repeatIterations = new Dictionary<Guid, int>();
        var approvalOutcomes = new Dictionary<Guid, string>();
        var integrationOutcomes = new Dictionary<Guid, string>();
        var integrationAttempts = new Dictionary<Guid, int>();
        var timedOutLoops = new HashSet<Guid>();
        var requirements = new WorkflowRequirementSimulation(graph, request.RequirementScenario);
        pending.Enqueue((start, null));
        var guard = Math.Max(16, graph.Nodes.Count * 25);
        while (pending.Count > 0 && steps.Count < guard)
        {
            var (node, source) = pending.Dequeue();
            // A timeout closes all queued siblings owned by this loop, not just
            // the first waiting branch encountered by the simulator.
            if (graph.Nodes.Any(loop => timedOutLoops.Contains(loop.NodeId)
                && WorkflowAutomaticDeadlinePolicy.Body(graph, loop).Contains(node.NodeId))) continue;
            var waitingLoop = graph.Nodes.FirstOrDefault(loop => WorkflowAutomaticDeadlinePolicy.Enabled(loop)
                && !timedOutLoops.Contains(loop.NodeId) && repeatIterations.GetValueOrDefault(loop.NodeId)>0
                && request.Context.GetValueOrDefault($"repeat.{loop.NodeKey}.timeoutWhileWaiting")=="true"
                && WorkflowAutomaticDeadlinePolicy.Body(graph,loop).Contains(node.NodeId)
                && node.NodeType is WorkflowNodeType.HumanTask or WorkflowNodeType.Approval or WorkflowNodeType.ExternalRequest
                    or WorkflowNodeType.RequestCorrection or WorkflowNodeType.Timer or WorkflowNodeType.WaitForEvidence
                    or WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall or WorkflowNodeType.RequestSignature or WorkflowNodeType.GenerateDocument);
            if(waitingLoop is not null) {
                timedOutLoops.Add(waitingLoop.NodeId);
                steps.Add(new(steps.Count+1,node.NodeId,node.Name,node.NodeType,"Waiting work closed when the overall loop deadline expires (simulation)"));
                if (WorkflowAutomaticDeadlinePolicy.IsBackgroundOperation(node))
                    steps.Add(new(steps.Count+1,node.NodeId,node.Name,node.NodeType,"Stop automatic retries; a dispatched result may be unknown. Internal review must check it. No remote cancellation is assumed."));
                steps.Add(new(steps.Count+1,waitingLoop.NodeId,waitingLoop.Name,waitingLoop.NodeType,"Time ran out; automatically follow the configured timeout route"));
                var timeout=graph.Edges.SingleOrDefault(e=>e.SourceNodeId==waitingLoop.NodeId && e.Label=="TimedOut");
                if(timeout is null)problems.Add($"Choose the Time ran out route for '{waitingLoop.Name}'.");
                else pending.Enqueue((graph.Nodes.Single(n=>n.NodeId==timeout.TargetNodeId),waitingLoop.NodeId));
                continue;
            }
            var configuredExternal = node.NodeType == WorkflowNodeType.ExternalRequest && WorkflowExternalRequestSetupPolicy.IsConfigured(node);
            if(node.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall)
            {
                var attempt = WorkflowIntegrationRepeatPolicy.Enabled(node) ? integrationAttempts.GetValueOrDefault(node.NodeId) + 1 : 1;
                integrationAttempts[node.NodeId] = attempt;
                integrationOutcomes[node.NodeId]=request.Context.GetValueOrDefault($"integration.{node.NodeKey}.attempt.{attempt}.outcome")
                    ?? request.Context.GetValueOrDefault($"integration.{node.NodeKey}.outcome") ?? "Succeeded";
            }
            var externalOutcome = WorkflowConfiguredExternalRequest.NormalizeOutcome(request.Context.GetValueOrDefault($"external.{node.NodeKey}.outcome") ?? "Completed");
            if (configuredExternal && externalOutcome is not ("Completed" or "NoResponse" or "DeliveryFailed"))
            { problems.Add($"Choose Completed, NoResponse or DeliveryFailed for '{node.Name}'."); continue; }
            var taskOutcome = request.Context.GetValueOrDefault($"task.{node.NodeKey}.outcome") ?? request.Context.GetValueOrDefault("task.outcome");
            if (node.NodeType == WorkflowNodeType.Approval)
                approvalOutcomes[node.NodeId] = taskOutcome ?? "Approved";
            try { requirements.Visit(node, configuredExternal ? externalOutcome : taskOutcome); }
            catch (WorkflowRuntimeException error) { problems.Add(error.Message); continue; }
            if (node.NodeType == WorkflowNodeType.ParallelJoin)
            {
                if (source is null) { problems.Add($"Parallel join '{node.Name}' received no branch source."); continue; }
                if (!joinArrivals.TryGetValue(node.NodeId, out var arrivals)) joinArrivals[node.NodeId] = arrivals = [];
                arrivals.Add(source.Value);
                var incoming = graph.Edges.Count(edge => edge.TargetNodeId == node.NodeId);
                var rule = node.Configuration.GetValueOrDefault("joinRule") ?? "Everyone";
                var minimum = int.TryParse(node.Configuration.GetValueOrDefault("minimumBranches"), out var parsed) ? parsed : 1;
                var threshold = rule switch { "Any" => 1, "Minimum" => Math.Clamp(minimum, 1, incoming), _ => incoming };
                steps.Add(new(steps.Count + 1, node.NodeId, node.Name, node.NodeType, $"{arrivals.Count} of {threshold} required branches arrived"));
                if (arrivals.Count != threshold) continue;
            }
            else steps.Add(new(steps.Count + 1, node.NodeId, node.Name, node.NodeType, Detail(node)));
            if (node.NodeType == WorkflowNodeType.End) continue;
            var outgoing = graph.Edges.Where(edge => edge.SourceNodeId == node.NodeId).ToArray();
            if (node.NodeType == WorkflowNodeType.ParallelSplit)
            {
                foreach (var edge in outgoing)
                    pending.Enqueue((graph.Nodes.Single(target => target.NodeId == edge.TargetNodeId), node.NodeId));
                continue;
            }
            WorkflowEdgeDefinition? selected;
            if (configuredExternal)
            {
                selected = outgoing.FirstOrDefault(edge => string.Equals(edge.Label, externalOutcome, StringComparison.OrdinalIgnoreCase))
                    ?? outgoing.FirstOrDefault(edge => WorkflowDecisionEvaluator.IsDefault(edge.Condition));
                steps[^1] = steps[^1] with { Detail = externalOutcome == "Completed"
                    ? "Simulate the selected items being supplied; continue to any configured internal review. No request is sent."
                    : $"{externalOutcome}: notify the configured internal owner and follow the recovery route. No request is sent." };
            }
            else if (node.NodeType == WorkflowNodeType.Decision)
                selected = WorkflowDecisionEvaluator.Select(outgoing, request.Context);
            else if (node.NodeType == WorkflowNodeType.InsuranceClaimDecision)
            {
                request.Context.TryGetValue("insurance.decision.outcome", out var decisionOutcome);
                decisionOutcome ??= request.Context.GetValueOrDefault("task.outcome");
                selected = outgoing.FirstOrDefault(edge => string.Equals(
                    edge.Label, decisionOutcome, StringComparison.OrdinalIgnoreCase));
                if (selected is null)
                    problems.Add($"Insurance decision '{node.Name}' requires insurance.decision.outcome set to Proceed, ManualReview, or Reject.");
            }
            else if (node.NodeType == WorkflowNodeType.Approval && taskOutcome is not null)
                selected = outgoing.FirstOrDefault(edge => string.Equals(edge.Label, taskOutcome, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(edge.Condition, taskOutcome, StringComparison.OrdinalIgnoreCase))
                    ?? outgoing.FirstOrDefault(edge => WorkflowDecisionEvaluator.IsDefault(edge.Condition))
                    ?? (outgoing.Length == 1 ? outgoing[0] : null);
            else if (node.NodeType == WorkflowNodeType.RepeatUntil)
            {
                var maximum = int.TryParse(node.Configuration.GetValueOrDefault("maximumIterations"), out var parsed)
                    ? Math.Clamp(parsed, 1, 20) : 1;
                repeatIterations.TryGetValue(node.NodeId, out var iteration);
                request.Context.TryGetValue($"repeat.{node.NodeKey}.outcome", out var forcedOutcome);
                var checksRequirements = WorkflowRequirementPolicy.Selected(graph, node.NodeId, WorkflowRequirementBindingPurpose.Check).Count > 0;
                if (checksRequirements && request.RequirementScenario is WorkflowRequirementSimulationScenario.TimedOut or WorkflowRequirementSimulationScenario.NeedsAttention)
                    forcedOutcome = request.RequirementScenario.ToString();
                var presetContext=PresetContext(node,request.Context,approvalOutcomes,integrationOutcomes);
                var unsafeIntegration=WorkflowRepeatConditionPolicy.TryRead(node,out var preset) && preset!.Kind=="IntegrationResult"
                    && !(preset.Version == 3
                        ? presetContext.GetValueOrDefault(WorkflowRepeatConditionPolicy.IntegrationOutcome) is "NotStarted" or "BusinessAccepted" or "BusinessRejected"
                        : WorkflowIntegrationResultPolicy.CanEvaluate(presetContext.GetValueOrDefault(WorkflowRepeatConditionPolicy.IntegrationOutcome) ?? "Unknown"));
                var repeatOutcome = unsafeIntegration ? "NeedsAttention" : forcedOutcome is "Satisfied" or "LimitReached" or "TimedOut" or "NeedsAttention"
                    ? forcedOutcome
                    : forcedOutcome != "Repeat" && (checksRequirements ? requirements.IsComplete(node.NodeId) : WorkflowDecisionEvaluator.Evaluate(
                        node.Configuration.GetValueOrDefault("successCondition"), presetContext))
                        ? "Satisfied"
                        : iteration >= maximum ? "LimitReached" : "Repeat";
                if (repeatOutcome == "Repeat") {
                    repeatIterations[node.NodeId] = iteration + 1;
                    foreach (var owned in WorkflowAutomaticDeadlinePolicy.Body(graph, node)) joinArrivals.Remove(owned);
                }
                if (forcedOutcome == "Satisfied" && checksRequirements) requirements.AssumeCheckedRequirementsComplete(node.NodeId);
                if (repeatOutcome == "Repeat" && iteration > 0) approvalOutcomes.Clear();
                selected = outgoing.FirstOrDefault(edge => string.Equals(
                    edge.Label, repeatOutcome, StringComparison.OrdinalIgnoreCase));
                steps[^1] = steps[^1] with
                {
                    Detail = $"{FriendlyRepeatOutcome(repeatOutcome)}; attempt {repeatIterations.GetValueOrDefault(node.NodeId)} of {maximum}"
                        + (forcedOutcome == "Satisfied" && checksRequirements ? "; preview assumes the selected requirements are already complete" : "")
                };
            }
            else selected = outgoing.FirstOrDefault();
            if (selected is null)
            {
                if (node.NodeType != WorkflowNodeType.InsuranceClaimDecision)
                    problems.Add(node.NodeType == WorkflowNodeType.Decision
                        ? $"No branch from '{node.Name}' matched the supplied simulation values."
                        : $"Node '{node.Name}' has no available outgoing connection.");
                continue;
            }
            pending.Enqueue((graph.Nodes.Single(target => target.NodeId == selected.TargetNodeId), node.NodeId));
        }
        if (pending.Count > 0) problems.Add("Simulation exceeded the safe traversal limit.");
        var completed = problems.Count == 0 && steps.Any(step => step.NodeType == WorkflowNodeType.End);
        return new(completed, steps, problems);
    }

    private static IReadOnlyDictionary<string,string?> PresetContext(WorkflowNodeDefinition node, IReadOnlyDictionary<string,string?> input, IReadOnlyDictionary<Guid,string> approvals,IReadOnlyDictionary<Guid,string> integrations)
    {
        if (!WorkflowRepeatConditionPolicy.TryRead(node,out var setup)) return input;
        return new Dictionary<string,string?>(input) {
            [WorkflowRepeatConditionPolicy.ApprovalOutcome] = setup!.ApprovalNodeId is Guid id ? approvals.GetValueOrDefault(id) : null,
            [WorkflowRepeatConditionPolicy.IntegrationOutcome] = input.GetValueOrDefault($"repeat.{node.NodeKey}.integrationOutcome")
                ?? (setup.IntegrationNodeId is Guid integration ? integrations.GetValueOrDefault(integration) : null) ?? "NotStarted",
            [WorkflowRepeatConditionPolicy.FieldValue] = input.GetValueOrDefault($"repeat.{node.NodeKey}.value"),
            [WorkflowRepeatConditionPolicy.Now] = input.GetValueOrDefault("simulation.now") ?? DateTimeOffset.UtcNow.ToString("O")
        };
    }
    private static string FriendlyRepeatOutcome(string outcome) => outcome switch {
        "Satisfied" => "Yes — continue", "Repeat" => "No — repeat", "LimitReached" => "Maximum attempts reached",
        "TimedOut" => "Time ran out", "NeedsAttention" => "Something went wrong", _ => outcome
    };
    private static string Detail(WorkflowNodeDefinition node) => node.NodeType switch
    {
        WorkflowNodeType.Decision => "Evaluate route conditions",
        WorkflowNodeType.InsuranceClaimDecision =>
            $"Evaluate active insurer policy {node.Configuration.GetValueOrDefault("policyCode")}",
        WorkflowNodeType.ParallelSplit => "Start all outgoing branches",
        WorkflowNodeType.HumanTask or WorkflowNodeType.Approval => "Create governed participant tasks",
        WorkflowNodeType.SetMetadata => $"Set metadata {node.Configuration.GetValueOrDefault("fieldKey")}",
        WorkflowNodeType.ChangeDocumentStatus => $"Set status to {node.Configuration.GetValueOrDefault("documentStatus")}",
        WorkflowNodeType.MoveDocument => string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("folderId")) ? "Move document to room root" : "Move document to configured folder",
        WorkflowNodeType.AssignOwner => $"Assign owner from {node.Configuration.GetValueOrDefault("ownerSource") ?? "Initiator"}",
        WorkflowNodeType.Notification => "Queue governed notification",
        WorkflowNodeType.ResolveParticipant => "Resolve a governed participant role",
        WorkflowNodeType.UpdateParticipant => "Update governed participant values",
        WorkflowNodeType.ExternalRequest => "Create a secure bounded external request",
        WorkflowNodeType.EvidenceRequirement => "Create or update an evidence requirement",
        WorkflowNodeType.WaitForEvidence => "Evaluate the evidence gate",
        WorkflowNodeType.ValidateEvidence => "Run governed evidence validation",
        WorkflowNodeType.RequestCorrection => "Request a bounded evidence correction",
        WorkflowNodeType.SendEmail => "Queue participant email",
        WorkflowNodeType.SendSms => "Queue participant SMS",
        WorkflowNodeType.GenerateDocument => "Generate a governed content item",
        WorkflowNodeType.OcrClassificationExtraction => "Queue OCR, classification, and extraction",
        WorkflowNodeType.RequestSignature => "Request a provider-neutral signature",
        WorkflowNodeType.IntegrationAction => "Run an allowlisted integration action",
        WorkflowNodeType.WebhookApiCall => "Run an allowlisted API operation",
        WorkflowNodeType.SlaGate => "Evaluate a governed SLA gate",
        WorkflowNodeType.RepeatUntil => "Evaluate a bounded repeat condition",
        WorkflowNodeType.AddSupportingFile => "Add a governed supporting file",
        WorkflowNodeType.Timer or WorkflowNodeType.Escalation => "Simulate elapsed duration",
        WorkflowNodeType.Start => "Start workflow",
        _ => "Continue workflow"
    };
}
