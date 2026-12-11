using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Marketplace;

public static partial class MarketplacePackValidator
{
    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{1,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex AssetKeyPattern();

    public static void EnsureValid(MarketplacePackDefinition pack)
    {
        if (!CodePattern().IsMatch(pack.PackCode))
            throw new MarketplaceValidationException("MarketplacePackCodeInvalid", "Pack code must be a stable lowercase identifier.");
        if (string.IsNullOrWhiteSpace(pack.Version) || pack.Version.Length > 40)
            throw new MarketplaceValidationException("MarketplacePackVersionInvalid", "Pack version is required and must be bounded.");
        if (pack.ManifestSha256.Length != 64 || !pack.ManifestSha256.All(Uri.IsHexDigit))
            throw new MarketplaceValidationException("MarketplacePackChecksumInvalid", "Pack manifest must have a SHA-256 identity.");
        if (pack.WorkflowTemplates.Count == 0)
            throw new MarketplaceValidationException("MarketplacePackWorkflowMissing", "A solution pack must provide at least one Workflow template.");

        EnsureUnique(pack.DocumentTypes.Select(value => value.TemplateKey), "Document Type template");
        EnsureUnique(pack.DocumentTypes.Select(value => value.TypeCode), "Document Type code");
        EnsureUnique(pack.WorkflowTemplates.Select(value => value.TemplateKey), "Workflow template");
        EnsureUnique(pack.NotificationTemplates.Select(value => value.TemplateKey), "Notification template");
        EnsureUnique(pack.ConnectionSlots.Select(value => value.SlotKey), "Connection slot");
        EnsureUnique(pack.RoleSlots.Select(value => value.SlotKey), "Role slot");
        EnsureUnique(pack.AssignmentSlots.Select(value => value.SlotKey), "Assignment slot");
        EnsureUnique(pack.ResourceSlots.Select(value => value.SlotKey), "Resource slot");

        var documentFieldKeys = pack.DocumentTypes.SelectMany(value => value.Fields)
            .Select(value => value.FieldKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in pack.ConnectionSlots)
        {
            var operations = slot.RequiredOperations.ToHashSet(StringComparer.Ordinal);
            var mappings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var requirement in slot.RequiredOutputMappings)
            {
                if (!operations.Contains(requirement.OperationKey))
                    throw new MarketplaceValidationException("MarketplaceOutputOperationInvalid",
                        $"Connection slot '{slot.SlotKey}' requires output from undeclared operation '{requirement.OperationKey}'.");
                if (!documentFieldKeys.Contains(requirement.TargetFieldKey))
                    throw new MarketplaceValidationException("MarketplaceOutputFieldInvalid",
                        $"Connection slot '{slot.SlotKey}' requires missing Document field '{requirement.TargetFieldKey}'.");
                if (string.IsNullOrWhiteSpace(requirement.Description) || requirement.Description.Length > 240)
                    throw new MarketplaceValidationException("MarketplaceOutputDescriptionInvalid",
                        $"Connection slot '{slot.SlotKey}' has an invalid output-mapping description.");
                if (!mappings.Add($"{requirement.OperationKey}\n{requirement.TargetFieldKey}"))
                    throw new MarketplaceValidationException("MarketplaceOutputMappingDuplicate",
                        $"Connection slot '{slot.SlotKey}' repeats output mapping '{requirement.TargetFieldKey}' for '{requirement.OperationKey}'.");
                ValidateRequiredBinding(slot.SlotKey, requirement);
            }
        }

        foreach (var documentType in pack.DocumentTypes)
        {
            try
            {
                DocumentTypeDefinitionValidator.ValidateDraft(new(
                    null, "marketplace-validation", documentType.TypeCode, documentType.Name,
                    documentType.Description, documentType.IconKey, DocumentTypeRoomScope.AllRooms,
                    null, documentType.AllowMultipleFiles, null, null, [],
                    documentType.Fields.Select((field, index) => new SaveDocumentMetadataFieldCommand(
                        null, field.FieldKey, field.Label, field.FieldType, index, field.IsRequired,
                        field.IsSearchable, field.IsSensitive, DocumentFieldUniquenessScope.None,
                        null, field.Options, field.HelpText, false)).ToArray(),
                    null, "system:marketplace-validation"));
            }
            catch (ArgumentException exception)
            {
                throw new MarketplaceValidationException("MarketplaceDocumentTypeInvalid",
                    $"Document Type template '{documentType.TemplateKey}' is invalid: {exception.Message}");
            }
        }

        var documentTypes = pack.DocumentTypes.Select(value => value.TemplateKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var connectionSlots = pack.ConnectionSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roleSlots = pack.RoleSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assignmentSlots = pack.AssignmentSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resourceSlots = pack.ResourceSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (pack.NotificationTemplates.Count > 20)
            throw new MarketplaceValidationException("MarketplaceNotificationTemplateLimitExceeded",
                "A solution pack can bundle at most 20 notification templates.");
        var notificationTemplates = pack.NotificationTemplates.Select(value => value.TemplateKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var template in pack.NotificationTemplates)
        {
            if (string.IsNullOrWhiteSpace(template.Name) || template.Name.Trim().Length > 160
                || string.IsNullOrWhiteSpace(template.SubjectTemplate) || template.SubjectTemplate.Trim().Length > 500
                || string.IsNullOrWhiteSpace(template.BodyTemplate) || template.BodyTemplate.Trim().Length > 100_000
                || template.SubjectTemplate.Any(char.IsControl) || template.BodyTemplate.Contains('\0'))
                throw new MarketplaceValidationException("MarketplaceNotificationTemplateInvalid",
                    $"Notification template '{template.TemplateKey}' has invalid or unbounded content.");
            if (template.BodyFormat is not ("PlainText" or "Html"))
                throw new MarketplaceValidationException("MarketplaceNotificationTemplateFormatInvalid",
                    $"Notification template '{template.TemplateKey}' must use PlainText or Html format.");
        }
        foreach (var workflow in pack.WorkflowTemplates)
        {
            if (!AssetKeyPattern().IsMatch(workflow.TemplateKey))
                throw new MarketplaceValidationException("MarketplaceAssetKeyInvalid", $"Workflow template key '{workflow.TemplateKey}' is invalid.");
            if (!documentTypes.Contains(workflow.DocumentTypeTemplateKey))
                throw new MarketplaceValidationException("MarketplaceDocumentTypeReferenceInvalid", $"Workflow template '{workflow.TemplateKey}' references a missing Document Type template.");
            foreach (var node in workflow.Graph.Nodes)
            {
                if (node.NodeType == WorkflowNodeType.InsuranceClaimDecision)
                    throw new MarketplaceValidationException("MarketplaceLegacyNodeNotAllowed",
                        $"Workflow template '{workflow.TemplateKey}' uses a legacy industry-specific node. Marketplace packs must compose common nodes.");
                if (node.Configuration.GetValueOrDefault("connectionSlotKey") is { Length: > 0 } connectionSlot
                    && !connectionSlots.Contains(connectionSlot))
                    throw new MarketplaceValidationException("MarketplaceConnectionSlotReferenceInvalid",
                        $"Workflow template '{workflow.TemplateKey}' references missing connection slot '{connectionSlot}'.");
                if (node.Configuration.GetValueOrDefault("roleSlotKey") is { Length: > 0 } roleSlot
                    && !roleSlots.Contains(roleSlot))
                    throw new MarketplaceValidationException("MarketplaceRoleSlotReferenceInvalid",
                        $"Workflow template '{workflow.TemplateKey}' references missing role slot '{roleSlot}'.");
                if (node.Configuration.GetValueOrDefault("assignmentSlotKey") is { Length: > 0 } assignmentSlot
                    && !assignmentSlots.Contains(assignmentSlot))
                    throw new MarketplaceValidationException("MarketplaceAssignmentSlotReferenceInvalid",
                        $"Workflow template '{workflow.TemplateKey}' references missing assignment slot '{assignmentSlot}'.");
                if (node.Configuration.GetValueOrDefault("resourceSlotKey") is { Length: > 0 } resourceSlot
                    && !resourceSlots.Contains(resourceSlot))
                    throw new MarketplaceValidationException("MarketplaceResourceSlotReferenceInvalid",
                        $"Workflow template '{workflow.TemplateKey}' references missing resource slot '{resourceSlot}'.");
                if (node.NodeType is WorkflowNodeType.SendEmail or WorkflowNodeType.SendSms
                    && node.Configuration.GetValueOrDefault("messageTemplateKey") is { Length: > 0 } notificationTemplate
                    && !notificationTemplates.Contains(notificationTemplate))
                    throw new MarketplaceValidationException("MarketplaceNotificationTemplateReferenceInvalid",
                        $"Workflow template '{workflow.TemplateKey}' references missing notification template '{notificationTemplate}'.");
            }
            WorkflowDefinitionValidator.EnsureValid(new(
                null, "marketplace-validation", workflow.SuggestedWorkflowCode, workflow.Name,
                workflow.Description, WorkflowRoomScope.AllRooms, [], workflow.Graph,
                null, "system:marketplace-validation"));
        }
    }

    private static void EnsureUnique(IEnumerable<string> values, string label)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (!AssetKeyPattern().IsMatch(value))
                throw new MarketplaceValidationException("MarketplaceAssetKeyInvalid", $"{label} key '{value}' is invalid.");
            if (!seen.Add(value))
                throw new MarketplaceValidationException("MarketplaceAssetKeyDuplicate", $"{label} key '{value}' is duplicated.");
        }
    }

    private static void ValidateRequiredBinding(
        string slotKey,
        MarketplaceConnectionOutputRequirement requirement)
    {
        var binding = requirement.RequiredBinding;
        if (binding is null) return;
        if (string.IsNullOrWhiteSpace(binding.SourcePath) || binding.SourcePath.Length > 500)
            throw new MarketplaceValidationException("MarketplaceOutputBindingPathInvalid",
                $"Connection slot '{slotKey}' has an invalid required output source path.");
        if (binding.BindingKind == MarketplaceOutputBindingKind.Direct)
        {
            if (binding.ValuePath is not null || binding.ReductionOperator is not null
                || binding.EmptyValueJson is not null)
                throw new MarketplaceValidationException("MarketplaceOutputBindingInvalid",
                    $"Connection slot '{slotKey}' direct output bindings cannot define reduction settings.");
            return;
        }
        var validOperator = binding.ReductionOperator is "Maximum" or "Minimum" or "Sum"
            or "Count" or "Any" or "All" or "SingleOrDefault" or "SingleDistinct";
        if (!validOperator
            || binding.ReductionOperator == "Count" && binding.ValuePath is not null
            || binding.ReductionOperator != "Count" && string.IsNullOrWhiteSpace(binding.ValuePath)
            || binding.ValuePath?.Length > 500
            || (binding.ReductionOperator is "SingleOrDefault" or "SingleDistinct")
                && binding.EmptyValueJson is null
            || binding.EmptyValueJson is not null && !IsScalarJson(binding.EmptyValueJson))
            throw new MarketplaceValidationException("MarketplaceOutputBindingInvalid",
                $"Connection slot '{slotKey}' has an invalid required output reduction contract.");
    }

    private static bool IsScalarJson(string value)
    {
        if (value.Length > 128) return false;
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.ValueKind is JsonValueKind.String or JsonValueKind.Number
                or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null;
        }
        catch (JsonException) { return false; }
    }
}
