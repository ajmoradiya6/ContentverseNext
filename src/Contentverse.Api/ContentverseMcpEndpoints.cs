using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal sealed record ContentverseMcpTool(
    string Name, string Title, string Description, JsonElement InputSchema,
    bool RequiresDocumentAccess = false, bool RequiresTenantAdministration = false,
    bool MutatesState = false);

internal sealed record McpRequest(string Jsonrpc, JsonElement Id, string Method, JsonElement Params);

internal sealed record McpToolResult(object StructuredContent, bool IsError = false)
{
    public object ToProtocolResult()
    {
        var json = JsonSerializer.Serialize(StructuredContent);
        return new
        {
            content = new[] { new { type = "text", text = json } },
            structuredContent = StructuredContent,
            isError = IsError
        };
    }
}

internal static class ContentverseMcpCatalog
{
    private static JsonElement Schema(object properties, string[]? required = null) =>
        JsonSerializer.SerializeToElement(new { type = "object", properties, required = required ?? [] });

    internal static readonly ContentverseMcpTool[] All =
    [
        new("repository.search_entities", "Search Contentverse", "Search accessible folders, documents, and files by name.",
            Schema(new { query = new { type = "string", minLength = 1, maxLength = 200 }, take = new { type = "integer", minimum = 1, maximum = 50 } }, ["query"]), true),
        new("repository.query_documents", "Query documents", "Run a bounded permission-filtered document query and return matching records or an exact count.",
            Schema(new { nameContains = new { type = "string", maxLength = 200 }, status = new { type = "string", maxLength = 50 }, documentType = new { type = "string", maxLength = 100 }, modifiedFrom = new { type = "string", format = "date-time" }, modifiedTo = new { type = "string", format = "date-time" }, countOnly = new { type = "boolean" }, take = new { type = "integer", minimum = 1, maximum = 100 } }), true),
        new("repository.list_folder_contents", "List folder contents", "List child folders and permission-filtered documents in a folder.",
            Schema(new { roomId = new { type = "string", format = "uuid" }, folderId = new { type = new[] { "string", "null" }, format = "uuid" } }, ["roomId"]), true),
        new("repository.get_document", "Get document", "Get authorized document metadata, safe index fields, and its current file manifest.",
            Schema(new { documentId = new { type = "string", format = "uuid" } }, ["documentId"]), true),
        new("repository.list_document_files", "List document files", "List the ordered files in an authorized compound document.",
            Schema(new { documentId = new { type = "string", format = "uuid" } }, ["documentId"]), true),
        new("repository.list_document_versions", "List document versions", "List version and revision history for an authorized document.",
            Schema(new { documentId = new { type = "string", format = "uuid" }, take = new { type = "integer", minimum = 1, maximum = 100 } }, ["documentId"]), true),
        new("repository.get_document_audit", "Get document history", "Read permission-checked document audit and lifecycle events.",
            Schema(new { documentId = new { type = "string", format = "uuid" }, take = new { type = "integer", minimum = 1, maximum = 200 } }, ["documentId"]), true),
        new("workflows.get_document_runtime", "Get document workflow", "Read the workflow runtime, tasks, decisions, and current state for an authorized document.",
            Schema(new { documentId = new { type = "string", format = "uuid" } }, ["documentId"]), true),
        new("tasks.list_mine", "List my tasks", "List the signed-in user's live workflow task queue.",
            Schema(new { status = new { type = "string", @enum = new[] { "Open", "Completed", "Cancelled", "All" } }, workItemId = new { type = new[] { "string", "null" }, format = "uuid" } })),
        new("workflows.list_definitions", "List workflows", "List workflow definitions visible to tenant administrators.",
            Schema(new { query = new { type = "string", maxLength = 200 }, workflowId = new { type = new[] { "string", "null" }, format = "uuid" } }), RequiresTenantAdministration: true),
        new("workflows.get_definition", "Get workflow definition", "Get the complete definition of one workflow by its verified identifier.",
            Schema(new { workflowId = new { type = "string", format = "uuid" } }, ["workflowId"]), RequiresTenantAdministration: true),
        new("integrations.list_connections", "List integrations", "List configured integration connection health without exposing credentials or settings.",
            Schema(new { provider = new { type = "string", maxLength = 100 } }), RequiresTenantAdministration: true),
        new("integrations.quickbooks_invoice_summary", "Summarize QuickBooks invoices", "Return verified paid and pending QuickBooks invoice counts and totals for a bounded date range.",
            Schema(new { connectionId = new { type = new[] { "string", "null" }, format = "uuid" }, from = new { type = "string", format = "date" }, to = new { type = "string", format = "date" } }, ["from", "to"]), RequiresTenantAdministration: true),
        new("actions.preview", "Preview Contentverse action", "Validate and explain a requested action without changing Contentverse data.",
            Schema(new { action = new { type = "string", maxLength = 100 }, entityType = new { type = "string", maxLength = 50 }, entityId = new { type = "string", maxLength = 100 }, reason = new { type = "string", maxLength = 500 } }, ["action", "entityType", "entityId"]), MutatesState: true)
    ];

