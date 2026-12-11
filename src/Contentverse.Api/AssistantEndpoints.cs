using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Contentverse.Thumbnailing;

namespace Contentverse.Api;

internal sealed record AssistantContextRequest(
    string Route,
    string Scope,
    Guid? DocumentId = null,
    Guid? DocumentVersionId = null,
    Guid? ContentItemId = null,
    Guid? ContentItemVersionId = null,
    string? ContentItemName = null,
    int? PageNumber = null,
    IReadOnlyList<AssistantPageEntity>? Entities = null);

internal sealed record AssistantPageEntity(
    string Kind,
    string Id,
    string Name,
    string? Description = null,
    bool Selected = false);

internal sealed record AssistantReference(
    string Kind,
    Guid Id,
    string Name,
    Guid? RoomId = null,
    Guid? ParentId = null,
    int? Ordinal = null,
    int? VersionNumber = null);

internal sealed record AssistantChoice(string Label, string Message, AssistantReference Reference);

internal sealed record AssistantHistoryItem(string Role, string Message, string? Kind = null);

internal sealed record AssistantMessageRequest(
    string? Message,
    AssistantContextRequest? Context,
    IReadOnlyList<AssistantReference>? References = null,
    IReadOnlyList<AssistantHistoryItem>? History = null,
    AssistantReference? SelectedReference = null,
    Guid? ConversationId = null);

