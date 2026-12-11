namespace Contentverse.Modules.Workflows;

public static class WorkflowDefinitionSafetyInspector
{
    public static IReadOnlyList<WorkflowSafetyWarning> Inspect(
        WorkflowRoomScope roomScope,
        WorkflowGraphDefinition graph)
    {
        var warnings = new List<WorkflowSafetyWarning>();

        if (roomScope == WorkflowRoomScope.AllRooms)
            warnings.Add(new(
                "WorkflowAllRoomsExposureWarning",
                "roomScope",
                "This workflow is available in every room. Confirm that its participants, integrations, and field policies are appropriate for all room audiences."));

        foreach (var node in graph.Nodes.OrderBy(item => item.NodeKey, StringComparer.Ordinal))
        {
            var path = $"graph.nodes[{node.NodeKey}]";
            if (!string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("fieldPoliciesJson")))
                warnings.Add(new(
                    "WorkflowStagePermissionWarning",
                    $"{path}.configuration.fieldPoliciesJson",
                    $"{node.Name} applies role-based field visibility or edit permissions. Confirm every allowed role before activation."));

            var warning = node.NodeType switch
            {
                WorkflowNodeType.ExternalRequest or WorkflowNodeType.RequestCorrection =>
                    "creates a capability link and exposes only the configured request or evidence fields to an external participant",
                WorkflowNodeType.SendEmail =>
                    "sends configured participant contact data and message content through the selected email delivery provider",
                WorkflowNodeType.SendSms =>
                    "sends configured participant contact data and message content through the selected SMS delivery provider",
                WorkflowNodeType.RequestSignature =>
                    "sends an immutable document version and signer details to the selected signature provider",
                WorkflowNodeType.OcrClassificationExtraction =>
                    "sends immutable content and configured field context through the governed processing adapter",
                WorkflowNodeType.IntegrationAction =>
                    "sends configured document, participant, or workflow mappings to the selected integration connection",
                WorkflowNodeType.WebhookApiCall =>
                    "sends configured document, participant, or workflow mappings to an external webhook endpoint",
                WorkflowNodeType.InsuranceClaimDecision =>
                    "applies an insurer-approved policy that can route the document to rejection or manual review without an external provider call",
                _ => null
            };
            if (warning is not null)
                warnings.Add(new(
                    "WorkflowExternalDataExposureWarning",
                    path,
                    $"{node.Name} {warning}. Confirm the destination and minimum-data mappings before activation."));
            var operation = node.Configuration.GetValueOrDefault(
                node.NodeType == WorkflowNodeType.IntegrationAction ? "actionKey" : "operationKey");
            if (node.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall
                && WorkflowInsurancePartyReferenceDisclosure.TryParse(
                    node.Configuration, operation, out var partyRoles, out _)
                && partyRoles.Count > 0)
                warnings.Add(new(
                    "WorkflowInsurancePartyReferenceDisclosureWarning",
                    $"{path}.configuration.partyReferenceRoleCodesJson",
                    $"{node.Name} discloses verified, consented external references for participant roles {string.Join(", ", partyRoles)} to the selected certified insurer connection. Confirm the roles and destination."));
        }

        return warnings;
    }
}