    internal static IReadOnlyList<ContentverseMcpTool> For(ApplicationUser user) => All.Where(tool =>
        (!tool.RequiresDocumentAccess || user.CanViewDocuments()) &&
        (!tool.RequiresTenantAdministration || user.CanAdministerTenant())).ToArray();
}

internal sealed class ContentverseMcpToolService(
    ITenantContextAccessor tenant,
    IRoomRepository rooms,
    ISaasAdministrationRepository roomAccess,
    DeploymentProfile deployment,
    IRepositoryWorkspaceRepository workspace,
    IDocumentRepository documents,
    IDocumentContentService content,
    IDocumentAccessPolicy documentAccess,
    IWorkflowRuntimeRepository workflowRuntime,
    IWorkflowRepository workflowDefinitions,
    IAuditTrailReader auditReader,
    IIntegrationConnectionRepository integrations,
    ISecretValueResolver secrets,
    IHttpClientFactory httpClients)
{
    public async ValueTask<McpToolResult> CallAsync(
        string toolName, JsonElement arguments, ApplicationUser user, CancellationToken cancellationToken)
    {
        var tool = ContentverseMcpCatalog.For(user).FirstOrDefault(value =>
            value.Name.Equals(toolName, StringComparison.OrdinalIgnoreCase));
        if (tool is null) return Error("ToolUnavailable", "The tool is unavailable or not permitted for this user.");
        try
        {
            return tool.Name switch
            {
                "repository.search_entities" => await SearchAsync(arguments, user, cancellationToken),
                "repository.query_documents" => await QueryDocumentsAsync(arguments, user, cancellationToken),
                "repository.list_folder_contents" => await ListFolderAsync(arguments, user, cancellationToken),
                "repository.get_document" => await GetDocumentAsync(arguments, user, includeFiles: true, cancellationToken),
                "repository.list_document_files" => await GetDocumentAsync(arguments, user, includeFiles: true, cancellationToken),
                "repository.list_document_versions" => await ListVersionsAsync(arguments, user, cancellationToken),
                "repository.get_document_audit" => await GetAuditAsync(arguments, user, cancellationToken),
                "workflows.get_document_runtime" => await GetWorkflowAsync(arguments, user, cancellationToken),
                "tasks.list_mine" => await ListTasksAsync(arguments, user, cancellationToken),
                "workflows.list_definitions" => await ListWorkflowsAsync(arguments, cancellationToken),
                "workflows.get_definition" => await GetWorkflowDefinitionAsync(arguments, cancellationToken),
                "integrations.list_connections" => await ListIntegrationsAsync(arguments, cancellationToken),
                "integrations.quickbooks_invoice_summary" => await QuickBooksInvoiceSummaryAsync(arguments, cancellationToken),
                "actions.preview" => Preview(arguments),
                _ => Error("UnknownTool", $"Unknown tool: {toolName}")
            };
        }
        catch (ArgumentException exception)
        {
            return Error("InvalidArguments", exception.Message);
        }
    }

    private async ValueTask<McpToolResult> SearchAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        var query = RequiredString(args, "query", 200);
        var take = OptionalInt(args, "take", 20, 1, 50);
        var allowedRooms = await AllowedRoomsAsync(user, ct);
        var roomIds = allowedRooms.Select(value => value.RoomId).ToArray();
        var page = await documents.ListAsync(tenant.Current.TenantId, null, roomIds, query, 0, take, ct);
        var readable = await documentAccess.FilterReadableAsync(tenant.Current.TenantId,
            page.Items.Select(value => value.DocumentId).ToArray(), Principal(user), ct);
        var files = await documents.SearchContentItemsAsync(tenant.Current.TenantId, roomIds, query, take, ct);
        var readableFiles = await documentAccess.FilterReadableAsync(tenant.Current.TenantId,
            files.Select(value => value.File.DocumentId).Distinct().ToArray(), Principal(user), ct);
        var folders = new List<object>();
        foreach (var room in allowedRooms)
            folders.AddRange((await workspace.ListFolderOptionsAsync(tenant.Current.TenantId, room.RoomId, ct))
                .Where(value => value.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(take)
                .Select(value => (object)new { kind = "Folder", value.FolderId, room.RoomId, room = room.DisplayName, value.Path }));
        return Ok(new
        {
            query,
            folders = folders.Take(take),
            documents = page.Items.Where(value => readable.Contains(value.DocumentId)).Take(take).Select(value => new
            { kind = "Document", value.DocumentId, value.Name, value.RoomId, value.FolderId, value.DocumentTypeName, value.Status }),
            files = files.Where(value => readableFiles.Contains(value.File.DocumentId)).Take(take).Select(value => new
            { kind = "File", value.File.ContentItemId, value.File.DocumentId, value.File.Name, fileNumber = value.File.Ordinal + 1, value.DocumentName, value.RoomId })
        });
    }

    private async ValueTask<McpToolResult> QueryDocumentsAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        var name = OptionalString(args, "nameContains", 200);
        var status = OptionalString(args, "status", 50);
        var documentType = OptionalString(args, "documentType", 100);
        var modifiedFrom = OptionalDateTime(args, "modifiedFrom");
        var modifiedTo = OptionalDateTime(args, "modifiedTo");
        if (modifiedFrom is not null && modifiedTo is not null && modifiedFrom > modifiedTo)
            throw new ArgumentException("modifiedFrom must be before modifiedTo.");
        var roomIds = (await AllowedRoomsAsync(user, ct)).Select(value => value.RoomId).ToArray();
        var candidates = new List<DocumentListItem>();
        for (var skip = 0; skip < 1000; skip += 100)
        {
            var page = await documents.ListAsync(tenant.Current.TenantId, null, roomIds, name, skip, 100, ct);
            candidates.AddRange(page.Items);
            if (candidates.Count >= page.Total || page.Items.Count == 0) break;
        }
        var readable = await documentAccess.FilterReadableAsync(tenant.Current.TenantId,
            candidates.Select(value => value.DocumentId).ToArray(), Principal(user), ct);
        var matches = candidates.Where(value => readable.Contains(value.DocumentId))
            .Where(value => string.IsNullOrWhiteSpace(status) || value.Status.Equals(status, StringComparison.OrdinalIgnoreCase))
            .Where(value => string.IsNullOrWhiteSpace(documentType) ||
                value.DocumentTypeName?.Contains(documentType, StringComparison.OrdinalIgnoreCase) == true ||
                value.DocumentTypeCode?.Contains(documentType, StringComparison.OrdinalIgnoreCase) == true)
            .Where(value => modifiedFrom is null || value.ModifiedAt >= modifiedFrom)
            .Where(value => modifiedTo is null || value.ModifiedAt <= modifiedTo)
            .OrderByDescending(value => value.ModifiedAt).ToArray();
        var countOnly = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("countOnly", out var count) && count.ValueKind == JsonValueKind.True;
        var take = OptionalInt(args, "take", 25, 1, 100);
        return Ok(new
        {
            count = matches.Length,
            queryLimitReached = candidates.Count >= 1000,
            documents = countOnly ? [] : matches.Take(take).Select(value => (object)new
            { value.DocumentId, value.Name, value.RoomId, value.FolderId, value.DocumentTypeCode, value.DocumentTypeName, value.Status, value.ModifiedAt }).ToArray()
        });
    }

    private async ValueTask<McpToolResult> ListFolderAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        var roomId = RequiredGuid(args, "roomId");
        var folderId = OptionalGuid(args, "folderId");
        if (!await CanAccessRoomAsync(user, roomId, ct)) return Error("AccessDenied", "Room access denied.");
        var page = await workspace.ListAsync(tenant.Current.TenantId, roomId, folderId, null, false, 0, 100, ct);
        var readable = await documentAccess.FilterReadableAsync(tenant.Current.TenantId,
            page.Documents.Select(value => value.DocumentId).ToArray(), Principal(user), ct);
        return Ok(new
        {
            roomId, folderId, folderCount = page.Folders.Count, accessibleDocumentCount = page.Documents.Count(value => readable.Contains(value.DocumentId)),
            folders = page.Folders.Select(value => new { value.FolderId, value.Name, value.ParentFolderId, value.Status }),
            documents = page.Documents.Where(value => readable.Contains(value.DocumentId)).Select(value => new
            { value.DocumentId, value.Name, value.DocumentTypeName, value.Status, value.ModifiedAt })
        });
    }

    private async ValueTask<McpToolResult> GetDocumentAsync(
        JsonElement args, ApplicationUser user, bool includeFiles, CancellationToken ct)
    {
        var documentId = RequiredGuid(args, "documentId");
        var document = await AuthorizedDocumentAsync(documentId, user, ct);
        if (document is null) return Error("NotFound", "The document was not found or is not accessible.");
        var manifest = await content.GetManifestAsync(tenant.Current.TenantId, documentId, document.CurrentVersionId, ct);
        if (manifest is null) return Error("NotFound", "The document manifest is unavailable.");
        var files = new List<DocumentContentItemRecord>();
        if (includeFiles)
        {
            DocumentContentCursor? cursor = null;
            do
            {
                var page = await content.ListContentItemsAsync(tenant.Current.TenantId, documentId,
                    manifest.Version.VersionId, null, cursor, 100, ct);
                files.AddRange(page.Items);
                cursor = page.NextCursor;
            } while (cursor is not null && files.Count < 1000);
        }
        var metadata = manifest.Classification?.Metadata
            .Where(value => !value.IsSensitive || user.CanManageDocuments())
            .Where(value => !string.IsNullOrWhiteSpace(value.ValueJson))
            .Select(value => new { value.FieldKey, value.Label, value.ValueJson }).ToArray() ?? [];
        return Ok(new
        {
            document = new { document.DocumentId, document.Name, document.RoomId, document.FolderId, document.DocumentTypeCode, document.DocumentTypeName, document.Status, document.SizeBytes },
            version = new { manifest.Version.VersionId, manifest.Version.VersionNumber, manifest.Version.RevisionNumber, manifest.Version.State, manifest.Version.Comment, manifest.Version.CreatedAt },
            metadata,
            files = files.Select(value => new { value.ContentItemId, fileNumber = value.Ordinal + 1, value.Name, value.MediaType, value.SizeBytes, value.VersionNumber, value.Status })
        });
    }

    private async ValueTask<McpToolResult> ListVersionsAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        var documentId = RequiredGuid(args, "documentId");
        if (await AuthorizedDocumentAsync(documentId, user, ct) is null) return Error("NotFound", "The document was not found or is not accessible.");
        var page = await documents.ListVersionsAsync(tenant.Current.TenantId, documentId, 0,
            OptionalInt(args, "take", 50, 1, 100), ct);
        return Ok(new { documentId, totalCount = page.Total, page.Items });
    }

    private async ValueTask<McpToolResult> GetAuditAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        var documentId = RequiredGuid(args, "documentId");
        if (await AuthorizedDocumentAsync(documentId, user, ct) is null) return Error("NotFound", "The document was not found or is not accessible.");
        var events = DocumentEndpoints.FilterDocumentActivity(
            await auditReader.ListForDocumentAsync(tenant.Current.TenantId, documentId,
                OptionalInt(args, "take", 100, 1, 200), ct),
            user);
        return Ok(new { documentId, events = events.Select(value => new { value.AuditEventId, value.Action, value.UserId, value.Succeeded, value.FailureReason, value.Metadata, value.OccurredAt }) });
    }

    private async ValueTask<McpToolResult> GetWorkflowAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        var documentId = RequiredGuid(args, "documentId");
        if (await AuthorizedDocumentAsync(documentId, user, ct) is null) return Error("NotFound", "The document was not found or is not accessible.");
        var runtime = await workflowRuntime.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
        if (runtime is not null)
            runtime = WorkflowRuntimeEndpoints.FilterComments(runtime, user);
        return Ok(new { documentId, workflow = runtime });
    }

    private async ValueTask<McpToolResult> ListTasksAsync(JsonElement args, ApplicationUser user, CancellationToken ct)
    {
        WorkflowWorkItemStatus? status = args.TryGetProperty("status", out var value) &&
                                         value.ValueKind == JsonValueKind.String &&
                                         Enum.TryParse<WorkflowWorkItemStatus>(value.GetString(), true, out var parsed)
            ? parsed : null;
        var tasks = await workflowRuntime.ListMyTasksAsync(tenant.Current.TenantId, user.UserId,
            user.CanonicalUserId, ActorRoles(user), status, ct);
        var workItemId = OptionalGuid(args, "workItemId");
        var filtered = workItemId is Guid id ? tasks.Where(value => value.WorkItemId == id).ToArray() : tasks;
        return Ok(new { count = filtered.Count, tasks = filtered });
    }

    private async ValueTask<McpToolResult> ListWorkflowsAsync(JsonElement args, CancellationToken ct)
    {
        var query = OptionalString(args, "query", 200);
        var workflowId = OptionalGuid(args, "workflowId");
        var values = await workflowDefinitions.ListAsync(tenant.Current.TenantId, ct);
        return Ok(new { workflows = values.Where(value =>
            (workflowId is null || value.WorkflowId == workflowId) && (string.IsNullOrWhiteSpace(query) ||
            $"{value.Name} {value.WorkflowCode} {value.Description}".Contains(query, StringComparison.OrdinalIgnoreCase))) });
    }

    private async ValueTask<McpToolResult> GetWorkflowDefinitionAsync(JsonElement args, CancellationToken ct)
    {
        var workflowId = RequiredGuid(args, "workflowId");
        var definition = await workflowDefinitions.FindAsync(tenant.Current.TenantId, workflowId, ct);
        return definition is null
            ? Error("NotFound", "The workflow was not found or is not accessible.")
            : Ok(new { workflow = definition });
    }

    private async ValueTask<McpToolResult> ListIntegrationsAsync(JsonElement args, CancellationToken ct)
    {
        var provider = OptionalString(args, "provider", 100);
        var values = await integrations.ListAsync(tenant.Current.TenantId, ct);
        return Ok(new { connections = values.Where(value => string.IsNullOrWhiteSpace(provider) ||
            value.ProviderCode.Contains(provider, StringComparison.OrdinalIgnoreCase)).Select(value => new
        { value.ConnectionId, value.ProviderCode, value.DisplayName, status = value.Status.ToString(), value.LastTestedAt, value.LastSucceededAt, value.LastError, value.NextRunAt }) });
    }

    private async ValueTask<McpToolResult> QuickBooksInvoiceSummaryAsync(JsonElement args, CancellationToken ct)
    {
        var from = RequiredDate(args, "from");
        var to = RequiredDate(args, "to");
        if (from > to || to.DayNumber - from.DayNumber > 366)
            throw new ArgumentException("The date range must be ordered and no longer than 366 days.");
        var connectionId = OptionalGuid(args, "connectionId") ??
            (await integrations.ListAsync(tenant.Current.TenantId, ct)).FirstOrDefault(value =>
                value.ProviderCode == QuickBooksOnlineSettings.ProviderCode &&
                value.Status == IntegrationConnectionStatus.Active)?.ConnectionId;
        if (connectionId is null) return Error("ConnectionUnavailable", "No active QuickBooks Online connection is configured.");
        var resolved = await QuickBooksOnlineEndpoints.ResolveAsync(
            tenant.Current.TenantId, connectionId.Value, integrations, secrets, httpClients, ct);
        if (resolved is null) return Error("ConnectionUnavailable", "The QuickBooks Online connection is unavailable.");
        var (settings, client, token) = resolved.Value;
        var query = $"select Id, DocNumber, TxnDate, TotalAmt, Balance from Invoice where TxnDate >= '{from:yyyy-MM-dd}' and TxnDate <= '{to:yyyy-MM-dd}' MAXRESULTS 1000";
        using var request = QuickBooksOnlineEndpoints.Authorized(HttpMethod.Get,
            $"{settings.ApiBaseUri}/v3/company/{settings.RealmId}/query?query={Uri.EscapeDataString(query)}", token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            return Error("QuickBooksQueryFailed", $"QuickBooks returned HTTP {(int)response.StatusCode}.");
        var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
            ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
        if (body is null)
            return Error("QuickBooksQueryResponseTooLarge", "QuickBooks returned more accounting data than the safe response limit.");
        using var json = JsonDocument.Parse(body);
        var invoices = json.RootElement.TryGetProperty("QueryResponse", out var queryResponse) &&
                       queryResponse.TryGetProperty("Invoice", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.EnumerateArray().Select(value => new
            {
                id = value.TryGetProperty("Id", out var id) ? id.GetString() : null,
                number = value.TryGetProperty("DocNumber", out var number) ? number.GetString() : null,
                total = Decimal(value, "TotalAmt"), balance = Decimal(value, "Balance")
            }).ToArray()
            : [];
        var paid = invoices.Where(value => value.balance <= 0).ToArray();
        var pending = invoices.Where(value => value.balance > 0).ToArray();
        return Ok(new
        {
            connectionId, from, to, totalInvoices = invoices.Length,
            paidCount = paid.Length, paidTotal = paid.Sum(value => value.total),
            pendingCount = pending.Length, pendingTotal = pending.Sum(value => value.balance),
            invoices = invoices.Take(100)
        });
    }

    private static McpToolResult Preview(JsonElement args) => Ok(new
    {
        requiresConfirmation = true,
        executed = false,
        action = RequiredString(args, "action", 100),
        entityType = RequiredString(args, "entityType", 50),
        entityId = RequiredString(args, "entityId", 100),
        reason = OptionalString(args, "reason", 500),
        message = "No data was changed. A dedicated governed action tool and explicit user confirmation are required."
    });

    private async ValueTask<IReadOnlyList<RoomRecord>> AllowedRoomsAsync(ApplicationUser user, CancellationToken ct)
    {
        var result = new List<RoomRecord>();
        foreach (var room in (await rooms.ListAsync(tenant.Current.TenantId, ct)).Where(value => value.Status == RoomStatus.Active))
            if (await CanAccessRoomAsync(user, room.RoomId, ct)) result.Add(room);
        return result;
    }

    private async ValueTask<bool> CanAccessRoomAsync(ApplicationUser user, Guid roomId, CancellationToken ct) =>
        await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, roomAccess, deployment, ct);

    private async ValueTask<DocumentRecord?> AuthorizedDocumentAsync(Guid documentId, ApplicationUser user, CancellationToken ct)
    {
        var value = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
        return value?.RoomId is Guid roomId && await CanAccessRoomAsync(user, roomId, ct) &&
               await documentAccess.CanReadAsync(tenant.Current.TenantId, documentId, Principal(user), ct) ? value : null;
    }

    private static DocumentAccessPrincipal Principal(ApplicationUser user) => new(
        user.UserId, user.CanonicalUserId, user.Roles,
        user.AccessProfiles.Select(value => value.AccessProfileId).ToArray(),
        user.ExternalGroups, user.CanAdministerTenant(), user.CanManageLicensing(),
        user.CanViewDocuments(), user.CanManageDocuments());
    private static IReadOnlySet<string> ActorRoles(ApplicationUser user) =>
        user.Roles.Concat(user.AccessProfiles.SelectMany(value => new[] { value.ProfileCode, value.DisplayName }))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static McpToolResult Ok(object value) => new(value);
    private static McpToolResult Error(string code, string message) => new(new { error = code, message }, true);

    private static string RequiredString(JsonElement args, string name, int maximumLength)
    {
        var value = OptionalString(args, name, maximumLength);
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name} is required.") : value;
    }
    private static string? OptionalString(JsonElement args, string name, int maximumLength)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var property) || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (property.ValueKind != JsonValueKind.String) throw new ArgumentException($"{name} must be a string.");
        var value = property.GetString()?.Trim();
        if (value?.Length > maximumLength) throw new ArgumentException($"{name} is too long.");
        return value;
    }
    private static Guid RequiredGuid(JsonElement args, string name) =>
        Guid.TryParse(RequiredString(args, name, 50), out var value) ? value : throw new ArgumentException($"{name} must be a UUID.");
    private static Guid? OptionalGuid(JsonElement args, string name)
    {
        var text = OptionalString(args, name, 50);
        return string.IsNullOrWhiteSpace(text) ? null : Guid.TryParse(text, out var value) ? value : throw new ArgumentException($"{name} must be a UUID.");
    }
    private static int OptionalInt(JsonElement args, string name, int fallback, int minimum, int maximum)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var property)) return fallback;
        if (!property.TryGetInt32(out var value) || value < minimum || value > maximum) throw new ArgumentException($"{name} must be between {minimum} and {maximum}.");
        return value;
    }
    private static DateTimeOffset? OptionalDateTime(JsonElement args, string name)
    {
        var text = OptionalString(args, name, 50);
        return string.IsNullOrWhiteSpace(text) ? null : DateTimeOffset.TryParse(text, out var value)
            ? value : throw new ArgumentException($"{name} must be an ISO-8601 date-time.");
    }
    private static DateOnly RequiredDate(JsonElement args, string name) =>
        DateOnly.TryParseExact(RequiredString(args, name, 20), "yyyy-MM-dd", out var value)
            ? value : throw new ArgumentException($"{name} must use YYYY-MM-DD.");
    private static decimal Decimal(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.TryGetDecimal(out var number) ? number : 0;
}

