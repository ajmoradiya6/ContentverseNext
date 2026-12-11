using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.DataProtection;

namespace Contentverse.Api;

internal sealed record AssistantActionCard(
    string Type,
    string Title,
    string Description,
    IReadOnlyList<string> Details,
    string ConfirmationLabel,
    string Token,
    DateTimeOffset ExpiresAt);

internal sealed record AssistantLink(string Label, string Href, bool OpenInNewTab = true);

internal sealed record AssistantActionConfirmationRequest(string Token);

internal sealed record AssistantPendingAction(
    string ToolName,
    IReadOnlyList<string> MissingArguments);

internal sealed record AssistantActionToken(
    string TenantId,
    string UserId,
    string Type,
    string TargetId,
    string Name,
    string Outcome,
    long RowVersion,
    DateTimeOffset IssuedAt,
    string? Comment = null);

internal sealed class AssistantActionService(
    IDataProtectionProvider protection,
    IWorkflowRepository workflowDefinitions,
    IWorkflowRuntimeRepository workflowRuntime)
{
    private const string WorkflowDraft = "WorkflowDraft.Create";
    private const string TaskAdvance = "WorkflowTask.Advance";
    internal const string CreateWorkflowTool = "actions.create_workflow_draft";
    internal const string AdvanceTaskTool = "actions.advance_task";
    private const string PendingKindPrefix = "ActionClarification:";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ITimeLimitedDataProtector protector = protection
        .CreateProtector("Contentverse.AssistantAction.v1")
        .ToTimeLimitedDataProtector();

    public async ValueTask<object?> TryProposeAsync(
        AssistantIntentPlan plan, AssistantContextRequest context, ApplicationUser user,
        CancellationToken ct)
    {
        if (plan.ToolName?.Equals(CreateWorkflowTool, StringComparison.OrdinalIgnoreCase) == true)
            return ProposeWorkflow(plan, context.Scope, user);
        if (plan.ToolName?.Equals(AdvanceTaskTool, StringComparison.OrdinalIgnoreCase) == true)
            return await ProposeTaskAdvanceAsync(plan, context, user, ct);
        return null;
    }

    internal static AssistantPendingAction? PendingFrom(IReadOnlyList<AssistantHistoryItem>? history)
    {
        var kind = history?.LastOrDefault(value =>
            value.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))?.Kind;
        if (string.IsNullOrWhiteSpace(kind) || !kind.StartsWith(PendingKindPrefix, StringComparison.Ordinal))
            return null;
        var values = kind[PendingKindPrefix.Length..].Split(':', StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
        if (values.Length < 1) return null;
        var toolName = values[0];
        if (toolName is not CreateWorkflowTool and not AdvanceTaskTool) return null;
        return new(toolName, values.Skip(1).Take(10).ToArray());
    }

    public async ValueTask<object> ConfirmAsync(
        string token, string tenantId, ApplicationUser user, CancellationToken ct)
    {
        AssistantActionToken payload;
        try
        {
            payload = JsonSerializer.Deserialize<AssistantActionToken>(protector.Unprotect(token), Json)
                      ?? throw new CryptographicException();
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        {
            return Failure("This action preview is invalid or has expired. Ask the assistant to prepare it again.");
        }

        if (!string.Equals(payload.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(payload.UserId, user.UserId, StringComparison.Ordinal))
            return Failure("This action preview belongs to a different user or organization.");

        return payload.Type switch
        {
            WorkflowDraft => await CreateWorkflowDraftAsync(payload, user, ct),
            TaskAdvance => await AdvanceTaskAsync(payload, user, ct),
            _ => Failure("This action type is no longer supported.")
        };
    }

    private object ProposeWorkflow(AssistantIntentPlan plan, string scope, ApplicationUser user)
    {
        if (!user.CanAdministerTenant())
            return Failure("Creating workflow definitions requires tenant-administrator permission.", scope);
        var name = ReadStringArgument(plan, "name");
        if (string.IsNullOrWhiteSpace(name))
            return Clarification(plan, scope, CreateWorkflowTool, ["name"],
                "What should I name the workflow?");
        name = name.Trim();
        if (name.Length > 160)
            return Failure("The workflow name must be 160 characters or fewer.", scope);
        var code = WorkflowDefinitionValidator.NormalizeCode(Slug(name));
        var payload = new AssistantActionToken(user.TenantId, user.UserId, WorkflowDraft, "", name, code, 0,
            DateTimeOffset.UtcNow);
        var expires = DateTimeOffset.UtcNow.Add(Lifetime);
        return Proposal(
            $"I prepared a workflow draft named “{name}”. Nothing has been saved yet.", scope,
            new AssistantActionCard(WorkflowDraft, "Create workflow draft", name,
                ["Availability: all rooms", "Steps: Start → End", $"Workflow code: {code}"],
                "Confirm and create draft", Protect(payload, expires), expires));
    }

    private async ValueTask<object> ProposeTaskAdvanceAsync(
        AssistantIntentPlan plan, AssistantContextRequest context, ApplicationUser user, CancellationToken ct)
    {
        var tasks = await workflowRuntime.ListMyTasksAsync(user.TenantId, user.UserId,
            user.CanonicalUserId, ActorRoles(user), WorkflowWorkItemStatus.Open, ct);
        var target = ResolveTask(ReadStringArgument(plan, "documentName"), context, tasks);
        if (target is null)
            return tasks.Count == 0
                ? Failure("You do not have an open task that can be advanced.", context.Scope)
                : Clarification(plan, context.Scope, AdvanceTaskTool, ["documentName"],
                    "Which document or task do you want to send forward?");

        var outcome = NormalizeOutcome(ReadStringArgument(plan, "outcome"), target);
        if (outcome is null)
            return Clarification(plan, context.Scope, AdvanceTaskTool, ["outcome"],
                $"Do you want to approve, reject, or request changes for {target.DocumentName}?", LinksForTask(target));
        if (WorkflowOutcomePolicy.RequiresSignature(target, outcome) && !target.SignatureSatisfied)
            return Failure($"“{target.DocumentName}” cannot be sent forward yet because a governed signature is required for {outcome.ToLowerInvariant()}.",
                context.Scope, LinksForTask(target));
        var comment = ReadStringArgument(plan, "comment");
        if (string.Equals(outcome, "Rejected", StringComparison.OrdinalIgnoreCase) && target.RejectionReasonRequired &&
            string.IsNullOrWhiteSpace(comment))
            return Clarification(plan, context.Scope, AdvanceTaskTool, ["comment"],
                "What rejection reason should I include?", LinksForTask(target));
        if (string.Equals(outcome, "ChangesRequested", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(comment))
            return Clarification(plan, context.Scope, AdvanceTaskTool, ["comment"],
                "What changes should I request?", LinksForTask(target));

        var payload = new AssistantActionToken(user.TenantId, user.UserId, TaskAdvance,
            target.WorkItemId.ToString(), target.DocumentName, outcome, target.RowVersion, DateTimeOffset.UtcNow,
            comment);
        var expires = DateTimeOffset.UtcNow.Add(Lifetime);
        return Proposal(
            $"I prepared an action to send “{target.DocumentName}” forward from “{target.NodeName}”. Nothing has changed yet.",
            context.Scope,
            new AssistantActionCard(TaskAdvance, "Send document to next task", target.DocumentName,
                [$"Current task: {target.NodeName}", $"Outcome: {outcome}", $"Workflow: {target.WorkflowName}"],
                "Confirm and send", Protect(payload, expires), expires), LinksForTask(target));
    }

    private async ValueTask<object> CreateWorkflowDraftAsync(
        AssistantActionToken payload, ApplicationUser user, CancellationToken ct)
    {
        if (!user.CanAdministerTenant())
            return Failure("Your permission to create workflow definitions is no longer available.");
        var startId = Guid.NewGuid();
        var endId = Guid.NewGuid();
        var command = new SaveWorkflowCommand(null, user.TenantId, payload.Outcome, payload.Name,
            "Created from an AI assistant proposal after explicit user confirmation.",
            WorkflowRoomScope.AllRooms, [],
            new WorkflowGraphDefinition(
                [
                    new(startId, "start", "Start", WorkflowNodeType.Start, 120, 180,
                        new Dictionary<string, string> { ["triggerMode"] = "Manual" }),
                    new(endId, "end", "End", WorkflowNodeType.End, 440, 180,
                        new Dictionary<string, string> { ["finalOutcome"] = "Completed" })
                ],
                [new(Guid.NewGuid(), startId, endId, null, null)]), null, user.UserId);
        WorkflowDefinitionValidator.EnsureValid(command);
        var saved = await workflowDefinitions.SaveDraftAsync(command, ct);
        return Success($"Workflow draft “{saved.Name}” was created. It has not been activated.",
            [new("Open workflow draft", $"/administration/configuration/workflows?workflow={saved.WorkflowId}")]);
    }

    private async ValueTask<object> AdvanceTaskAsync(
        AssistantActionToken payload, ApplicationUser user, CancellationToken ct)
    {
        if (!Guid.TryParse(payload.TargetId, out var workItemId)) return Failure("The task reference is invalid.");
        var current = await workflowRuntime.FindMyOpenTaskAsync(user.TenantId, workItemId, user.UserId,
            user.CanonicalUserId, ActorRoles(user), ct);
        if (current is null) return Failure("This task is no longer open or is no longer assigned to you.");
        if (current.RowVersion != payload.RowVersion)
            return Failure("This task changed after the preview was prepared. Review it again before confirming.");
        if (WorkflowOutcomePolicy.RequiresSignature(current, payload.Outcome) && !current.SignatureSatisfied)
            return Failure("The required governed signature has not been completed.", links: LinksForTask(current));
        var completed = await workflowRuntime.CompleteWorkItemAsync(new(user.TenantId, workItemId, user.UserId,
            user.CanonicalUserId, ActorRoles(user), payload.Outcome, payload.Comment, payload.RowVersion), ct);
        return Success($"“{completed.DocumentName}” was sent forward with outcome {payload.Outcome}.", LinksForTask(completed));
    }

    private string Protect(AssistantActionToken payload, DateTimeOffset expires) =>
        protector.Protect(JsonSerializer.Serialize(payload, Json), expires);

    private static object Proposal(string message, string scope, AssistantActionCard action,
        IReadOnlyList<AssistantLink>? links = null) => new
    {
        message, kind = "ActionProposal", contextScope = scope,
        sources = new[] { "Contentverse permissions", "Live action validation" }, action,
        links = links ?? Array.Empty<AssistantLink>()
    };

    private static object Success(string message, IReadOnlyList<AssistantLink> links) => new
    {
        message, kind = "ActionCompleted", contextScope = "Action", sources = new[] { "Confirmed Contentverse action" }, links
    };

    private static object Failure(string message, string scope = "Action", IReadOnlyList<AssistantLink>? links = null) => new
    {
        message, kind = "ActionBlocked", contextScope = scope,
        sources = new[] { "Contentverse action policy" }, links = links ?? Array.Empty<AssistantLink>()
    };

    private static bool IsWorkflowCreation(string message) =>
        Regex.IsMatch(message, @"\b(create|build|make|design)\b.*\bworkflow\b", RegexOptions.IgnoreCase);

    private static bool IsTaskAdvance(string message) =>
        Regex.IsMatch(message, @"\b(send|move|advance|complete|approve|reject)\b.*\b(next|task|forward|document|invoice)\b|\b(send|move)\b.*\bforward\b",
            RegexOptions.IgnoreCase);

    private static string? ExtractWorkflowName(string message)
    {
        var quoted = Regex.Match(message, "[\"'‘“](?<name>[^\"'’”]{1,160})[\"'’”]");
        if (quoted.Success) return quoted.Groups["name"].Value;
        var named = Regex.Match(message,
            @"\b(?:under\s+the\s+name|named|called|name(?:d)?\s+it)\s+(?<name>[\w][\w ._-]{0,159}?)(?=\s+(?:with|that|which|it\s+should|having|containing)\b|[.,]|$)",
            RegexOptions.IgnoreCase);
        return named.Success ? named.Groups["name"].Value.Trim() : null;
    }

    private static object Clarification(AssistantIntentPlan plan, string scope, string toolName,
        IReadOnlyList<string> missing, string fallbackQuestion, IReadOnlyList<AssistantLink>? links = null) => new
    {
        message = string.IsNullOrWhiteSpace(plan.ClarificationQuestion) ||
                  missing.Any(required => plan.MissingArguments?.Contains(required,
                      StringComparer.OrdinalIgnoreCase) != true)
            ? fallbackQuestion
            : plan.ClarificationQuestion,
        kind = PendingKindPrefix + toolName + ":" + string.Join(':', missing),
        contextScope = scope,
        sources = new[] { "Contentverse action schema" },
        links = links ?? Array.Empty<AssistantLink>()
    };

    private static string? ReadStringArgument(AssistantIntentPlan plan, string name)
    {
        if (plan.ToolArguments is not { ValueKind: JsonValueKind.Object } arguments) return null;
        foreach (var property in arguments.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString()?.Trim();
        return null;
    }

    private static string Slug(string value)
    {
        var slug = Regex.Replace(value.Trim().ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? $"workflow-{Guid.NewGuid():N}"[..17] : slug[..Math.Min(80, slug.Length)];
    }

    private static WorkflowWorkItem? ResolveTask(
        string? documentName, AssistantContextRequest context, IReadOnlyList<WorkflowWorkItem> tasks)
    {
        if (context.Entities?.FirstOrDefault(value => value.Selected && value.Kind == "Task") is { } selected &&
            Guid.TryParse(selected.Id, out var selectedId))
            return tasks.FirstOrDefault(value => value.WorkItemId == selectedId);
        if (context.DocumentId is Guid documentId)
            return tasks.FirstOrDefault(value => value.DocumentId == documentId);
        var named = string.IsNullOrWhiteSpace(documentName)
            ? []
            : tasks.Where(value => value.DocumentName.Equals(documentName, StringComparison.OrdinalIgnoreCase) ||
                                   value.NodeName.Equals(documentName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (named.Length == 1) return named[0];
        return tasks.Count == 1 ? tasks[0] : null;
    }

    private static string? NormalizeOutcome(string? requested, WorkflowWorkItem task)
    {
        if (task.WorkItemPurpose == "Resubmission") return "Resubmitted";
        if (task.NodeType != WorkflowNodeType.Approval) return "Completed";
        return requested?.ToUpperInvariant() switch
        {
            "APPROVED" or "APPROVE" => "Approved",
            "REJECTED" or "REJECT" => "Rejected",
            "CHANGESREQUESTED" or "REQUESTCHANGES" => "ChangesRequested",
            _ => null
        };
    }

    private static IReadOnlyList<AssistantLink> LinksForTask(WorkflowWorkItem task) =>
        [new($"Open {task.DocumentName}", $"/viewer/{task.DocumentId}")];

    private static IReadOnlySet<string> ActorRoles(ApplicationUser user) => user.Roles
        .Concat(user.AccessProfiles.SelectMany(profile => new[] { profile.ProfileCode, profile.DisplayName }))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
