using System.Net.Http.Headers;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class QuickBooksOnlineEndpoints
{
    internal const string HttpClientName = "QuickBooksOnlineApi";

    public static void MapQuickBooksOnlineEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration);
        var readDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var shareDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Share);
        group.MapGet("/accounting/providers", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository connections, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments()) return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            return Results.Ok((await connections.ListAsync(tenant.Current.TenantId, ct))
                .Where(v => (v.ProviderCode == QuickBooksOnlineSettings.ProviderCode || v.ProviderCode == BusinessCentralSettings.ProviderCode || v.ProviderCode == NetSuiteSettings.ProviderCode || v.ProviderCode == XeroSettings.ProviderCode || v.ProviderCode == SageIntacctSettings.ProviderCode) && v.Status == IntegrationConnectionStatus.Active)
                .Select(v => new { v.ConnectionId, v.ProviderCode, v.DisplayName }));
        });

        group.MapGet("/integrations/quickbooks-online/references", async (Guid connectionId, string kind, string? query,
            ITenantContextAccessor tenant, IIdentityResolver identity, IIntegrationConnectionRepository connections,
            ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments()) return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            if (kind is not ("vendors" or "accounts") || query?.Length > 100) return Results.BadRequest();
            var resolved = await ResolveAsync(tenant.Current.TenantId, connectionId, connections, secrets, clients, ct);
            if (resolved is null) return Results.BadRequest(new { error = "QuickBooksConnectionInvalid" });
            var (settings, client, token) = resolved.Value;
            var escaped = (query ?? "").Replace("'", "''", StringComparison.Ordinal);
            var entity = kind == "vendors" ? "Vendor" : "Account";
            var searchField = kind == "vendors" ? "DisplayName" : "Name";
            var sql = $"select * from {entity}" + (escaped.Length > 0 ? $" where {searchField} LIKE '%{escaped}%'" : "") + " MAXRESULTS 50";
            using var request = Authorized(HttpMethod.Get, $"{settings.ApiBaseUri}/v3/company/{settings.RealmId}/query?query={Uri.EscapeDataString(sql)}", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return Results.Json(new { error = "QuickBooksLookupFailed", status = (int)response.StatusCode }, statusCode: 502);
            var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content, ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
            if (body is null) return Results.Json(new { error = "QuickBooksLookupResponseTooLarge" }, statusCode: 502);
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("QueryResponse", out var qr) || !qr.TryGetProperty(entity, out var rows)) return Results.Ok(Array.Empty<object>());
            var values = rows.EnumerateArray().Where(row => kind == "vendors" || IsExpenseAccount(row)).Select(row => new
            {
                id = row.GetProperty("Id").GetString(),
                name = row.TryGetProperty("DisplayName", out var display) ? display.GetString() : row.TryGetProperty("Name", out var name) ? name.GetString() : null,
                detail = row.TryGetProperty("AccountType", out var type) ? type.GetString() : null
            });
            return Results.Ok(values);
        });

        readDocuments.MapGet("/documents/{documentId:guid}/accounting-links", async (Guid documentId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IQuickBooksBillLinkRepository links, IBusinessCentralInvoiceLinkRepository businessCentralLinks, INetSuiteVendorBillLinkRepository netSuiteLinks, IXeroBillLinkRepository xeroLinks, ISageIntacctBillLinkRepository sageLinks, ISaasAdministrationRepository access, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct); if (user is null) return Results.Unauthorized(); if (!user.CanManageDocuments()) return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid room || !await DocumentEndpoints.CanAccessRoomAsync(tenant, user, room, access, deployment, ct)) return Results.NotFound();
            var quickBooks=(await links.ListForDocumentAsync(tenant.Current.TenantId,documentId,ct)).Select(v=>new{v.LinkRequestId,ProviderCode=QuickBooksOnlineSettings.ProviderCode,v.InvoiceNumber,v.Amount,Status=v.Status.ToString(),PaymentStatus=v.PaymentStatus.ToString(),v.CreatedAt});
            var businessCentral=(await businessCentralLinks.ListForDocumentAsync(tenant.Current.TenantId,documentId,ct)).Select(v=>new{v.LinkRequestId,ProviderCode=BusinessCentralSettings.ProviderCode,v.InvoiceNumber,v.Amount,Status=v.Status.ToString(),PaymentStatus=v.PaymentStatus.ToString(),v.CreatedAt});
            var netSuite=(await netSuiteLinks.ListForDocumentAsync(tenant.Current.TenantId,documentId,ct)).Select(v=>new{v.LinkRequestId,ProviderCode=NetSuiteSettings.ProviderCode,v.InvoiceNumber,v.Amount,Status=v.Status.ToString(),PaymentStatus=v.PaymentStatus.ToString(),v.CreatedAt});
            var xero=(await xeroLinks.ListForDocumentAsync(tenant.Current.TenantId,documentId,ct)).Select(v=>new{v.LinkRequestId,ProviderCode=XeroSettings.ProviderCode,v.InvoiceNumber,v.Amount,Status=v.Status.ToString(),PaymentStatus=v.PaymentStatus.ToString(),v.CreatedAt});
            var sage=(await sageLinks.ListForDocumentAsync(tenant.Current.TenantId,documentId,ct)).Select(v=>new{v.LinkRequestId,ProviderCode=SageIntacctSettings.ProviderCode,v.InvoiceNumber,v.Amount,Status=v.Status.ToString(),PaymentStatus=v.PaymentStatus.ToString(),v.CreatedAt});
            return Results.Ok(quickBooks.Concat(businessCentral).Concat(netSuite).Concat(xero).Concat(sage).OrderByDescending(v=>v.CreatedAt));
        });

        shareDocuments.MapPost("/documents/{documentId:guid}/accounting-links/quickbooks-online", async (Guid documentId,
            CreateBillRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IIntegrationConnectionRepository connections, IQuickBooksBillLinkRepository links, IWorkflowRuntimeRepository workflows,
            ISaasAdministrationRepository access, DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null || !user.CanManageDocuments()) return Results.Json(new { error="DocumentPermissionRequired" }, statusCode:403);
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid room || document.CurrentVersionId is not Guid version) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, room, access, deployment, ct)) return Results.Json(new { error="RoomAccessDenied" }, statusCode:403);
            var connection = await connections.FindAsync(tenant.Current.TenantId, request.ConnectionId, ct);
            if (connection is null || connection.ProviderCode != QuickBooksOnlineSettings.ProviderCode || connection.Status != IntegrationConnectionStatus.Active ||
                QuickBooksOnlineSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null || string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.BadRequest(new { error="QuickBooksConnectionInvalid" });
            if (!NumericId(request.VendorId) || !NumericId(request.ExpenseAccountId) || request.Amount <= 0 || request.Amount > 999999999999999m ||
                request.DueDate < request.TransactionDate || request.InvoiceNumber?.Length > 100 || request.Memo?.Length > 1000)
                return Results.BadRequest(new { error="QuickBooksBillInvalid" });
            var workflow = await workflows.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            var outcome = workflow?.Instance.FinalOutcome?.Trim();
            if (workflow?.Instance.Status != WorkflowInstanceStatus.Completed || string.IsNullOrWhiteSpace(outcome) ||
                !settings.ApprovedOutcomes.Contains(outcome, StringComparer.OrdinalIgnoreCase))
                return Results.Json(new { error="ApprovedWorkflowRequired", message="Complete this document's approval workflow before sending it to QuickBooks Online." }, statusCode:409);
            var value = await links.CreateAsync(new(Guid.NewGuid(), tenant.Current.TenantId, request.ConnectionId, documentId, version,
                workflow.Instance.WorkflowInstanceId, outcome, request.VendorId.Trim(), request.VendorName?.Trim(), request.ExpenseAccountId.Trim(),
                request.ExpenseAccountName?.Trim(), request.InvoiceNumber?.Trim(), request.Amount, request.TransactionDate,
                request.DueDate, request.Memo?.Trim(), 5, user.UserId), ct);
            await audit.AppendAsync(new(Guid.NewGuid(), tenant.Current.TenantId, user.UserId, AuditAction.QuickBooksBillSubmissionRequested, "Document",
                documentId.ToString(), true, null, new Dictionary<string,string>{{"linkRequestId",value.LinkRequestId.ToString()},{"workflowInstanceId",value.WorkflowInstanceId.ToString()},{"sourceVersionId",value.SourceVersionId.ToString()},{"amount",value.Amount.ToString("0.####")},{"provider",QuickBooksOnlineSettings.ProviderCode}},DateTimeOffset.UtcNow),ct);
            return Results.Accepted($"/api/documents/{documentId}/accounting-links", value);
        });
    }

    internal static async ValueTask<(QuickBooksOnlineSettings Settings,HttpClient Client,string Token)?> ResolveAsync(string tenantId,Guid connectionId,
        IIntegrationConnectionRepository connections,ISecretValueResolver secrets,IHttpClientFactory clients,CancellationToken ct)
    {
        var connection=await connections.FindAsync(tenantId,connectionId,ct);
        if(connection is null||connection.Status!=IntegrationConnectionStatus.Active||connection.ProviderCode!=QuickBooksOnlineSettings.ProviderCode||
           QuickBooksOnlineSettings.Validate(connection.Settings,out var settings).Count>0||settings is null||string.IsNullOrWhiteSpace(connection.SecretReference)) return null;
        var client=clients.CreateClient(HttpClientName); var token=await AuthenticateAsync(tenantId,connection.SecretReference,secrets,client,ct); return(settings,client,token);
    }
    internal static ValueTask<string> AuthenticateAsync(string tenantId,string reference,ISecretValueResolver secrets,HttpClient client,CancellationToken ct)
    {
        if(secrets is not IQuickBooksTokenProvider tokens) throw new InvalidOperationException("Persistent QuickBooks credential renewal is not configured.");
        return tokens.GetAccessTokenAsync(tenantId,reference,client,ct);
    }
    internal static HttpRequestMessage Authorized(HttpMethod method,string uri,string token){var request=new HttpRequestMessage(method,uri);request.Headers.Authorization=new("Bearer",token);request.Headers.Accept.Add(new("application/json"));return request;}
    private static bool IsExpenseAccount(JsonElement value)=>!value.TryGetProperty("AccountType",out var type)||type.GetString() is "Expense" or "Cost of Goods Sold" or "Other Expense";
    private static bool NumericId(string? value)=>value?.Trim() is {Length:>0 and <=30} text&&text.All(char.IsDigit);
    internal sealed record CreateBillRequest(Guid ConnectionId,string VendorId,string? VendorName,string ExpenseAccountId,string? ExpenseAccountName,string? InvoiceNumber,decimal Amount,DateOnly TransactionDate,DateOnly? DueDate,string? Memo);
}