internal static class ContentverseMcpEndpoints
{
    private const string ProtocolVersion = "2025-06-18";

    public static void MapContentverseMcpEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/mcp").RequireAuthorizationIfKeycloak(configuration);
        group.MapGet("", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
        group.MapPost("", async (McpRequest request, HttpResponse response,
            ITenantContextAccessor tenant, IIdentityResolver identity, ContentverseMcpToolService tools,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            response.Headers["MCP-Protocol-Version"] = ProtocolVersion;
            if (!request.Jsonrpc.Equals("2.0", StringComparison.Ordinal))
                return JsonRpcError(request.Id, -32600, "JSON-RPC 2.0 is required.");
            if (request.Method == "notifications/initialized") return Results.Accepted();
            if (request.Method == "initialize") return JsonRpcResult(request.Id, new
            {
                protocolVersion = ProtocolVersion,
                capabilities = new { tools = new { listChanged = false } },
                serverInfo = new { name = "contentverse-next", title = "Contentverse Next", version = "1.0.0" }
            });
            if (request.Method == "ping") return JsonRpcResult(request.Id, new { });
            if (request.Method == "tools/list") return JsonRpcResult(request.Id, new
            {
                tools = ContentverseMcpCatalog.For(user).Select(value => new
                {
                    value.Name, value.Title, value.Description, inputSchema = value.InputSchema,
                    annotations = new { readOnlyHint = !value.MutatesState, destructiveHint = false,
                        idempotentHint = true, openWorldHint = value.Name.StartsWith("integrations.", StringComparison.Ordinal) }
                })
            });
            if (request.Method == "tools/call")
            {
                if (request.Params.ValueKind != JsonValueKind.Object ||
                    !request.Params.TryGetProperty("name", out var nameElement) ||
                    nameElement.ValueKind != JsonValueKind.String)
                    return JsonRpcError(request.Id, -32602, "Tool name is required.");
                var name = nameElement.GetString()!;
                var arguments = request.Params.TryGetProperty("arguments", out var argumentsElement)
                    ? argumentsElement : JsonSerializer.SerializeToElement(new { });
                var result = await tools.CallAsync(name, arguments, user, ct);
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                    "mcp.tool_called", "McpTool", name, !result.IsError, result.IsError ? "ToolExecutionError" : null,
                    new Dictionary<string, string> { ["tool"] = name, ["protocolVersion"] = ProtocolVersion },
                    DateTimeOffset.UtcNow), ct);
                return JsonRpcResult(request.Id, result.ToProtocolResult());
            }
            return JsonRpcError(request.Id, -32601, $"Unsupported method: {request.Method}");
        });
    }

    private static IResult JsonRpcResult(JsonElement id, object result) => Results.Json(new
    { jsonrpc = "2.0", id = Id(id), result });
    private static IResult JsonRpcError(JsonElement id, int code, string message) => Results.Json(new
    { jsonrpc = "2.0", id = Id(id), error = new { code, message } });
    private static object? Id(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => id.GetString(),
        JsonValueKind.Number when id.TryGetInt64(out var number) => number,
        _ => null
    };
}
