namespace Contentverse.Modules.Marketplace;

public static class MarketplaceSetupPlanBuilder
{
    public static MarketplacePackSetupPreview Preview(MarketplacePackDefinition pack)
    {
        var definitions = Definitions(pack);
        var steps = definitions.Select((step, index) => new MarketplaceSetupStep(
            step.Key, step.Kind, index + 1, step.Title, step.Why, step.Effect,
            step.Required, index == 0 ? MarketplaceSetupStepStatus.Current : MarketplaceSetupStepStatus.Ready, [])
        {
            CustomerAction = step.Action,
            PerformedAutomatically = step.Automatic,
            Includes = step.Includes
        }).ToArray();
        return new(pack.PackCode, pack.Version, pack.Name, steps);
    }

    public static MarketplaceSetupPlan Build(
        MarketplacePackDefinition pack,
        MarketplacePackInstallation installation,
        int installedDocumentTypes,
        int installedNotificationTemplates,
        int createdWorkflows)
    {
        var candidates = Definitions(pack).Select(step =>
        {
            var issues = Issues(step.Kind, pack, installation, installedDocumentTypes,
                installedNotificationTemplates, createdWorkflows);
            return (Definition: step, Complete: issues.Length == 0, Issues: issues);
        }).ToList();

        var firstIncomplete = candidates.FindIndex(step => step.Definition.Required && !step.Complete);
        if (firstIncomplete < 0) firstIncomplete = candidates.Count;
        var steps = candidates.Select((step, index) => new MarketplaceSetupStep(
            step.Definition.Key, step.Definition.Kind, index + 1, step.Definition.Title,
            step.Definition.Why, step.Definition.Effect, step.Definition.Required,
            step.Complete ? MarketplaceSetupStepStatus.Complete
                : index == firstIncomplete ? MarketplaceSetupStepStatus.Current
                : step.Definition.Required ? MarketplaceSetupStepStatus.Blocked : MarketplaceSetupStepStatus.Optional,
            step.Issues)
        {
            CustomerAction = step.Definition.Action,
            PerformedAutomatically = step.Definition.Automatic,
            Includes = step.Definition.Includes
        }).ToList();
        steps.Add(new("finish", MarketplaceSetupStepKind.Finish, steps.Count + 1,
            "Finish pack setup", "This final check confirms that every required dependency is ready.",
            "The pack becomes ready to create and activate tenant-owned Workflows. Existing assets remain unchanged.",
            true, firstIncomplete == candidates.Count ? MarketplaceSetupStepStatus.Current : MarketplaceSetupStepStatus.Blocked,
            firstIncomplete == candidates.Count ? [] : ["Complete the required setup steps first."])
        {
            CustomerAction = "Confirm setup is complete, then open or create the Workflow variations you need.",
            Includes = ["Tenant-owned assets", "Saved bindings", "Editable Workflow drafts"]
        });
        return new(installation.InstallationId, pack.PackCode, pack.Version,
            Math.Min(firstIncomplete + 1, steps.Count), steps.Count,
            firstIncomplete == candidates.Count, steps);
    }