internal static class AssistantEndpoints
{
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    public static void MapAssistantEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/assistant").RequireAuthorizationIfKeycloak(configuration);
        group.MapPost("/messages", async (
            AssistantMessageRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentContentService documents, IWorkflowRuntimeRepository workflows, IWorkflowRepository workflowDefinitions,
            IDocumentRepository documentRepository, IRepositoryWorkspaceRepository repository,
            IDocumentAccessPolicy documentAccess, IRoomRepository rooms, IAuditTrailReader auditReader,
            ISaasAdministrationRepository roomAccess, DeploymentProfile deployment, IAuditTrail audit,
            IDocumentAiPageRenderer pageRenderer, IAssistantModelProvider assistantModel,
            IAssistantConversationRepository conversations, IAssistantToolRegistry assistantTools,
            ContentverseMcpToolService mcpTools, AssistantActionService assistantActions,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var message = request.Message?.Trim();
            if (string.IsNullOrWhiteSpace(message) || message.Length > 4000)
                return Results.BadRequest(new { error = "AssistantMessageInvalid" });
            var context = request.Context ?? new AssistantContextRequest("/", "Workspace");
            if (context.Route.Length > 500 || context.Scope.Length > 100 || context.ContentItemName?.Length > 500 ||
                context.Entities?.Count > 100 || context.Entities?.Any(value =>
                    value.Kind.Length > 50 || value.Id.Length > 100 || value.Name.Length > 500 || value.Description?.Length > 1000) == true)
                return Results.BadRequest(new { error = "AssistantContextInvalid" });
            if (request.References?.Count > 100 || request.References?.Any(value =>
                    value.Kind.Length > 50 || value.Name.Length > 500) == true)
                return Results.BadRequest(new { error = "AssistantReferencesInvalid" });
            if (request.History?.Count > 20 || request.History?.Any(value =>
                    value.Role.Length > 20 || value.Message.Length > 4000 || value.Kind?.Length > 100) == true)
                return Results.BadRequest(new { error = "AssistantHistoryInvalid" });

            var conversationId = request.ConversationId is Guid requestedConversationId &&
                                 requestedConversationId != Guid.Empty
                ? requestedConversationId
                : Guid.NewGuid();
            var storedConversation = await conversations.FindAsync(
                tenant.Current.TenantId, user.UserId, conversationId, 20, 100, ct);
            var references = MergeReferences(request.References ?? [],
                storedConversation?.References.Select(FromStoredReference) ?? []);
            var history = storedConversation is null
                ? request.History ?? []
                : storedConversation.Messages.Select(value =>
                    new AssistantHistoryItem(value.Role, value.Message, value.Kind)).ToArray();
            var availableTools = assistantTools.AvailableFor(user);
            var pendingAction = AssistantActionService.PendingFrom(history);
            var planning = await assistantModel.PlanAsync(
                new AssistantPlanningRequest(message, context, history, references,
                    request.SelectedReference, availableTools, pendingAction), ct);
            var plannedIntent = planning.Plan ??
                                BuildFallbackPlan(message, context, references, request.SelectedReference);
            var constrainedPlan = ApplyQuestionConstraints(ApplyConversationConstraints(
                plannedIntent, message, history, references, request.SelectedReference), message, context);
            var turn = PrepareTurn(constrainedPlan, references, request.SelectedReference);
            var plan = turn.Plan;
            var turnReferences = turn.References;

            object response;
            // The model plans the action and extracts schema-bound arguments. This service remains
            // authoritative for permissions, validation, confirmation tokens, and execution.
            var actionProposal = await assistantActions.TryProposeAsync(plan, context, user, ct);
            var mcpInvocation = actionProposal is null
                ? BuildMcpInvocation(plan, context, turnReferences, turn.SelectedReference, message)
                : null;
            if (actionProposal is not null)
            {
                response = actionProposal;
            }
            else if (mcpInvocation is not null && assistantTools.IsAllowed(mcpInvocation.Value.Name, user))
            {
                var toolResult = await mcpTools.CallAsync(
                    mcpInvocation.Value.Name, mcpInvocation.Value.Arguments, user, ct);
                response = AnswerWithLinks(await assistantModel.ComposeAsync(message,
                        "Answer using only the structured, permission-filtered Contentverse MCP tool result. " +
                        "If isError is true, explain the verified limitation briefly. Do not invent missing records. " +
                        "Keep identifiers only when useful to distinguish records.",
                        new { tool = mcpInvocation.Value.Name, toolResult.IsError, toolResult.StructuredContent }, ct),
                    context.Scope, LinksFromMcp(toolResult.StructuredContent),
                    ReferencesFromMcp(toolResult.StructuredContent),
                    $"Contentverse MCP: {mcpInvocation.Value.Name}");
            }
            else if (plan.Is("Mutation"))
            {
                response = ActionNotEnabled(context.Scope);
            }
            else if (user.CanViewDocuments() && assistantTools.IsAllowed(RepositoryToolFor(plan), user) &&
                     await TryAnswerRepositoryAsync(
                         message, context, turnReferences, history, turn.SelectedReference, plan,
                         tenant.Current.TenantId, user,
                         rooms, roomAccess, deployment, repository, documentRepository, documents,
                         documentAccess, pageRenderer, configuration, assistantModel, ct) is { } repositoryAnswer)
            {
                response = repositoryAnswer;
            }
            else if (plan.Is("WorkflowQuery") || ShouldHandleWorkflow(message, context))
            {
                if (!user.CanAdministerTenant())
                    return Results.Json(new { error = "WorkflowAdministrationDenied" }, statusCode: StatusCodes.Status403Forbidden);
                var catalog = await workflowDefinitions.ListAsync(tenant.Current.TenantId, ct);
                var target = ResolveWorkflow(message, context, catalog, turn.SelectedReference);
                if (target is not null)
                {
                    var definition = await workflowDefinitions.FindAsync(tenant.Current.TenantId, target.WorkflowId, ct);
                    if (definition is null) return Results.NotFound();
                    response = Answer(await assistantModel.ComposeAsync(message,
                             "Explain the requested Contentverse workflow to a non-technical customer. Give its purpose and status first, then compactly cover ordered steps, assignments, branches, conditions, timers, escalations, notifications, and ending paths when present. Omit categories that are absent. Never invent missing behavior.",
                            WorkflowDefinitionEvidence(definition), ct),
                        "WorkflowDefinition", "Workflow definition");
                }
                else
                {
                    response = Answer(await assistantModel.ComposeAsync(message,
                             "Answer using only this authorized workflow catalog. Resolve workflow names and codes from the question. If the reference is genuinely ambiguous, ask one short clarification question naming the likely choices.",
                            catalog.Select(value => new
                            {
                                value.WorkflowId, value.WorkflowCode, value.Name, value.Description,
                                value.LifecycleStatus, value.ActiveVersion, value.DraftVersion, value.UpdatedAt
                            }), ct),
                        "WorkflowDesigner", "Authorized workflow catalog");
                }
            }
            else if (plan.Is("TaskQuery") || IsTaskIntent(message, context))
            {
                var tasks = await workflows.ListMyTasksAsync(tenant.Current.TenantId, user.UserId,
                    user.CanonicalUserId, ActorRoles(user), null, ct);
                response = VerifiedAnswer(await assistantModel.ComposeAsync(message,
                         "Answer the user's question about their personal task queue using only the live task evidence. Explain counts clearly, mention overlapping categories when relevant, and include concise task details when requested.",
                        TaskEvidence(tasks), ct),
                    "MyTasks", tasks.Take(100).Select(value => new AssistantReference(
                        "Task", value.WorkItemId, value.DocumentName, ParentId: value.DocumentId)).ToArray(),
                    "Live workflow task queue");
            }
            else if (context.DocumentId is Guid documentId)
            {
                var manifest = await documents.GetManifestAsync(tenant.Current.TenantId, documentId,
                    context.DocumentVersionId, ct);
                if (manifest?.Document.RoomId is not Guid roomId) return Results.NotFound();
                if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, roomAccess, deployment, ct))
                    return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
                if (IsWorkflowIntent(message))
                {
                    var workflow = await workflows.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
                    if (workflow is not null)
                        workflow = WorkflowRuntimeEndpoints.FilterComments(workflow, user);
                    var activity = DocumentEndpoints.FilterDocumentActivity(
                        await auditReader.ListForDocumentAsync(tenant.Current.TenantId, documentId, 200, ct),
                        user);
                    response = new
                    {
                        message = await SummarizeWorkflowAsync(message, manifest.Document.Name, workflow, activity,
                            assistantModel, ct),
                        kind = "Answer",
                        contextScope = "DocumentWorkflow",
                        sources = new[] { "Workflow runtime", "Document audit history" }
                    };
                }
                else
                {
                    var currentFile = context.ContentItemId is not null;
                    response = Answer(await assistantModel.ComposeAsync(message,
                             "Answer from the available document metadata. The actual file text is not present in this evidence, so do not summarize or invent its contents. If the question requires content, explain specifically that this file or document version needs text preparation and file-level indexing.",
                            new
                            {
                                document = new
                                {
                                    manifest.Document.Name, manifest.Document.ContentType, manifest.Document.SizeBytes,
                                    manifest.Document.Status, manifest.Document.DocumentTypeCode,
                                    manifest.Document.DocumentTypeName, manifest.Document.CreatedAt
                                },
                                version = new
                                {
                                    manifest.Version.VersionNumber, manifest.Version.RevisionNumber,
                                    manifest.Version.State, manifest.Version.Comment, manifest.Version.CreatedAt
                                },
                                requestedScope = currentFile ? "CurrentFile" : "EntireDocument",
                                currentFile = currentFile ? context.ContentItemName : null,
                                extractedContentAvailable = false
                            }, ct),
                        currentFile ? "CurrentFile" : "EntireDocument", "Document metadata");
                }
            }
            else
            {
                response = context.Scope is "Documents" or "SelectedDocument" ||
                           context.Entities?.Any(value => value.Kind is "Folder" or "Document" or "File") == true
                    ? VerifiedAnswer(
                        "I could not resolve a unique authorized Contentverse item from that request. No repository facts were inferred from the current screen. Include the folder, document, or file name and I will search all locations you can access.",
                        "Repository", [], "Contentverse access policy")
                    : Answer(await assistantModel.ComposeAsync(message,
                             "Infer what the customer means from the current Contentverse page and visible authorized entities. Answer only from supplied context. Do not claim that an action occurred. If required data is absent, explain what is missing in plain language; do not give a generic capabilities script.",
                            new
                            {
                                currentPage = context.Route,
                                context.Scope,
                                visibleEntities = (context.Entities ?? []).Select(value => new
                                {
                                    value.Kind, value.Id, value.Name, value.Description, value.Selected
                                })
                            }, ct),
                        context.Scope, "Current Contentverse page");
            }

            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                "assistant.message_answered", "AssistantConversation", null, true, null,
                new Dictionary<string, string>
                {
                    ["route"] = context.Route,
                    ["scope"] = context.Scope,
                    ["documentId"] = context.DocumentId?.ToString() ?? "",
                    ["intent"] = plan.Intent,
                    ["tool"] = ToolFor(plan),
                    ["plannedTool"] = plan.ToolName ?? "",
                    ["aiPlannerStatus"] = planning.Status,
                    ["aiPlannerDurationMs"] = planning.DurationMilliseconds.ToString(),
                    ["aiModel"] = planning.ModelId,
                    ["conversationId"] = conversationId.ToString()
                }, DateTimeOffset.UtcNow), ct);
            // Normalize nested records (action cards, links, references) to the same camel-case
            // contract used by ASP.NET's web JSON serializer before metadata is merged in.
            var responseElement = JsonSerializer.SerializeToElement(response, ResponseJson);
            var responseMessage = responseElement.GetProperty("message").GetString() ?? "";
            var responseKind = responseElement.TryGetProperty("kind", out var kindElement)
                ? kindElement.GetString()
                : null;
            var responseReferences = responseElement.TryGetProperty("references", out var referencesElement)
                ? JsonSerializer.Deserialize<AssistantReference[]>(referencesElement.GetRawText(),
                      new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? []
                : [];
            try
            {
                var now = DateTimeOffset.UtcNow;
                await conversations.AppendExchangeAsync(
                    tenant.Current.TenantId, user.UserId, conversationId,
                    new AssistantConversationMessageRecord("user", message, null, now),
                    new AssistantConversationMessageRecord("assistant", responseMessage, responseKind, now),
                    responseReferences.Select(ToStoredReference).ToArray(), ct);
            }
            catch (UnauthorizedAccessException)
            {
                return Results.Json(new { error = "AssistantConversationAccessDenied" },
                    statusCode: StatusCodes.Status403Forbidden);
            }
            return Results.Ok(AddExecutionMetadata(responseElement, conversationId, planning));
        });

        group.MapPost("/actions/confirm", async (
            AssistantActionConfirmationRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            AssistantActionService assistantActions,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 20_000)
                return Results.BadRequest(new { error = "AssistantActionTokenInvalid" });
            return Results.Ok(await assistantActions.ConfirmAsync(
                request.Token, tenant.Current.TenantId, user, ct));
        });
    }

    private static AssistantReference FromStoredReference(AssistantConversationReferenceRecord value) =>
        new(value.Kind, value.Id, value.Name, value.RoomId, value.ParentId, value.Ordinal, value.VersionNumber);

    private static AssistantConversationReferenceRecord ToStoredReference(AssistantReference value) =>
        new(value.Kind, value.Id, value.Name, value.RoomId, value.ParentId, value.Ordinal, value.VersionNumber);

    private static IReadOnlyList<AssistantReference> MergeReferences(
        IReadOnlyList<AssistantReference> current, IEnumerable<AssistantReference> stored)
    {
        var result = new List<AssistantReference>();
        var seen = new HashSet<(string Kind, Guid Id)>();
        foreach (var reference in current.Concat(stored))
            if (seen.Add((reference.Kind.ToUpperInvariant(), reference.Id))) result.Add(reference);
        return result.Take(100).ToArray();
    }

    private static IReadOnlyDictionary<string, object?> AddExecutionMetadata(
        JsonElement response, Guid conversationId, AssistantPlanningResult planning)
    {
        var result = response.EnumerateObject()
            .ToDictionary(value => value.Name, value => (object?)value.Value.Clone(), StringComparer.Ordinal);
        result["conversationId"] = conversationId;
        result["ai"] = new
        {
            plannerUsed = planning.UsedModel,
            plannerStatus = planning.Status,
            planning.DurationMilliseconds,
            planning.Provider,
            planning.ModelId,
            fallbackUsed = !planning.UsedModel
        };
        return result;
    }

    internal static string RepositoryToolFor(AssistantIntentPlan plan) => plan.Intent.ToUpperInvariant() switch
    {
        "LISTCONTENTS" => "repository.list_contents",
        "DOCUMENTDETAILS" => "repository.get_document",
        "FILEDETAILS" => "repository.get_file",
        "SUMMARIZEFILE" => "repository.analyze_file",
        "LOCATEENTITY" => "repository.search_entities",
        _ => "repository.search_entities"
    };

    internal static string ToolFor(AssistantIntentPlan plan) => plan.Intent.ToUpperInvariant() switch
    {
        "TASKQUERY" => "tasks.list_mine",
        "WORKFLOWQUERY" => "workflows.read",
        "MUTATION" => "actions.preview",
        _ => RepositoryToolFor(plan)
    };

    internal static AssistantIntentPlan ApplyConversationConstraints(
        AssistantIntentPlan plan,
        string message,
        IReadOnlyList<AssistantHistoryItem> history,
        IReadOnlyList<AssistantReference> references,
        AssistantReference? selectedReference)
    {
        if (plan.ToolName is AssistantActionService.CreateWorkflowTool or AssistantActionService.AdvanceTaskTool)
            return plan with { Domain = "Action" };

        if (selectedReference?.Kind.Equals("File", StringComparison.OrdinalIgnoreCase) == true)
        {
            var analyzeSelectedFile = plan.Is("SummarizeFile") || plan.NeedsContentAnalysis ||
                                      message.Contains("summar", StringComparison.OrdinalIgnoreCase) ||
                                      message.Contains("analy", StringComparison.OrdinalIgnoreCase);
            return plan with
            {
                Intent = analyzeSelectedFile ? "SummarizeFile" : "FileDetails",
                TargetKind = "File",
                EntityName = selectedReference.Name,
                ReferenceIndex = ReferenceIndex(references, selectedReference),
                NeedsContentAnalysis = analyzeSelectedFile,
                ToolName = analyzeSelectedFile ? "repository.analyze_file" : "repository.get_file",
                Domain = "Document",
                UsesConversationContext = true
            };
        }

        var lastAssistant = history.LastOrDefault(value =>
            value.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase));
        var awaitingFileSelection = lastAssistant?.Message.Contains(
            "which file you want summarized", StringComparison.OrdinalIgnoreCase) == true;
        if (!awaitingFileSelection) return plan;

        var requestedFileName = ExtractFileName(message);
        if (string.IsNullOrWhiteSpace(requestedFileName)) return plan;
        var exactFiles = references.Select((value, index) => (Reference: value, Index: index))
            .Where(value => value.Reference.Kind.Equals("File", StringComparison.OrdinalIgnoreCase) &&
                            value.Reference.Name.Equals(requestedFileName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (exactFiles.Length == 0) return plan;
        return plan with
        {
            Intent = "SummarizeFile",
            TargetKind = "File",
            EntityName = requestedFileName,
            ReferenceIndex = exactFiles.Length == 1 ? exactFiles[0].Index : null,
            NeedsContentAnalysis = true,
            ToolName = "repository.analyze_file",
            Confidence = 1,
            Domain = "Document",
            UsesConversationContext = true
        };
    }

    internal static AssistantIntentPlan ApplyQuestionConstraints(
        AssistantIntentPlan plan, string message, AssistantContextRequest context)
    {
        // Mutating tools already passed permission-filtered model selection and must not be
        // replaced merely because the request was made from the Tasks page.
        if (plan.ToolName is AssistantActionService.CreateWorkflowTool or AssistantActionService.AdvanceTaskTool)
            return plan with { Domain = "Action" };

        // A personal task-queue question can only be answered by the signed-in user's live
        // workflow queue. Reject repository tools even when stale folder/document references
        // remain in the conversation and the model selected one of them.
        if (IsTaskIntent(message, context))
            return plan with
            {
                Intent = "TaskQuery",
                TargetKind = "Task",
                EntityName = null,
                ReferenceIndex = null,
                NeedsContentAnalysis = false,
                ToolName = "tasks.list_mine",
                ToolArguments = JsonSerializer.SerializeToElement(new { status = "Open" }),
                MissingArguments = [],
                ClarificationQuestion = null,
                Confidence = 1,
                Domain = "Tasks",
                UsesConversationContext = false
            };

        return plan;
    }

    internal sealed record AssistantTurn(
        AssistantIntentPlan Plan,
        IReadOnlyList<AssistantReference> References,
        AssistantReference? SelectedReference);

    internal static AssistantTurn PrepareTurn(
        AssistantIntentPlan plan,
        IReadOnlyList<AssistantReference> references,
        AssistantReference? selectedReference)
    {
        var domain = NormalizeDomain(plan);
        var compatibleTool = IsToolCompatible(domain, plan.ToolName);
        var normalized = plan with
        {
            Domain = domain,
            ToolName = compatibleTool ? plan.ToolName : DefaultToolFor(plan, domain)
        };

        // Independent turns never inherit an entity from an earlier answer. The current-page
        // selection is still valid because the customer can explicitly select an item before asking.
        if (!normalized.UsesConversationContext)
        {
            var current = selectedReference is null ? Array.Empty<AssistantReference>() : [selectedReference];
            return new(normalized with { ReferenceIndex = null }, current, selectedReference);
        }

        var allowedKinds = DomainReferenceKinds(domain);
        var scoped = references.Where(value => allowedKinds.Contains(value.Kind)).Take(100).ToArray();
        var plannedReference = plan.ReferenceIndex is int index && index >= 0 && index < references.Count
            ? references[index]
            : null;
        var focus = selectedReference ?? plannedReference;
        if (focus is not null && !allowedKinds.Contains(focus.Kind)) focus = null;
        var remappedIndex = focus is null
            ? (int?)null
            : scoped.Select((value, index) => (value, index))
                .Where(value => value.value.Id == focus.Id &&
                                value.value.Kind.Equals(focus.Kind, StringComparison.OrdinalIgnoreCase))
                .Select(value => (int?)value.index).FirstOrDefault();
        return new(normalized with { ReferenceIndex = remappedIndex }, scoped, focus);
    }

    private static string NormalizeDomain(AssistantIntentPlan plan)
    {
        if (!plan.Domain.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return plan.Domain;
        if (plan.ToolName?.StartsWith("tasks.", StringComparison.OrdinalIgnoreCase) == true || plan.Is("TaskQuery"))
            return "Tasks";
        if (plan.ToolName?.StartsWith("workflows.", StringComparison.OrdinalIgnoreCase) == true || plan.Is("WorkflowQuery"))
            return "Workflow";
        if (plan.ToolName?.StartsWith("integrations.", StringComparison.OrdinalIgnoreCase) == true)
            return "Integrations";
        if (plan.ToolName?.StartsWith("actions.", StringComparison.OrdinalIgnoreCase) == true || plan.Is("Mutation"))
            return "Action";
        if (plan.Targets("Document") || plan.Targets("File") || plan.Is("DocumentDetails") ||
            plan.Is("FileDetails") || plan.Is("SummarizeFile") || plan.Is("PageQuestion")) return "Document";
        if (plan.Targets("Folder") || plan.Targets("Room") || plan.Is("ListContents") || plan.Is("LocateEntity"))
            return "Repository";
        return "General";
    }

    private static bool IsToolCompatible(string domain, string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return true;
        return domain.ToUpperInvariant() switch
        {
            "TASKS" => toolName.StartsWith("tasks.", StringComparison.OrdinalIgnoreCase),
            "WORKFLOW" => toolName.StartsWith("workflows.", StringComparison.OrdinalIgnoreCase),
            "INTEGRATIONS" => toolName.StartsWith("integrations.", StringComparison.OrdinalIgnoreCase),
            "ACTION" => toolName.StartsWith("actions.", StringComparison.OrdinalIgnoreCase),
            "DOCUMENT" => toolName.StartsWith("repository.", StringComparison.OrdinalIgnoreCase) ||
                          toolName.Equals("workflows.get_document_runtime", StringComparison.OrdinalIgnoreCase),
            "REPOSITORY" => toolName.StartsWith("repository.", StringComparison.OrdinalIgnoreCase),
            "GENERAL" => false,
            _ => false
        };
    }

    private static string? DefaultToolFor(AssistantIntentPlan plan, string domain) => domain.ToUpperInvariant() switch
    {
        "TASKS" => "tasks.list_mine",
        "WORKFLOW" => plan.Is("WorkflowQuery") ? "workflows.list_definitions" : null,
        "DOCUMENT" or "REPOSITORY" => RepositoryToolFor(plan),
        _ => null
    };

    private static IReadOnlySet<string> DomainReferenceKinds(string domain) => domain.ToUpperInvariant() switch
    {
        "DOCUMENT" => new HashSet<string>(["Document", "File"], StringComparer.OrdinalIgnoreCase),
        "REPOSITORY" => new HashSet<string>(["Folder", "Document", "File"], StringComparer.OrdinalIgnoreCase),
        "WORKFLOW" => new HashSet<string>(["Workflow"], StringComparer.OrdinalIgnoreCase),
        "TASKS" => new HashSet<string>(["Task", "Document"], StringComparer.OrdinalIgnoreCase),
        "INTEGRATIONS" => new HashSet<string>(["Integration"], StringComparer.OrdinalIgnoreCase),
        _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    };

    private static int? ReferenceIndex(
        IReadOnlyList<AssistantReference> references, AssistantReference selectedReference) =>
        references.Select((value, index) => (value, index))
            .Where(value => value.value.Id == selectedReference.Id &&
                            value.value.Kind.Equals(selectedReference.Kind, StringComparison.OrdinalIgnoreCase))
            .Select(value => (int?)value.index)
            .FirstOrDefault();

    internal static (string Name, JsonElement Arguments)? BuildMcpInvocation(
        AssistantIntentPlan plan, AssistantContextRequest context, IReadOnlyList<AssistantReference> references,
        AssistantReference? selectedReference, string message)
    {
        var name = plan.ToolName;
        if (string.IsNullOrWhiteSpace(name) || name is
            "repository.list_contents" or "repository.get_file" or "repository.analyze_file" or
            "repository.get_document" or "repository.search_entities" or
            "workflows.read" or "actions.preview" or AssistantActionService.CreateWorkflowTool or
            AssistantActionService.AdvanceTaskTool) return null;
        var planned = plan.ReferenceIndex is int index && index >= 0 && index < references.Count
            ? references[index] : null;
        var reference = selectedReference ?? planned;
        var documentId = context.DocumentId ??
                         (reference?.Kind.Equals("Document", StringComparison.OrdinalIgnoreCase) == true
                             ? reference.Id : reference?.ParentId) ??
                         references.LastOrDefault(value => value.Kind.Equals("Document", StringComparison.OrdinalIgnoreCase))?.Id;
        if (name is "repository.list_document_files" or "repository.list_document_versions" or
            "repository.get_document_audit" or "workflows.get_document_runtime")
            return documentId is Guid id
                ? (name, JsonSerializer.SerializeToElement(new { documentId = id }))
                : null;
        if (name == "repository.list_folder_contents")
        {
            var folder = reference?.Kind.Equals("Folder", StringComparison.OrdinalIgnoreCase) == true
                ? reference
                : references.LastOrDefault(value => value.Kind.Equals("Folder", StringComparison.OrdinalIgnoreCase));
            return folder?.RoomId is Guid roomId
                ? (name, JsonSerializer.SerializeToElement(new { roomId, folderId = folder.Id }))
                : null;
        }
        if (name == "tasks.list_mine")
        {
            var task = reference?.Kind.Equals("Task", StringComparison.OrdinalIgnoreCase) == true ? reference : null;
            var status = plan.ToolArguments is JsonElement arguments && arguments.ValueKind == JsonValueKind.Object &&
                         arguments.TryGetProperty("status", out var statusValue) &&
                         statusValue.ValueKind == JsonValueKind.String ? statusValue.GetString() : null;
            return (name, JsonSerializer.SerializeToElement(new
            {
                status,
                workItemId = task?.Id
            }));
        }
        if (name == "workflows.list_definitions")
        {
            var workflow = reference?.Kind.Equals("Workflow", StringComparison.OrdinalIgnoreCase) == true ? reference : null;
            if (workflow is not null)
                return (name, JsonSerializer.SerializeToElement(new { workflowId = workflow.Id }));
            return (name, JsonSerializer.SerializeToElement(
                string.IsNullOrWhiteSpace(plan.EntityName) ? new { } : (object)new { query = plan.EntityName }));
        }
        if (name == "workflows.get_definition")
        {
            var workflow = reference?.Kind.Equals("Workflow", StringComparison.OrdinalIgnoreCase) == true ? reference : null;
            return workflow is not null
                ? (name, JsonSerializer.SerializeToElement(new { workflowId = workflow.Id }))
                : null;
        }
        if (name == "integrations.list_connections")
            return (name, JsonSerializer.SerializeToElement(
                string.IsNullOrWhiteSpace(plan.EntityName) ? new { } : (object)new { provider = plan.EntityName }));
        return null;
    }

    private static object Answer(string message, string scope, params string[] sources) => new
    {
        message,
        kind = "Answer",
        contextScope = scope,
        sources,
        references = Array.Empty<AssistantReference>()
    };

    private static object AnswerWithLinks(
        string message, string scope, IReadOnlyList<AssistantLink> links,
        IReadOnlyList<AssistantReference> references, params string[] sources) => new
    {
        message,
        kind = "Answer",
        contextScope = scope,
        sources,
        references,
        links
    };

    internal static IReadOnlyList<AssistantReference> ReferencesFromMcp(object structuredContent)
    {
        var root = JsonSerializer.SerializeToElement(structuredContent,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var references = new List<AssistantReference>();
        TryGuid(root, "roomId", out var resultRoomId);
        var roomId = resultRoomId == Guid.Empty ? (Guid?)null : resultRoomId;
        if (root.TryGetProperty("folders", out var folders) && folders.ValueKind == JsonValueKind.Array)
            foreach (var value in folders.EnumerateArray())
                if (TryGuid(value, "folderId", out var folderId))
                {
                    TryGuid(value, "parentFolderId", out var parentFolderId);
                    references.Add(new("Folder", folderId, GetString(value, "name") ?? "folder", roomId,
                        parentFolderId == Guid.Empty ? null : parentFolderId));
                }
        var selectedDocumentId = Guid.Empty;
        if (root.TryGetProperty("document", out var document) &&
            TryGuid(document, "documentId", out selectedDocumentId))
        {
            TryGuid(document, "roomId", out var documentRoomId);
            references.Add(new("Document", selectedDocumentId, GetString(document, "name") ?? "document",
                documentRoomId == Guid.Empty ? roomId : documentRoomId));
        }
        if (root.TryGetProperty("documents", out var documents) && documents.ValueKind == JsonValueKind.Array)
            foreach (var value in documents.EnumerateArray())
                if (TryGuid(value, "documentId", out var documentId))
                    references.Add(new("Document", documentId, GetString(value, "name") ?? "document", roomId));
        var parentDocumentId = selectedDocumentId == Guid.Empty ? (Guid?)null : selectedDocumentId;
        if (parentDocumentId is Guid parent && root.TryGetProperty("files", out var files) &&
            files.ValueKind == JsonValueKind.Array)
            foreach (var value in files.EnumerateArray())
                if (TryGuid(value, "contentItemId", out var contentItemId))
                    references.Add(new("File", contentItemId, GetString(value, "name") ?? "file", roomId, parent,
                        GetInt(value, "fileNumber") is int fileNumber ? fileNumber - 1 : null,
                        GetInt(value, "versionNumber")));
        if (root.TryGetProperty("workflow", out var workflow) &&
            TryGuid(workflow, "workflowId", out var selectedWorkflowId))
            references.Add(new("Workflow", selectedWorkflowId, GetString(workflow, "name") ?? "workflow"));
        if (root.TryGetProperty("workflows", out var workflows) && workflows.ValueKind == JsonValueKind.Array)
            foreach (var value in workflows.EnumerateArray())
                if (TryGuid(value, "workflowId", out var workflowId))
                    references.Add(new("Workflow", workflowId, GetString(value, "name") ?? "workflow"));
        if (root.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            foreach (var value in tasks.EnumerateArray())
                if (TryGuid(value, "workItemId", out var workItemId))
                {
                    TryGuid(value, "documentId", out var documentId);
                    references.Add(new("Task", workItemId,
                        GetString(value, "documentName") ?? GetString(value, "nodeName") ?? "task",
                        ParentId: documentId == Guid.Empty ? null : documentId));
                }
        return references.DistinctBy(value => (value.Kind, value.Id)).Take(100).ToArray();

        static bool TryGuid(JsonElement value, string property, out Guid id)
        {
            id = Guid.Empty;
            return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var element) &&
                   Guid.TryParse(element.ToString(), out id);
        }
        static string? GetString(JsonElement value, string property) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var element)
                ? element.GetString()
                : null;
        static int? GetInt(JsonElement value, string property) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var element) &&
            element.TryGetInt32(out var result) ? result : null;
    }

    internal static IReadOnlyList<AssistantLink> LinksFromMcp(object structuredContent)
    {
        var root = JsonSerializer.SerializeToElement(structuredContent,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var links = new List<AssistantLink>();
        if (root.TryGetProperty("workflow", out var workflow) && TryGuid(workflow, "workflowId", out var workflowId))
            links.Add(new AssistantLink($"Open {GetString(workflow, "name") ?? "workflow"}",
                $"/administration/configuration/workflows?workflow={workflowId}"));
        if (root.TryGetProperty("workflows", out var workflows) && workflows.ValueKind == JsonValueKind.Array)
            foreach (var item in workflows.EnumerateArray())
                if (TryGuid(item, "workflowId", out workflowId))
                    links.Add(new AssistantLink($"Open {GetString(item, "name") ?? "workflow"}",
                        $"/administration/configuration/workflows?workflow={workflowId}"));
        if (root.TryGetProperty("document", out var document)) AddDocument(document, links);
        if (root.TryGetProperty("documents", out var documents) && documents.ValueKind == JsonValueKind.Array)
            foreach (var item in documents.EnumerateArray()) AddDocument(item, links);
        Guid? parentDocumentId = null;
        if (root.TryGetProperty("document", out document) && TryGuid(document, "documentId", out var documentId))
            parentDocumentId = documentId;
        if (parentDocumentId is Guid parent && root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            foreach (var file in files.EnumerateArray())
                if (TryGuid(file, "contentItemId", out var fileId))
                    links.Add(new AssistantLink(
                        $"Open {GetString(file, "name") ?? "file"}",
                        $"/viewer/{parent}?contentItemId={fileId}"));
        return links.DistinctBy(value => value.Href).Take(25).ToArray();

        static void AddDocument(JsonElement value, ICollection<AssistantLink> destination)
        {
            if (TryGuid(value, "documentId", out var id))
                destination.Add(new AssistantLink($"Open {GetString(value, "name") ?? "document"}", $"/viewer/{id}"));
        }
        static bool TryGuid(JsonElement value, string property, out Guid id)
        {
            id = Guid.Empty;
            return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var element) &&
                   Guid.TryParse(element.ToString(), out id);
        }
        static string? GetString(JsonElement value, string property) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var element)
                ? element.GetString()
                : null;
    }

    private static object VerifiedAnswer(
        string message, string scope, IReadOnlyList<AssistantReference> references, params string[] sources) => new
    {
        message,
        kind = "VerifiedAnswer",
        contextScope = scope,
        sources,
        references,
        links = LinksFromReferences(references)
    };

    private static object VerifiedChoiceAnswer(
        string message, string scope, IReadOnlyList<AssistantReference> references,
        IReadOnlyList<AssistantChoice> choices, params string[] sources) => new
    {
        message,
        kind = "VerifiedAnswer",
        contextScope = scope,
        sources,
        references,
        choices,
        links = LinksFromReferences(references)
    };

    private static IReadOnlyList<AssistantLink> LinksFromReferences(IReadOnlyList<AssistantReference> references) =>
        references.Select(reference => reference.Kind switch
            {
                "Document" => new AssistantLink($"Open {reference.Name}", $"/viewer/{reference.Id}"),
                "File" when reference.ParentId is Guid documentId => new AssistantLink(
                    $"Open {reference.Name}", $"/viewer/{documentId}?contentItemId={reference.Id}"),
                "Folder" when reference.RoomId is Guid roomId => new AssistantLink(
                    $"Open {reference.Name}", $"/documents?roomId={roomId}&folder={reference.Id}"),
                "Task" when reference.ParentId is Guid taskDocumentId => new AssistantLink(
                    $"Open {reference.Name}", $"/viewer/{taskDocumentId}"),
                _ => null
            })
            .OfType<AssistantLink>()
            .DistinctBy(value => value.Href)
            .Take(25)
            .ToArray();

    private sealed record AccessibleRoom(Guid RoomId, string Name);
    private sealed record FolderCandidate(Guid FolderId, Guid RoomId, string RoomName, string Path)
    {
        public string Name => Path.Split(" / ", StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? Path;
    }

    private static async ValueTask<object?> TryAnswerRepositoryAsync(
        string message,
        AssistantContextRequest context,
        IReadOnlyList<AssistantReference> references,
        IReadOnlyList<AssistantHistoryItem> history,
        AssistantReference? selectedReference,
        AssistantIntentPlan plan,
        string tenantId,
        ApplicationUser user,
        IRoomRepository roomRepository,
        ISaasAdministrationRepository roomAccess,
        DeploymentProfile deployment,
        IRepositoryWorkspaceRepository repository,
        IDocumentRepository documentRepository,
        IDocumentContentService documents,
        IDocumentAccessPolicy documentAccess,
        IDocumentAiPageRenderer pageRenderer,
        IConfiguration configuration,
        IAssistantModelProvider assistantModel,
        CancellationToken cancellationToken)
    {
        var plannedReference = plan.ReferenceIndex is int referenceIndex && referenceIndex >= 0 &&
                               referenceIndex < references.Count
            ? references[referenceIndex]
            : null;
        selectedReference ??= plannedReference;
        var folderReference = selectedReference?.Kind.Equals("Folder", StringComparison.OrdinalIgnoreCase) == true
            ? selectedReference
            : plan.Targets("Folder") || plan.Targets("Room")
                ? references.FirstOrDefault(value => value.Kind.Equals("Folder", StringComparison.OrdinalIgnoreCase))
                : null;
        var documentReferences = references.Where(value =>
            value.Kind.Equals("Document", StringComparison.OrdinalIgnoreCase)).ToArray();
        var fileReferences = references.Where(value =>
            value.Kind.Equals("File", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selectedReference?.Kind.Equals("Document", StringComparison.OrdinalIgnoreCase) == true)
            documentReferences = [selectedReference];
        if (selectedReference?.Kind.Equals("File", StringComparison.OrdinalIgnoreCase) == true)
            fileReferences = [selectedReference];
        var pendingFileSummary = history.LastOrDefault(value =>
            value.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))?.Message
            .Contains("which file you want summarized", StringComparison.OrdinalIgnoreCase) == true;
        var requestedFileName = selectedReference?.Kind.Equals("File", StringComparison.OrdinalIgnoreCase) == true
            ? selectedReference.Name
            : plan.Targets("File") && !string.IsNullOrWhiteSpace(plan.EntityName)
                ? plan.EntityName
                : ExtractFileName(message);
        var looksLikeDocumentName = Regex.IsMatch(message, @"\.[A-Za-z0-9]{1,10}\b");
        var explicitlyAsksAboutFile = plan.Targets("File") || plan.Is("FileDetails") || plan.Is("SummarizeFile") ||
                                      plan.Is("Unknown") && (message.Contains("file", StringComparison.OrdinalIgnoreCase) ||
                                      pendingFileSummary && requestedFileName is not null ||
                                      requestedFileName is not null && !message.Contains("document", StringComparison.OrdinalIgnoreCase) ||
                                      fileReferences.Any(value => ContainsName(message, value.Name)));
        var explicitlyAsksAboutDocument = plan.Targets("Document") || plan.Is("DocumentDetails") ||
                                           plan.Is("Unknown") && (message.Contains("document", StringComparison.OrdinalIgnoreCase) ||
                                           looksLikeDocumentName && !explicitlyAsksAboutFile ||
                                           documentReferences.Any(value => ContainsName(message, value.Name)));
        var asksAboutFolder = plan.Targets("Folder") || plan.Targets("Room") ||
                              plan.Is("Unknown") && (message.Contains("folder", StringComparison.OrdinalIgnoreCase) ||
                               message.Contains("inside", StringComparison.OrdinalIgnoreCase) && !looksLikeDocumentName ||
                               folderReference is not null && documentReferences.Length == 0 &&
                               ContainsReferencePronoun(message));
        var asksAboutReferencedDocument = documentReferences.Length > 0 &&
                                           (explicitlyAsksAboutDocument || plan.ReferenceIndex is not null ||
                                            plan.Is("ListContents") && plan.Targets("Document") ||
                                            plan.Is("Unknown") && ContainsReferencePronoun(message) ||
                                            message.Contains("summar", StringComparison.OrdinalIgnoreCase));
        var asksAboutNamedDocument = context.DocumentId is null &&
                                     !IsTaskIntent(message, context) &&
                                     !message.Contains("workflow", StringComparison.OrdinalIgnoreCase) &&
                                     !asksAboutFolder &&
                                     (plan.Targets("Document") && !string.IsNullOrWhiteSpace(plan.EntityName) ||
                                      plan.Is("Unknown") && (message.Contains("document", StringComparison.OrdinalIgnoreCase) ||
                                       Regex.IsMatch(message, @"^\s*(what|who|describe|tell)\b", RegexOptions.IgnoreCase)));
        var accessibleRooms = await ListAccessibleRoomsAsync(
            tenantId, user, roomRepository, roomAccess, deployment, cancellationToken);
        if (accessibleRooms.Count == 0)
            return VerifiedAnswer("You do not currently have access to any Contentverse rooms.",
                "Repository", [], "Contentverse access policy");
        var principal = AccessPrincipal(user);

        var requestedFileOrdinal = ExtractRequestedFileOrdinal(message, context);
        if (requestedFileOrdinal is int oneBasedOrdinal && context.DocumentId is Guid contextDocumentId)
        {
            var parent = await FindAuthorizedDocumentAsync(
                tenantId, contextDocumentId, accessibleRooms, documentRepository, documentAccess, principal,
                cancellationToken);
            if (parent is null)
                return VerifiedAnswer("You do not have access to that document.", "DocumentFile", [],
                    "Document access policy");
            var manifest = await documents.GetManifestAsync(
                tenantId, contextDocumentId, context.DocumentVersionId, cancellationToken);
            if (manifest is null)
                return VerifiedAnswer("That document is no longer available.", "DocumentFile", [],
                    "Document repository");
            var items = new List<DocumentContentItemRecord>();
            DocumentContentCursor? cursor = null;
            do
            {
                var page = await documents.ListContentItemsAsync(
                    tenantId, contextDocumentId, manifest.Version.VersionId, null, cursor, 100, cancellationToken);
                items.AddRange(page.Items);
                cursor = page.NextCursor;
            } while (cursor is not null && items.Count < 1000);
            var target = items.FirstOrDefault(value => value.Ordinal == oneBasedOrdinal - 1);
            if (target is null)
                return VerifiedAnswer(
                    $"This document contains {items.Count} files, so file {oneBasedOrdinal} is not available.",
                    "DocumentFile", items.Take(100).Select(value => new AssistantReference(
                        "File", value.ContentItemId, value.Name, parent.RoomId, parent.DocumentId,
                        value.Ordinal, value.VersionNumber)).ToArray(),
                    "Current document file manifest", "Document access policy");
            var wantsSummary = message.Contains("summar", StringComparison.OrdinalIgnoreCase) ||
                               message.Contains("analy", StringComparison.OrdinalIgnoreCase);
            return wantsSummary
                ? await SummarizeFileAsync(message, target, parent, tenantId, documents,
                    pageRenderer, configuration, assistantModel, cancellationToken)
                : AnswerFile(target, parent, false);
        }

        if (explicitlyAsksAboutFile && !message.Contains("document", StringComparison.OrdinalIgnoreCase))
        {
            var namedFiles = fileReferences.Where(value => ContainsName(message, value.Name)).ToArray();
            var authorizedMatches = new List<(DocumentContentItemRecord File, DocumentListItem Parent)>();
            foreach (var reference in (namedFiles.Length > 0 ? namedFiles : fileReferences))
            {
                if (reference.ParentId is not Guid parentDocumentId) continue;
                var parent = await FindAuthorizedDocumentAsync(
                    tenantId, parentDocumentId, accessibleRooms, documentRepository,
                    documentAccess, principal, cancellationToken);
                if (parent is null) continue;
                var file = await documents.FindContentItemAsync(
                    tenantId, parentDocumentId, reference.Id, cancellationToken);
                if (file is not null && (requestedFileName is null ||
                    file.Name.Equals(requestedFileName, StringComparison.OrdinalIgnoreCase)))
                    authorizedMatches.Add((file, parent));
            }
            if (authorizedMatches.Count == 0 && requestedFileName is not null)
            {
                var found = await documentRepository.SearchContentItemsAsync(
                    tenantId, accessibleRooms.Select(value => value.RoomId).ToArray(),
                    requestedFileName, 100, cancellationToken);
                var readableIds = await documentAccess.FilterReadableAsync(
                    tenantId, found.Select(value => value.File.DocumentId).Distinct().ToArray(),
                    principal, cancellationToken);
                authorizedMatches.AddRange(found.Where(value => readableIds.Contains(value.File.DocumentId))
                    .Select(value => (value.File, ParentFromSearch(value))));
            }
            if (authorizedMatches.Count > 1)
            {
                var refs = authorizedMatches.Take(100).Select(value =>
                    new AssistantReference("File", value.File.ContentItemId, value.File.Name,
                        value.Parent.RoomId, value.Parent.DocumentId, value.File.Ordinal,
                        value.File.VersionNumber)).ToArray();
                var summarizeChoice = pendingFileSummary || message.Contains("summar", StringComparison.OrdinalIgnoreCase);
                var locationChoice = message.Contains("where", StringComparison.OrdinalIgnoreCase) ||
                                     message.Contains("locat", StringComparison.OrdinalIgnoreCase);
                var choices = authorizedMatches.Take(20).Select((value, index) => new AssistantChoice(
                    $"{value.File.Name} · {value.Parent.Name} · file {value.File.Ordinal + 1} · version {value.File.VersionNumber}",
                    summarizeChoice ? $"Summarize selected file {value.File.Name}" :
                    locationChoice ? $"Show selected file location for {value.File.Name}" :
                    $"Tell me about selected file {value.File.Name}", refs[index])).ToArray();
                return VerifiedChoiceAnswer(
                    "I found multiple accessible files with that name. Select the exact file:",
                    "DocumentFile", refs, choices,
                    "Verified current document file manifest");
            }
            if (authorizedMatches.Count == 1)
            {
                var target = authorizedMatches[0];
                var summarize = plan.Is("SummarizeFile") || plan.NeedsContentAnalysis || pendingFileSummary ||
                                message.Contains("summar", StringComparison.OrdinalIgnoreCase);
                var location = await ResolveDocumentLocationAsync(
                    tenantId, target.Parent, accessibleRooms, repository, cancellationToken);
                return summarize
                    ? await SummarizeFileAsync(message, target.File, target.Parent, tenantId, documents,
                        pageRenderer, configuration, assistantModel, cancellationToken)
                    : AnswerFile(target.File, target.Parent, false, location);
            }
            if (requestedFileName is not null)
            {
                var stem = Path.GetFileNameWithoutExtension(requestedFileName);
                var prefix = stem[..Math.Min(stem.Length, 2)];
                if (prefix.Length >= 1)
                {
                    var suggested = await documentRepository.SuggestContentItemsAsync(
                        tenantId, accessibleRooms.Select(value => value.RoomId).ToArray(),
                        prefix, 100, cancellationToken);
                    var readableIds = await documentAccess.FilterReadableAsync(
                        tenantId, suggested.Select(value => value.File.DocumentId).Distinct().ToArray(),
                        principal, cancellationToken);
                    var close = suggested.Where(value => readableIds.Contains(value.File.DocumentId) &&
                            EditDistance(requestedFileName, value.File.Name) <= 2)
                        .Take(20).ToArray();
                    if (close.Length > 0)
                    {
                        var refs = close.Select(value => new AssistantReference("File", value.File.ContentItemId,
                            value.File.Name, value.RoomId, value.File.DocumentId, value.File.Ordinal,
                            value.File.VersionNumber)).ToArray();
                        var summarizeChoice = pendingFileSummary || message.Contains("summar", StringComparison.OrdinalIgnoreCase);
                        var locationChoice = message.Contains("where", StringComparison.OrdinalIgnoreCase) ||
                                             message.Contains("locat", StringComparison.OrdinalIgnoreCase);
                        var choices = close.Select((value, index) => new AssistantChoice(
                            $"{value.File.Name} · {value.DocumentName} · file {value.File.Ordinal + 1} · version {value.File.VersionNumber}",
                            summarizeChoice ? $"Summarize selected file {value.File.Name}" :
                            locationChoice ? $"Show selected file location for {value.File.Name}" :
                            $"Tell me about selected file {value.File.Name}", refs[index])).ToArray();
                        return VerifiedChoiceAnswer(
                            $"I could not find an exact accessible file named {requestedFileName}. Did you mean one of these?",
                            "DocumentFile", refs, choices, "Authorized file-name search", "Document access policy");
                    }
                }
            }
            return VerifiedAnswer("I could not find an accessible file with that name.",
                "DocumentFile", [], "Document access policy", "Current document file manifest");
        }

        var folders = new List<FolderCandidate>();
        foreach (var room in accessibleRooms)
        {
            var options = await repository.ListFolderOptionsAsync(tenantId, room.RoomId, cancellationToken);
            folders.AddRange(options.Select(value =>
                new FolderCandidate(value.FolderId, room.RoomId, room.Name, value.Path)));
        }
        var entityQuery = string.IsNullOrWhiteSpace(plan.EntityName) ? message : plan.EntityName;
        var folderMatches = ResolveFolders(entityQuery, folderReference, folders);
        asksAboutFolder = asksAboutFolder || folderMatches.Count > 0;

        if (asksAboutFolder)
        {
            if (folderMatches.Count == 0)
                return VerifiedAnswer("I could not find a folder matching that name in the Contentverse rooms you can access.",
                    "Repository", [], "Authorized folder catalog");
            if (folderMatches.Count > 1)
            {
                var choices = string.Join("\n", folderMatches.Take(10).Select(value => $"- {value.RoomName} / {value.Path}"));
                return VerifiedAnswer($"I found more than one accessible folder with that name. Which one do you mean?\n{choices}",
                    "Repository", folderMatches.Take(10).Select(value =>
                        new AssistantReference("Folder", value.FolderId, value.Name, value.RoomId)).ToArray(),
                    "Authorized folder catalog");
            }
            return await AnswerFolderAsync(folderMatches[0], tenantId, repository, documentAccess, principal, cancellationToken);
        }

        if (!asksAboutReferencedDocument && !asksAboutNamedDocument) return null;

        DocumentListItem? targetDocument = null;
        if (asksAboutReferencedDocument)
        {
            if (documentReferences.Length > 1)
            {
                var explicitlyNamed = documentReferences.Where(value => ContainsName(message, value.Name)).ToArray();
                if (explicitlyNamed.Length == 1) documentReferences = explicitlyNamed;
            }
            if (documentReferences.Length == 1)
            {
                var reference = documentReferences[0];
                targetDocument = await FindAuthorizedDocumentAsync(
                    tenantId, reference.Id, accessibleRooms, documentRepository, documentAccess, principal, cancellationToken);
            }
        }
        if (targetDocument is null && asksAboutNamedDocument)
        {
            var search = !string.IsNullOrWhiteSpace(plan.EntityName)
                ? plan.EntityName
                : ExtractDocumentSearch(message);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var page = await documentRepository.ListAsync(tenantId, null,
                    accessibleRooms.Select(value => value.RoomId).ToArray(), search, 0, 50, cancellationToken);
                var readableIds = await documentAccess.FilterReadableAsync(
                    tenantId, page.Items.Select(value => value.DocumentId).ToArray(), principal, cancellationToken);
                var readable = page.Items.Where(value => readableIds.Contains(value.DocumentId)).ToArray();
                var exact = readable.Where(value => value.Name.Equals(search, StringComparison.OrdinalIgnoreCase)).ToArray();
                var candidates = exact.Length > 0 ? exact : readable;
                if (candidates.Length == 0)
                {
                    var stem = Path.GetFileNameWithoutExtension(search);
                    var prefix = stem[..Math.Min(stem.Length, 2)];
                    if (prefix.Length > 0)
                    {
                        var fuzzyPage = await documentRepository.ListAsync(tenantId, null,
                            accessibleRooms.Select(value => value.RoomId).ToArray(), prefix, 0, 100, cancellationToken);
                        var fuzzyReadableIds = await documentAccess.FilterReadableAsync(
                            tenantId, fuzzyPage.Items.Select(value => value.DocumentId).ToArray(), principal,
                            cancellationToken);
                        candidates = fuzzyPage.Items.Where(value => fuzzyReadableIds.Contains(value.DocumentId) &&
                                EditDistance(search, value.Name) <= 2)
                            .Take(20).ToArray();
                    }
                }
                if (candidates.Length == 1) targetDocument = candidates[0];
                else if (candidates.Length > 1)
                    return VerifiedAnswer(
                        "I found multiple accessible documents matching that name:\n" +
                        string.Join("\n", candidates.Take(10).Select(value => $"- {value.Name}")),
                        "Repository", candidates.Take(10).Select(value =>
                            new AssistantReference("Document", value.DocumentId, value.Name, value.RoomId, value.FolderId)).ToArray(),
                        "Authorized document search");
            }
        }
        return targetDocument is null
            ? null
            : await AnswerDocumentAsync(targetDocument, tenantId, user, documents, cancellationToken);
    }

    private static async ValueTask<IReadOnlyList<AccessibleRoom>> ListAccessibleRoomsAsync(
        string tenantId,
        ApplicationUser user,
        IRoomRepository roomRepository,
        ISaasAdministrationRepository roomAccess,
        DeploymentProfile deployment,
        CancellationToken cancellationToken)
    {
        var rooms = await roomRepository.ListAsync(tenantId, cancellationToken);
        var result = new List<AccessibleRoom>();
        foreach (var room in rooms.Where(value => value.Status == RoomStatus.Active))
            if (deployment.AdministrationExperience != "Saas" ||
                user.CanonicalUserId is Guid userId &&
                await roomAccess.CanAccessRoomAsync(tenantId, userId, room.RoomId, cancellationToken))
                result.Add(new AccessibleRoom(room.RoomId, room.DisplayName));
        return result;
    }

    private static IReadOnlyList<FolderCandidate> ResolveFolders(
        string message, AssistantReference? reference, IReadOnlyList<FolderCandidate> folders)
    {
        if (reference is not null && ContainsReferencePronoun(message))
            return folders.Where(value => value.FolderId == reference.Id).ToArray();
        var matches = folders.Where(value => ContainsName(message, value.Path) || ContainsName(message, value.Name))
            .OrderByDescending(value => value.Path.Length).ToArray();
        if (matches.Length == 0) return [];
        var longest = matches[0].Name.Length;
        return matches.Where(value => value.Name.Length == longest).ToArray();
    }

    private static async ValueTask<object> AnswerFolderAsync(
        FolderCandidate folder,
        string tenantId,
        IRepositoryWorkspaceRepository repository,
        IDocumentAccessPolicy documentAccess,
        DocumentAccessPrincipal principal,
        CancellationToken cancellationToken)
    {
        var first = await repository.ListAsync(
            tenantId, folder.RoomId, folder.FolderId, null, false, 0, 100, cancellationToken);
        var allDocuments = new List<DocumentListItem>(first.Documents);
        for (var skip = first.Documents.Count; skip < first.TotalDocuments; skip += 100)
        {
            var next = await repository.ListAsync(
                tenantId, folder.RoomId, folder.FolderId, null, false, skip, 100, cancellationToken);
            if (next.Documents.Count == 0) break;
            allDocuments.AddRange(next.Documents);
        }
        var readableIds = await documentAccess.FilterReadableAsync(
            tenantId, allDocuments.Select(value => value.DocumentId).ToArray(), principal, cancellationToken);
        var visibleDocuments = allDocuments.Where(value => readableIds.Contains(value.DocumentId)).ToArray();
        var childFolders = first.Folders.ToArray();
        var summary = $"{folder.Name} contains {visibleDocuments.Length} accessible document{Plural(visibleDocuments.Length)}" +
                      $" and {childFolders.Length} child folder{Plural(childFolders.Length)}.";
        var details = new List<string>();
        if (visibleDocuments.Length > 0)
            details.Add("Documents:\n" + string.Join("\n", visibleDocuments.Take(20).Select(value =>
                $"- {value.Name} ({value.DocumentTypeName ?? value.ContentType}, {value.Status})")));
        if (childFolders.Length > 0)
            details.Add("Folders:\n" + string.Join("\n", childFolders.Take(20).Select(value => $"- {value.Name}")));
        if (visibleDocuments.Length > 20 || childFolders.Length > 20)
            details.Add("Only the first 20 items in each category are shown.");
        var references = visibleDocuments.Select(value =>
                new AssistantReference("Document", value.DocumentId, value.Name, value.RoomId, value.FolderId))
            .Concat(childFolders.Select(value =>
                new AssistantReference("Folder", value.FolderId, value.Name, value.RoomId, value.ParentFolderId)))
            .Prepend(new AssistantReference("Folder", folder.FolderId, folder.Name, folder.RoomId))
            .Take(100).ToArray();
        return VerifiedAnswer(string.Join("\n\n", new[] { summary }.Concat(details)), "FolderContents", references,
            $"Live folder contents: {folder.RoomName} / {folder.Path}", "Document access policy");
    }

    private static async ValueTask<DocumentListItem?> FindAuthorizedDocumentAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<AccessibleRoom> accessibleRooms,
        IDocumentRepository repository,
        IDocumentAccessPolicy access,
        DocumentAccessPrincipal principal,
        CancellationToken cancellationToken)
    {
        var document = await repository.FindByIdAsync(tenantId, documentId, cancellationToken);
        if (document?.RoomId is not Guid roomId || accessibleRooms.All(value => value.RoomId != roomId) ||
            !await access.CanReadAsync(tenantId, documentId, principal, cancellationToken)) return null;
        return new DocumentListItem(document.DocumentId, document.RoomId, document.Name, document.ContentType,
            document.SizeBytes, document.Status, document.RowVersion, document.CurrentVersionId, null, null, null,
            document.CreatedAt, document.CreatedAt, document.FolderId, document.DocumentTypeId,
            document.DocumentTypeCode, document.DocumentTypeName);
    }

    private static async ValueTask<object> AnswerDocumentAsync(
        DocumentListItem document,
        string tenantId,
        ApplicationUser user,
        IDocumentContentService documents,
        CancellationToken cancellationToken)
    {
        var manifest = await documents.GetManifestAsync(tenantId, document.DocumentId, document.CurrentVersionId, cancellationToken);
        if (manifest is null)
            return VerifiedAnswer("That document is no longer available.", "Document", [], "Document repository");
        var items = new List<DocumentContentItemRecord>();
        DocumentContentCursor? cursor = null;
        do
        {
            var page = await documents.ListContentItemsAsync(
                tenantId, document.DocumentId, manifest.Version.VersionId, null, cursor, 100, cancellationToken);
            items.AddRange(page.Items);
            cursor = page.NextCursor;
        } while (cursor is not null && items.Count < 1000);
        var metadata = manifest.Classification?.Metadata
            .Where(value => !value.IsSensitive || user.CanManageDocuments())
            .Where(value => !string.IsNullOrWhiteSpace(value.ValueJson))
            .Select(value => $"- {value.Label}: {DisplayJsonValue(value.ValueJson!)}")
            .ToArray() ?? [];
        var lines = new List<string>
        {
            $"{manifest.Document.Name} is a Contentverse document of type {manifest.Document.DocumentTypeName ?? manifest.Document.ContentType}.",
            $"Status: {manifest.Document.Status}. Version {manifest.Version.VersionNumber}, revision {manifest.Version.RevisionNumber}."
        };
        if (metadata.Length > 0) lines.Add("Index fields:\n" + string.Join("\n", metadata));
        lines.Add(items.Count == 0
            ? "It currently has no accessible files."
            : $"It contains {items.Count} file{Plural(items.Count)}:\n" +
              string.Join("\n", items.Take(30).Select(value => $"- {value.Name} ({value.MediaType})")));
        if (items.Count > 1) lines.Add("Tell me which file you want summarized.");
        var fileReferences = items.Select(value =>
                new AssistantReference("File", value.ContentItemId, value.Name, document.RoomId,
                    document.DocumentId, value.Ordinal, value.VersionNumber))
            .ToArray();
        var references = fileReferences
            .Prepend(new AssistantReference("Document", document.DocumentId, document.Name, document.RoomId, document.FolderId))
            .Take(100).ToArray();
        if (items.Count > 1)
        {
            var choices = items.Zip(fileReferences).Take(30).Select(value => new AssistantChoice(
                $"{value.First.Name} · file {value.First.Ordinal + 1} · version {value.First.VersionNumber}",
                $"Summarize selected file {value.First.Name}", value.Second)).ToArray();
            return VerifiedChoiceAnswer(string.Join("\n\n", lines), "Document", references, choices,
                "Live document metadata", "Current document file manifest", "Document access policy");
        }
        return VerifiedAnswer(string.Join("\n\n", lines), "Document", references,
            "Live document metadata", "Current document file manifest", "Document access policy");
    }

    private static object AnswerFile(
        DocumentContentItemRecord file,
        DocumentListItem parent,
        bool summarize,
        string? location = null)
    {
        var lines = new List<string>
        {
            $"{file.Name} is a file inside {parent.Name}.",
            $"Type: {file.MediaType}. Size: {FormatBytes(file.SizeBytes)}. File version: {file.VersionNumber}. Status: {file.Status}."
        };
        if (!string.IsNullOrWhiteSpace(location)) lines.Insert(1, $"Location: {location} / {file.Name}.");
        if (summarize)
            lines.Add("A grounded summary requires text extracted specifically from this file. The file is resolved and permission-checked; file-level text preparation must be run before I can summarize it without mixing content from the other files.");
        return VerifiedAnswer(string.Join("\n\n", lines), "DocumentFile",
            [
                new AssistantReference("File", file.ContentItemId, file.Name, parent.RoomId, parent.DocumentId,
                    file.Ordinal, file.VersionNumber),
                new AssistantReference("Document", parent.DocumentId, parent.Name, parent.RoomId, parent.FolderId)
            ], "Live file metadata", "Parent document manifest", "Document access policy");
    }

    private static async ValueTask<string> ResolveDocumentLocationAsync(
        string tenantId,
        DocumentListItem document,
        IReadOnlyList<AccessibleRoom> accessibleRooms,
        IRepositoryWorkspaceRepository repository,
        CancellationToken cancellationToken)
    {
        if (document.RoomId is not Guid roomId) return document.Name;
        var roomName = accessibleRooms.FirstOrDefault(value => value.RoomId == roomId)?.Name ?? "Contentverse";
        if (document.FolderId is not Guid folderId) return $"{roomName} / {document.Name}";
        var folders = await repository.ListFolderOptionsAsync(tenantId, roomId, cancellationToken);
        var path = folders.FirstOrDefault(value => value.FolderId == folderId)?.Path;
        return string.IsNullOrWhiteSpace(path)
            ? $"{roomName} / {document.Name}"
            : $"{roomName} / {path} / {document.Name}";
    }

    private static async ValueTask<object> SummarizeFileAsync(
        string message,
        DocumentContentItemRecord file,
        DocumentListItem parent,
        string tenantId,
        IDocumentContentService documents,
        IDocumentAiPageRenderer pageRenderer,
        IConfiguration configuration,
        IAssistantModelProvider assistantModel,
        CancellationToken cancellationToken)
    {
        if (!assistantModel.IsEnabled)
            return VerifiedAnswer("Private AI is disabled, so I cannot summarize this file.",
                "DocumentFile", FileReferences(file, parent), "Document access policy");
        var artifact = await documents.FindArtifactAsync(tenantId, parent.DocumentId, file.ArtifactId, cancellationToken);
        if (artifact is null)
            return VerifiedAnswer("The current file content is unavailable.", "DocumentFile",
                FileReferences(file, parent), "Current document file manifest");
        var maximumSourceBytes = Math.Clamp(
            configuration.GetValue<long?>("AssistantAI:MaximumSourceBytes") ?? 64L * 1024 * 1024,
            1L * 1024 * 1024, 256L * 1024 * 1024);
        if (artifact.PlaintextSizeBytes > maximumSourceBytes)
            return VerifiedAnswer(
                $"{file.Name} is larger than the configured private-AI analysis limit. Choose a smaller file or use indexed text search.",
                "DocumentFile", FileReferences(file, parent), "Current file manifest", "Document access policy");
        await using var content = new MemoryStream(checked((int)artifact.PlaintextSizeBytes));
        try
        {
            await using var bounded = new BoundedWriteStream(content, maximumSourceBytes, leaveOpen: true);
            await documents.CopyArtifactToAsync(artifact, bounded, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return VerifiedAnswer(
                $"{file.Name} could not be read within the configured private-AI analysis limit.",
                "DocumentFile", FileReferences(file, parent), "Current file integrity metadata", "Document access policy");
        }
        content.Position = 0;
        var maximumPages = Math.Clamp(configuration.GetValue<int?>("CaptureAI:MaximumPagesPerRequest") ?? 3, 1, 20);
        var requestedPages = ExtractRequestedPages(message);
        if (requestedPages is { Count: > 0 } && requestedPages.Count > maximumPages)
            return VerifiedAnswer(
                $"That request selects {requestedPages.Count} pages, but one request can analyze at most {maximumPages}. Choose a smaller range.",
                "DocumentFile", FileReferences(file, parent), "Document access policy");
        IReadOnlyList<DocumentAiRenderedPage> pages;
        try
        {
            pages = file.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)
                ? requestedPages is { Count: > 0 }
                    ? pageRenderer.RenderPdfPages(content, requestedPages)
                    : pageRenderer.RenderPdf(content, maximumPages)
                : IsSupportedImage(file.MediaType)
                    ? [new DocumentAiRenderedPage(1, content.ToArray(), file.MediaType)]
                    : [];
        }
        catch (DocumentAiPageLimitException exception)
        {
            return VerifiedAnswer(
                $"{file.Name} has {exception.PageCount} pages. To protect server capacity, one request can analyze at most {exception.MaximumPages} pages. Tell me a page range, such as “summarize pages 1–3 of {file.Name}.”",
                "DocumentFile", FileReferences(file, parent), "Verified file page count", "Document access policy");
        }
        catch (DocumentAiPageSelectionException exception)
        {
            return VerifiedAnswer(
                $"{file.Name} has {exception.PageCount} pages. Choose pages between 1 and {exception.PageCount}.",
                "DocumentFile", FileReferences(file, parent), "Verified file page count", "Document access policy");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return VerifiedAnswer(
                $"I could not render the selected page from {file.Name} for AI analysis. The file was found and permission-checked, but its page image could not be prepared.",
                "DocumentFile", FileReferences(file, parent), "Current file bytes", "Document access policy");
        }
        if (pages.Count == 0)
            return VerifiedAnswer(
                $"{file.Name} is resolved and permission-checked, but direct AI extraction is not available for {file.MediaType} files yet.",
                "DocumentFile", FileReferences(file, parent), "Live file metadata", "Document access policy");
        var summary = await assistantModel.AnalyzeFileAsync(file.Name, pages, cancellationToken);
        return VerifiedAnswer(summary, "DocumentFile", FileReferences(file, parent),
            $"AI analysis of {file.Name}", "Current file bytes", "Document access policy");
    }

    private static AssistantReference[] FileReferences(DocumentContentItemRecord file, DocumentListItem parent) =>
    [
        new AssistantReference("File", file.ContentItemId, file.Name, parent.RoomId, parent.DocumentId,
            file.Ordinal, file.VersionNumber),
        new AssistantReference("Document", parent.DocumentId, parent.Name, parent.RoomId, parent.FolderId)
    ];

    private static DocumentListItem ParentFromSearch(DocumentContentSearchResult result) => new(
        result.File.DocumentId, result.RoomId, result.DocumentName, "application/vnd.contentverse.compound-document+json",
        0, result.DocumentStatus, 0, result.File.DocumentVersionId, null, null, null,
        result.File.CreatedAt, result.File.UpdatedAt, result.FolderId, null, null, result.DocumentTypeName);

    private static bool IsSupportedImage(string mediaType) =>
        mediaType.Equals("image/png", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("image/webp", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<int>? ExtractRequestedPages(string message)
    {
        if (Regex.IsMatch(message, @"\bfirst\s+page\b", RegexOptions.IgnoreCase)) return [1];
        if (Regex.IsMatch(message, @"\blast\s+page\b", RegexOptions.IgnoreCase)) return null;
        var range = Regex.Match(message,
            @"\bpages?\s+(?<start>\d+)\s*(?:-|–|—|to|through)\s*(?<end>\d+)\b",
            RegexOptions.IgnoreCase);
        if (range.Success && int.TryParse(range.Groups["start"].Value, out var start) &&
            int.TryParse(range.Groups["end"].Value, out var end) && start > 0 && end >= start && end - start <= 99)
            return Enumerable.Range(start, end - start + 1).ToArray();
        var single = Regex.Match(message, @"\bpage\s+(?<page>\d+)\b", RegexOptions.IgnoreCase);
        return single.Success && int.TryParse(single.Groups["page"].Value, out var page) && page > 0
            ? [page]
            : null;
    }

    internal static int? ExtractRequestedFileOrdinal(string message, AssistantContextRequest context)
    {
        var explicitFile = Regex.Match(message,
            @"\b(?:(?<ordinal>\d+)(?:st|nd|rd|th)\s+file|file\s+(?<number>\d+))\b",
            RegexOptions.IgnoreCase);
        if (explicitFile.Success)
        {
            var value = explicitFile.Groups["ordinal"].Success
                ? explicitFile.Groups["ordinal"].Value
                : explicitFile.Groups["number"].Value;
            return int.TryParse(value, out var ordinal) && ordinal > 0 ? ordinal : null;
        }

        if (context.DocumentId is null ||
            !message.Contains("document", StringComparison.OrdinalIgnoreCase)) return null;
        var documentPage = Regex.Match(message,
            @"\b(?:(?<ordinal>\d+)(?:st|nd|rd|th)\s+page|page\s+(?<number>\d+))\s+of\s+(?:the\s+)?(?:current\s+)?document\b",
            RegexOptions.IgnoreCase);
        if (!documentPage.Success) return null;
        var pageValue = documentPage.Groups["ordinal"].Success
            ? documentPage.Groups["ordinal"].Value
            : documentPage.Groups["number"].Value;
        return int.TryParse(pageValue, out var pageOrdinal) && pageOrdinal > 0 ? pageOrdinal : null;
    }

    private static DocumentAccessPrincipal AccessPrincipal(ApplicationUser user) => new(
        user.UserId, user.CanonicalUserId, user.Roles,
        user.AccessProfiles.Select(value => value.AccessProfileId).ToArray(),
        user.ExternalGroups, user.CanAdministerTenant(), user.CanManageLicensing(),
        user.CanViewDocuments(), user.CanManageDocuments());

    private static bool ContainsReferencePronoun(string message) =>
        new[] { "this", "that", "it", "inside", "the document", "the folder", "which file" }
            .Any(value => message.Contains(value, StringComparison.OrdinalIgnoreCase));

    internal static AssistantIntentPlan BuildFallbackPlan(
        string message, AssistantContextRequest context, IReadOnlyList<AssistantReference> references,
        AssistantReference? selectedReference)
    {
        var selectedIndex = selectedReference is null
            ? (int?)null
            : references.Select((value, index) => (value, index))
                .Where(value => value.value.Id == selectedReference.Id &&
                                value.value.Kind.Equals(selectedReference.Kind, StringComparison.OrdinalIgnoreCase))
                .Select(value => (int?)value.index).FirstOrDefault();
        if (IsMutationIntent(message)) return new("Mutation", "Auto", null, selectedIndex, false, 0.8);
        var inside = Regex.Match(message,
            @"(?:inside|in|contains?|contents?\s+of)\s+(?:the\s+)?(?<name>[\p{L}\p{N}_()\- .]+?)(?:\s+folder|\s+room)?[?.!]*$",
            RegexOptions.IgnoreCase);
        if (inside.Success)
            return new("ListContents", "Auto", inside.Groups["name"].Value.Trim(), null, false, 0.7);
        if (IsTaskIntent(message, context)) return new("TaskQuery", "Task", null, null, false, 0.8);
        if (IsWorkflowIntent(message) || context.Scope is "WorkflowDesigner")
            return new("WorkflowQuery", "Workflow", null, selectedIndex, false, 0.75);

        var lower = message.ToLowerInvariant();
        var asksForSummary = lower.Contains("summar") || lower.Contains("analy") || lower.Contains("what is in this file");
        var explicitFile = lower.Contains("file") || lower.Contains("that pdf");
        var explicitDocument = lower.Contains("document");
        var targetKind = explicitFile ? "File" : explicitDocument ? "Document" : "Auto";
        var matchingReference = selectedIndex ?? references.Select((value, index) => (value, index))
            .Where(value => targetKind == "Auto" || value.value.Kind.Equals(targetKind, StringComparison.OrdinalIgnoreCase))
            .Select(value => (int?)value.index).FirstOrDefault();
        if ((lower.Contains("that ") || lower.Contains("this ") || lower.Trim() is "it" or "this" or "that") &&
            matchingReference is not null)
            return new(asksForSummary && targetKind == "File" ? "SummarizeFile" :
                    targetKind == "File" ? "FileDetails" : "DocumentDetails",
                targetKind, null, matchingReference, asksForSummary, 0.7,
                Domain: targetKind is "File" or "Document" ? "Document" : "Repository",
                UsesConversationContext: true);

        var fileName = ExtractFileName(message);
        if (!string.IsNullOrWhiteSpace(fileName))
            return new(asksForSummary ? "SummarizeFile" : lower.Contains("where") ? "LocateEntity" : "FileDetails",
                "File", fileName, null, asksForSummary, 0.65);
        return new("Unknown", "Auto", null, selectedIndex, false, 0.25);
    }

    internal static bool ContainsName(string message, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var index = message.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var before = index == 0 || !char.IsLetterOrDigit(message[index - 1]);
            var end = index + name.Length;
            var after = end == message.Length || !char.IsLetterOrDigit(message[end]);
            if (before && after) return true;
            index = message.IndexOf(name, index + 1, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static string? ExtractDocumentSearch(string message)
    {
        var quoted = Regex.Match(message, "[\\\"'](?<name>[^\\\"']+)[\\\"']");
        if (quoted.Success) return quoted.Groups["name"].Value.Trim();
        var fileName = Regex.Match(message,
            @"(?<name>[\p{L}\p{N}_()\-]+(?:\s+[\p{L}\p{N}_()\-]+)*\.[A-Za-z0-9]{1,10})",
            RegexOptions.IgnoreCase);
        if (fileName.Success)
        {
            var value = Regex.Replace(fileName.Groups["name"].Value,
                @"^(?:what(?:\s+is)?|describe|summari[sz]e|tell\s+me\s+about)\s+", "",
                RegexOptions.IgnoreCase).Trim();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        var match = Regex.Match(message,
            @"(?:what\s+is|describe|tell\s+me\s+about|summarize)\s+(?:this\s+|that\s+|the\s+)?(?:document\s+)?(?<name>.+?)(?:\s+document)?[?.!]*$",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        var name = match.Groups["name"].Value.Trim();
        return name.Equals("this", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("that", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    internal static string? ExtractFileName(string message)
    {
        var directed = Regex.Match(message,
            @"(?:where\s+(?:is|can\s+i\s+find)|what(?:\s+is|'s)(?:\s+in)?|tell\s+me\s+about(?:\s+this\s+file)?|summari[sz]e(?:\s+this\s+file)?|find|locate)\s*[-:]?\s*(?<name>[\p{L}\p{N}_()\-]+(?:\s+[\p{L}\p{N}_()\-]+)*\.[A-Za-z0-9]{1,10})",
            RegexOptions.IgnoreCase);
        if (directed.Success) return directed.Groups["name"].Value.Trim();
        var matches = Regex.Matches(message,
            @"(?<name>[\p{L}\p{N}_()\-]+(?:\s+[\p{L}\p{N}_()\-]+)*\.[A-Za-z0-9]{1,10})",
            RegexOptions.IgnoreCase);
        if (matches.Count == 0) return null;
        var value = matches[0].Groups["name"].Value.Trim();
        value = Regex.Replace(value,
            @"^(?:where(?:\s+is)?|what(?:\s+is)?|describe|summari[sz]e|tell\s+me\s+about|this\s+file|that\s+file)\s+",
            "", RegexOptions.IgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string DisplayJsonValue(string json)
    {
        try
        {
            using var value = JsonDocument.Parse(json);
            return value.RootElement.ValueKind == JsonValueKind.String
                ? value.RootElement.GetString() ?? ""
                : value.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string Plural(int count) => count == 1 ? "" : "s";

    internal static int EditDistance(string left, string right)
    {
        left = left.Trim().ToLowerInvariant();
        right = right.Trim().ToLowerInvariant();
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];
        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
                current[column] = Math.Min(
                    Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    private static object TaskEvidence(IReadOnlyList<WorkflowWorkItem> tasks)
    {
        var now = DateTimeOffset.UtcNow;
        var open = tasks.Where(value => value.Status == WorkflowWorkItemStatus.Open).ToArray();
        return new
        {
            generatedAt = now,
            totals = new
            {
                allTasks = tasks.Count,
                openTasks = open.Length,
                openDocuments = open.Select(value => value.DocumentId).Distinct().Count(),
                documentsArrivedToday = open.Where(value => value.CreatedAt.Date == now.Date).Select(value => value.DocumentId).Distinct().Count(),
                unopenedDocuments = open.Where(value => value.QueueState == WorkflowTaskQueueState.New).Select(value => value.DocumentId).Distinct().Count(),
                reviewDocuments = open.Where(value => value.QueueState == WorkflowTaskQueueState.Review).Select(value => value.DocumentId).Distinct().Count(),
                signatureDocuments = open.Where(value => value.SignatureRequired && !value.SignatureSatisfied).Select(value => value.DocumentId).Distinct().Count(),
                overdueDocuments = open.Where(value => value.DueAt < now).Select(value => value.DocumentId).Distinct().Count()
            },
            tasks = tasks.OrderBy(value => value.DueAt ?? DateTimeOffset.MaxValue).Take(40).Select(value => new
            {
                value.DocumentName, value.NodeName, nodeType = value.NodeType.ToString(), value.WorkflowName,
                value.WorkflowVersionNumber, status = value.Status.ToString(), queueState = value.QueueState.ToString(),
                value.AssignedRole, value.DueAt, value.CreatedAt,
                signaturePending = value.SignatureRequired && !value.SignatureSatisfied,
                overdue = value.Status == WorkflowWorkItemStatus.Open && value.DueAt < now
            })
        };
    }

    private static object WorkflowDefinitionEvidence(WorkflowDefinition definition)
    {
        var nodeNames = definition.Graph.Nodes.ToDictionary(value => value.NodeId, value => value.Name);
        return new
        {
            definition.WorkflowId,
            definition.WorkflowCode,
            definition.Name,
            definition.Description,
            lifecycleStatus = definition.LifecycleStatus.ToString(),
            versionStatus = definition.VersionStatus.ToString(),
            definition.VersionNumber,
            roomScope = definition.RoomScope.ToString(),
            steps = definition.Graph.Nodes.Select(value => new
            {
                value.NodeId,
                value.NodeKey,
                value.Name,
                type = value.NodeType.ToString(),
                value.Configuration
            }),
            transitions = definition.Graph.Edges.Select(value => new
            {
                from = nodeNames.GetValueOrDefault(value.SourceNodeId, value.SourceNodeId.ToString()),
                to = nodeNames.GetValueOrDefault(value.TargetNodeId, value.TargetNodeId.ToString()),
                value.Label,
                value.Condition
            })
        };
    }

    private static WorkflowSummary? ResolveWorkflow(
        string message, AssistantContextRequest context, IReadOnlyList<WorkflowSummary> catalog,
        AssistantReference? selectedReference)
    {
        if (selectedReference?.Kind.Equals("Workflow", StringComparison.OrdinalIgnoreCase) == true)
        {
            var selectedByMemory = catalog.FirstOrDefault(value => value.WorkflowId == selectedReference.Id);
            if (selectedByMemory is not null) return selectedByMemory;
        }
        var named = catalog
            .Where(value => message.Contains(value.Name, StringComparison.OrdinalIgnoreCase) ||
                            message.Contains(value.WorkflowCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(value => Math.Max(value.Name.Length, value.WorkflowCode.Length))
            .FirstOrDefault();
        if (named is not null) return named;
        var selected = context.Entities?.FirstOrDefault(value =>
            value.Selected && value.Kind.Equals("Workflow", StringComparison.OrdinalIgnoreCase));
        return selected is not null && Guid.TryParse(selected.Id, out var selectedId)
            ? catalog.FirstOrDefault(value => value.WorkflowId == selectedId)
            : null;
    }

    private static bool ShouldHandleWorkflow(string message, AssistantContextRequest context) =>
        !IsTaskIntent(message, context) && (context.Scope is "WorkflowDesigner" or "WorkflowDefinition" ||
        context.Entities?.Any(value => value.Kind.Equals("Workflow", StringComparison.OrdinalIgnoreCase) &&
                                       (value.Selected || message.Contains(value.Name, StringComparison.OrdinalIgnoreCase))) == true ||
        context.DocumentId is null && message.Contains("workflow", StringComparison.OrdinalIgnoreCase));

    private static object ActionNotEnabled(string scope) => new
    {
        message = "I recognized this as an action request. Action execution is not enabled in this assistant release, so no Contentverse data was changed. The next governed action layer will resolve the target, validate permissions and signatures, show a preview, and require confirmation before execution.",
        kind = "ActionNotEnabled",
        contextScope = scope,
        sources = Array.Empty<string>()
    };

    private static async ValueTask<string> SummarizeWorkflowAsync(
        string question, string documentName, WorkflowInstanceDetails? workflow,
        IReadOnlyList<AuditEventRecord> activity, IAssistantModelProvider assistantModel,
        CancellationToken cancellationToken)
    {
        if (workflow is null && activity.Count == 0) return "No workflow or document activity has been recorded for this document.";
        var evidence = new
        {
            documentName,
            workflow = workflow is null ? null : new
            {
                workflow.Instance.WorkflowName,
                workflow.Instance.Status,
                workflow.Instance.CurrentNodeName,
                workflow.Instance.FinalOutcome,
                workflow.Instance.StartedAt,
                workflow.Instance.UpdatedAt,
                workItems = workflow.WorkItems.Select(value => new
                {
                    value.NodeName, value.Status, value.QueueState, value.AssignedUserId, value.AssignedRole,
                    value.DueAt, value.CompletedAt, value.Outcome, value.Comment, value.SignatureRequired,
                    value.SignatureSatisfied, value.IterationNumber
                }),
                transitions = workflow.Transitions.Select(value => new
                {
                    value.SourceNodeName, value.TargetNodeName, value.TransitionKind, value.Outcome,
                    value.ActorUserId, value.OccurredAt, value.IterationNumber
                }),
                slaActions = workflow.SlaActions?.Select(value => new
                {
                    value.NodeName, value.ActionType, value.Outcome, value.Reason, value.OccurredAt
                }),
                comments = workflow.Comments?.Select(value => new
                {
                    value.NodeName, value.CommentText, value.CreatedBy, value.CreatedAt
                })
            },
            audit = activity.OrderBy(value => value.OccurredAt).Select(value => new
            {
                value.Action, value.UserId, value.Succeeded, value.FailureReason, value.Metadata, value.OccurredAt
            })
        };
        if (!assistantModel.IsEnabled)
            return $"Workflow status: {workflow?.Instance.Status.ToString() ?? "not started"}. Current step: {workflow?.Instance.CurrentNodeName ?? "none"}. {activity.Count} audit events are recorded.";
        return await assistantModel.ComposeAsync(question,
            "Summarize structured workflow evidence. Include only relevant milestones, exceptions, current state, and requested facts. State briefly when requested facts are absent.",
            evidence, cancellationToken);
    }

    private static IReadOnlySet<string> ActorRoles(ApplicationUser user) =>
        user.Roles.Concat(user.AccessProfiles.SelectMany(value => new[] { value.ProfileCode, value.DisplayName }))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsTaskIntent(string message, AssistantContextRequest context) =>
        context.Route.StartsWith("/tasks", StringComparison.OrdinalIgnoreCase) ||
        new[] { "todo", "to-do", "my task", "open task", "tasks", "task queue", "assigned to me", "need signature", "needs signature" }
            .Any(value => message.Contains(value, StringComparison.OrdinalIgnoreCase));

    private static bool IsWorkflowIntent(string message) =>
        new[] { "workflow", "step", "escalat", "reject", "reassign", "timeline", "history", "task was due", "what happened" }
            .Any(value => message.Contains(value, StringComparison.OrdinalIgnoreCase));

    private static bool IsMutationIntent(string message) =>
        new[] { "send ", "advance", "complete", "approve", "reject", "reassign", "create workflow", "publish", "delete", "update" }
            .Any(value => message.Contains(value, StringComparison.OrdinalIgnoreCase));
}
