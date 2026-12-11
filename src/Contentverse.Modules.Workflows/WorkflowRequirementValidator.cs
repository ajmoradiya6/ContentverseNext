namespace Contentverse.Modules.Workflows;

public static class WorkflowRequirementValidator
{
    public const string ExecutionMessage = "Choose compatible collection and review steps before activating requirement tracking. Signature, integration-result and parallel checklist bindings remain draft-only.";

    public static IReadOnlyList<WorkflowValidationError> ExecutionErrors(WorkflowGraphDefinition graph) =>
        WorkflowRequirementRuntimeValidator.Validate(graph);

    public static IReadOnlyList<WorkflowValidationError> ValidateFields(
        WorkflowGraphDefinition graph, IReadOnlySet<WorkflowRequirementField> availableFields)
    {
        var errors = new List<WorkflowValidationError>();
        foreach (var (list, i) in (graph.Requirements?.Lists ?? []).Select((value, index) => (value, index)))
            foreach (var (item, j) in (list?.Items ?? []).Select((value, index) => (value, index)))
                if (item?.Field is { } field && !availableFields.Contains(field))
                    errors.Add(new("RequirementFieldUnavailable", $"graph.requirements.lists[{i}].items[{j}].field",
                        "Choose an available editable field from a Document Type in this organization."));
        return errors;
    }

    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph)
    {
        var errors = new List<WorkflowValidationError>();
        var definition = graph.Requirements;
        if (definition is null) return errors;
        void Add(string code, string path, string message) => errors.Add(new(code, path, message));
        if (definition.Version != WorkflowRequirementCatalog.CurrentVersion)
            Add("RequirementVersionUnsupported", "graph.requirements.version", "This requirement configuration version is not supported. Upgrade before editing this Workflow.");
        if (definition.Lists is null || definition.Bindings is null)
        {
            Add("RequirementCollectionsRequired", "graph.requirements", "Requirement lists and step selections must be arrays, even when empty.");
            return errors;
        }
        if (definition.Lists.Count > WorkflowRequirementCatalog.MaximumLists
            || definition.Bindings.Count > WorkflowRequirementCatalog.MaximumBindings
            || definition.Lists.Sum(list => list?.Items?.Count ?? 0) > WorkflowRequirementCatalog.MaximumItems)
        {
            Add("RequirementLimitExceeded", "graph.requirements", "Use at most 20 lists, 200 requirements and 100 step selections in one Workflow.");
            return errors;
        }
        var nodes = (graph.Nodes ?? []).GroupBy(node => node.NodeId).ToDictionary(group => group.Key, group => group.First());
        var lists = new Dictionary<Guid, WorkflowRequirementList>();
        var items = new HashSet<Guid>();
        foreach (var (list, i) in definition.Lists.Select((value, index) => (value, index)))
        {
            var path = $"graph.requirements.lists[{i}]";
            if (list is null) { Add("RequirementListRequired", path, "Add a requirement list or remove the empty entry."); continue; }
            if (list.ListId == Guid.Empty || !lists.TryAdd(list.ListId, list))
                Add("RequirementListIdInvalid", path + ".listId", "Each list needs its own stable identifier. Create a new list instead of copying its identifier.");
            if (string.IsNullOrWhiteSpace(list.Name) || list.Name.Length > 160)
                Add("RequirementListNameRequired", path + ".name", "Name this requirement list using 1 to 160 characters.");
            if (list.BeforeNodeId is Guid before && (!nodes.TryGetValue(before, out var stage) || stage.NodeType == WorkflowNodeType.Start))
                Add("RequirementStageUnavailable", path + ".beforeNodeId", "Choose an existing step after Start, or leave the stage unselected.");
            if (list.Items is null || list.Items.Count is < 1 or > WorkflowRequirementCatalog.MaximumItemsPerList)
            {
                Add("RequirementItemsInvalid", path + ".items", "Add between 1 and 50 requirements to this list, or remove the list.");
                continue;
            }
            foreach (var (item, j) in list.Items.Select((value, index) => (value, index)))
            {
                var itemPath = path + $".items[{j}]";
                if (item is null) { Add("RequirementItemRequired", itemPath, "Add a requirement or remove the empty entry."); continue; }
                if (item.RequirementId == Guid.Empty || !items.Add(item.RequirementId))
                    Add("RequirementIdInvalid", itemPath + ".requirementId", "Each requirement needs its own stable identifier within this Workflow.");
                if (string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 160)
                    Add("RequirementNameRequired", itemPath + ".name", "Describe this requirement using 1 to 160 characters.");
                if (item.Instructions?.Length > 2000)
                    Add("RequirementInstructionsTooLong", itemPath + ".instructions", "Keep instructions within 2,000 characters.");
                var option = WorkflowRequirementCatalog.All.FirstOrDefault(value => value.Kind == item.Kind);
                if (option is null)
                    Add("RequirementKindInvalid", itemPath + ".kind", "Choose a supported requirement type.");
                else if (!option.CompletionRules.Contains(item.Completion))
                    Add("RequirementCompletionInvalid", itemPath + ".completion", $"Choose a supported completion rule for '{item.Name}'.");
                if (item.Kind == WorkflowRequirementKind.InformationUpdate)
                {
                    if (item.Field is null || item.Field.DocumentTypeId == Guid.Empty || item.Field.FieldId == Guid.Empty)
                        Add("RequirementFieldRequired", itemPath + ".field", "Choose the Document Type and information field to update.");
                }
                else if (item.Field is not null)
                    Add("RequirementFieldNotApplicable", itemPath + ".field", "Field selections apply only to an information-update requirement.");
                var sourceType = item.Kind switch
                {
                    WorkflowRequirementKind.Signature => WorkflowNodeType.RequestSignature,
                    WorkflowRequirementKind.IntegrationResult => WorkflowNodeType.IntegrationAction,
                    _ => (WorkflowNodeType?)null
                };
                if (sourceType is not null)
                {
                    if (item.SourceNodeId is not Guid source || !nodes.TryGetValue(source, out var node)
                        || !(node.NodeType == sourceType || (item.Kind == WorkflowRequirementKind.IntegrationResult && node.NodeType == WorkflowNodeType.WebhookApiCall)))
                        Add("RequirementSourceRequired", itemPath + ".sourceNodeId", "Choose a compatible step in this Workflow that confirms the signature or system result.");
                }
                else if (item.SourceNodeId is not null)
                    Add("RequirementSourceNotApplicable", itemPath + ".sourceNodeId", "A confirming system step applies only to signature and system-result requirements.");
            }
        }
        var selections = new HashSet<(Guid, Guid, WorkflowRequirementBindingPurpose)>();
        foreach (var (binding, i) in definition.Bindings.Select((value, index) => (value, index)))
        {
            var path = $"graph.requirements.bindings[{i}]";
            if (binding is null) { Add("RequirementBindingRequired", path, "Choose a step and requirement list or remove this selection."); continue; }
            if (!nodes.TryGetValue(binding.NodeId, out var node) || node.NodeType is WorkflowNodeType.Start or WorkflowNodeType.End)
                Add("RequirementBindingStepUnavailable", path + ".nodeId", "Choose an existing action or condition step for this requirement selection.");
            if (!Enum.IsDefined(binding.Purpose))
                Add("RequirementBindingPurposeInvalid", path + ".purpose", "Choose whether this step fulfils, reviews or checks requirements.");
            if (!selections.Add((binding.NodeId, binding.ListId, binding.Purpose)))
                Add("RequirementBindingDuplicate", path, "This step already has that requirement-list selection.");
            if (!lists.TryGetValue(binding.ListId, out var list))
                Add("RequirementBindingListUnavailable", path + ".listId", "Choose a requirement list from this Workflow. Lists from another Workflow cannot be linked.");
            var available = (list?.Items ?? []).Where(item => item is not null).Select(item => item.RequirementId).ToHashSet();
            if (binding.RequirementIds is null || binding.RequirementIds.Count == 0
                || binding.RequirementIds.Count != binding.RequirementIds.Distinct().Count()
                || binding.RequirementIds.Any(id => !available.Contains(id)))
                Add("RequirementBindingItemsInvalid", path + ".requirementIds", "Select one or more distinct requirements belonging to the selected list.");
        }
        return errors;
    }
}
