namespace Contentverse.Modules.Workflows;

// Activation and simulation share this fail-closed readiness policy.
public static class WorkflowRequirementRuntimeValidator
{
    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph)
    {
        var errors = WorkflowRequirementValidator.Validate(graph).ToList();
        errors.AddRange(WorkflowInternalWorkPolicy.Validate(graph));
        errors.AddRange(WorkflowRepeatConditionPolicy.Validate(graph));
        errors.AddRange(WorkflowAutomaticDeadlinePolicy.Validate(graph));
        foreach (var node in graph.Nodes.Where(WorkflowExternalRequestSetupPolicy.IsConfigured))
            errors.AddRange(WorkflowExternalRequestSetupPolicy.Validate(graph, node));
        if (errors.Count > 0 || graph.Requirements is null) return errors;
        var definition = graph.Requirements;
        var nodes = graph.Nodes.GroupBy(node => node.NodeId).ToDictionary(group => group.Key, group => group.First());
        if (definition.Lists.Count > 0 && graph.Nodes.Any(node => node.NodeType is WorkflowNodeType.ParallelSplit or WorkflowNodeType.ParallelJoin))
            errors.Add(new("RequirementParallelUnsupported", "graph.requirements", "Requirement tracking currently supports sequential steps and bounded correction loops. Keep parallel checklist workflows as drafts."));
        foreach (var (list, i) in definition.Lists.Select((value, index) => (value, index)))
        {
            if (list.BeforeNodeId is Guid before && (nodes[before].NodeType == WorkflowNodeType.RepeatUntil
                || definition.Bindings.Any(binding => binding.ListId == list.ListId && binding.NodeId == before)))
                errors.Add(new("RequirementCheckpointCircular", $"graph.requirements.lists[{i}].beforeNodeId", "Choose a later step for this checkpoint, not the step that collects, reviews or checks these same requirements."));
            foreach (var (item, j) in list.Items.Select((value, index) => (value, index)))
            {
                var path = $"graph.requirements.lists[{i}].items[{j}]";
                if (item.Kind is WorkflowRequirementKind.Signature or WorkflowRequirementKind.IntegrationResult)
                    errors.Add(new("RequirementRuntimeUnsupported", path + ".kind", $"'{item.Name}' uses a signature or integration result. That binding is not executable yet; keep it as a draft."));
                if (item.UsePrimaryFile && item.Kind != WorkflowRequirementKind.Document)
                    errors.Add(new("RequirementPrimaryFileInvalid", path, "Only a document requirement can use the primary uploaded file."));
                var fulfil = definition.Bindings.Where(binding => binding.Purpose == WorkflowRequirementBindingPurpose.Fulfil && binding.RequirementIds.Contains(item.RequirementId)).ToArray();
                if (fulfil.Length != 1)
                    errors.Add(new("RequirementFulfillerRequired", path, $"Choose exactly one collection step to fulfil '{item.Name}', including later corrections."));
                if (item.Completion == WorkflowRequirementCompletion.Accepted && !definition.Bindings.Any(binding => binding.Purpose == WorkflowRequirementBindingPurpose.Review && binding.RequirementIds.Contains(item.RequirementId)))
                    errors.Add(new("RequirementReviewerRequired", path, $"Choose an internal review step for '{item.Name}'."));
                foreach (var binding in fulfil)
                    if (nodes[binding.NodeId].NodeType != (item.Kind == WorkflowRequirementKind.Approval ? WorkflowNodeType.Approval : WorkflowNodeType.HumanTask)
                        && !(nodes[binding.NodeId].NodeType == WorkflowNodeType.ExternalRequest
                            && WorkflowExternalRequestSetupPolicy.TryRead(nodes[binding.NodeId], out var setup)
                            && setup!.RequirementIds.Contains(item.RequirementId) && WorkflowExternalRequestSetupPolicy.Allows(setup.Permissions, item.Kind)))
                        errors.Add(new("RequirementFulfillerIncompatible", path, $"Choose a compatible internal step or configure the selected items in an External request to fulfil '{item.Name}'."));
            }
        }
        foreach (var (binding, i) in definition.Bindings.Select((value, index) => (value, index)))
        {
            var node = nodes[binding.NodeId];
            if (binding.Purpose == WorkflowRequirementBindingPurpose.Check && node.NodeType != WorkflowNodeType.RepeatUntil)
                errors.Add(new("RequirementCheckIncompatible", $"graph.requirements.bindings[{i}]", "Choose a Condition with repeat step to check requirement progress."));
            if (binding.Purpose == WorkflowRequirementBindingPurpose.Review && (node.NodeType != WorkflowNodeType.HumanTask
                || node.Configuration.GetValueOrDefault("completionRule") is not (null or "AnyOne" or "Anyone")))
                errors.Add(new("RequirementReviewIncompatible", $"graph.requirements.bindings[{i}]", "Item review currently requires an internal task completed by one eligible person. Group approval uses the separate approval step."));
        }
        return errors;
    }
}