    private static IReadOnlyList<StepDefinition> Definitions(MarketplacePackDefinition pack)
    {
        var result = new List<StepDefinition>
        {
            new("review", MarketplaceSetupStepKind.Review, "Review what you are installing",
                "This confirms that the pack fits the process you want to automate.",
                $"Contentverse will prepare {pack.DocumentTypes.Count} Document Type(s), {pack.WorkflowTemplates.Count} Workflow starting point(s), and {pack.NotificationTemplates.Count} notification template(s).",
                true, false, "Review the included assets and start the guided installation.",
                [.. pack.DocumentTypes.Select(value => value.Name), .. pack.WorkflowTemplates.Select(value => value.Name), .. pack.NotificationTemplates.Select(value => value.Name)])
        };
        if (pack.DocumentTypes.Count > 0)
            result.Add(new("document-types", MarketplaceSetupStepKind.DocumentTypes, "Create Document Types and fields",
                "Workflows need governed fields and document behavior before later mappings can be checked.",
                "The included definitions become tenant-owned editable drafts; pack updates will not overwrite your changes.",
                true, true, "Review the Document Types Contentverse created for your organization.",
                pack.DocumentTypes.Select(value => $"{value.Name} ({value.Fields.Count} fields)").ToArray()));
        if (pack.ResourceSlots.Count > 0)
            result.Add(new("forms-templates", MarketplaceSetupStepKind.FormsAndTemplates, "Choose forms and document templates",
                "Collection, generation, or signing steps need tenant-owned templates that match your organization.",
                "The selected stable template IDs will be copied into each new Workflow; template content and credentials are not copied into the pack.",
                pack.ResourceSlots.Any(slot => slot.Required), false, "Choose an existing tenant-owned template for each required item.",
                pack.ResourceSlots.Select(value => value.Name).ToArray()));
        if (pack.AssignmentSlots.Count + pack.RoleSlots.Count > 0)
            result.Add(new("people", MarketplaceSetupStepKind.PeopleAndGroups, "Choose who performs each action",
                "Tasks and approvals cannot be activated until Contentverse can resolve real tenant users or groups.",
                "Stable tenant user or group identifiers are stored; editable display names are never used as identity.",
                true, false, "Select a real tenant user or group for every required action.",
                pack.AssignmentSlots.Select(value => value.Name).Concat(pack.RoleSlots.Select(value => value.Name)).ToArray()));
        if (pack.ConnectionSlots.Count > 0)
            result.Add(new("connections", MarketplaceSetupStepKind.ConnectionsAndAdapters, "Connect required services",
                "The Workflow needs these services to exchange information outside Contentverse.",
                "Contentverse stores compatible connection references while credentials remain in the integration vault.",
                pack.ConnectionSlots.Any(slot => slot.Required), false, "Choose a compatible active connection for each required service.",
                pack.ConnectionSlots.Select(value => value.Name).ToArray()));
        if (pack.NotificationTemplates.Count > 0)
            result.Add(new("notifications", MarketplaceSetupStepKind.NotificationsAndReminders, "Review notifications and reminders",
                "Recipients should understand what happened and when action is required.",
                "Included notification templates become tenant-owned editable assets with bounded reminder policies.",
                true, true, "Review the notification templates Contentverse created.",
                pack.NotificationTemplates.Select(value => value.Name).ToArray()));
        result.Add(new("workflows", MarketplaceSetupStepKind.WorkflowVariations, "Choose Workflow variations",
            "A pack may contain several starting points; create only the processes your organization needs.",
            "Each selection creates an independent tenant-owned editable Workflow draft. You may create more variations later.",
            true, false, "Choose a starting point and create at least one editable Workflow.",
            pack.WorkflowTemplates.Select(value => value.Name).ToArray()));
        result.Add(new("preview", MarketplaceSetupStepKind.WorkflowPreview, "Review what will happen",
            "A plain-language preview helps verify the automation before activation.",
            "No running Workflow is changed. You can open the Designer to inspect routes and adjust the draft.",
            true, false, "Review the created Workflow and open it in the Designer when you want to make changes.",
            ["Start", "Actions and assignments", "Decisions and repeat routes", "Completion and attention routes"]));
        return result;
    }

    private static string[] Issues(MarketplaceSetupStepKind kind, MarketplacePackDefinition pack,
        MarketplacePackInstallation installation, int installedDocumentTypes,
        int installedNotificationTemplates, int createdWorkflows) => kind switch
    {
        MarketplaceSetupStepKind.Review => [],
        MarketplaceSetupStepKind.DocumentTypes when installedDocumentTypes < pack.DocumentTypes.Count =>
            ["One or more included Document Types still need to be created."],
        MarketplaceSetupStepKind.FormsAndTemplates => pack.ResourceSlots.Where(slot => slot.Required
            && !installation.ResourceBindings.ContainsKey(slot.SlotKey)).Select(slot => $"Choose {slot.Name}.").ToArray(),
        MarketplaceSetupStepKind.PeopleAndGroups => pack.AssignmentSlots.Where(slot => slot.Required
                && (!installation.RoleBindings.TryGetValue(slot.SlotKey, out var assignment)
                    || !IsStableAssignment(assignment))).Select(slot => $"Choose who performs {slot.Name}.")
            .Concat(pack.RoleSlots.Where(slot => slot.Required && !installation.RoleBindings.ContainsKey(slot.SlotKey))
                .Select(slot => $"Choose who performs {slot.Name}.")).ToArray(),
        MarketplaceSetupStepKind.ConnectionsAndAdapters => pack.ConnectionSlots.Where(slot => slot.Required
            && !installation.ConnectionBindings.ContainsKey(slot.SlotKey)).Select(slot => $"Choose a compatible {slot.Name} connection.").ToArray(),
        MarketplaceSetupStepKind.NotificationsAndReminders when installedNotificationTemplates < pack.NotificationTemplates.Count =>
            ["One or more notification templates still need to be installed."],
        MarketplaceSetupStepKind.WorkflowVariations when createdWorkflows == 0 => ["Create at least one Workflow variation."],
        MarketplaceSetupStepKind.WorkflowPreview when createdWorkflows == 0 => ["Create a Workflow before reviewing its behavior."],
        _ => []
    };

    private static bool IsStableAssignment(string value)
    {
        var parts = value.Split(':', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0] is "user" or "group" && Guid.TryParse(parts[1], out _);
    }

    private sealed record StepDefinition(string Key, MarketplaceSetupStepKind Kind, string Title,
        string Why, string Effect, bool Required, bool Automatic, string Action, IReadOnlyList<string> Includes);
}
