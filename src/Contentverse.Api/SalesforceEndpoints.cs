using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class SalesforceEndpoints
{
    public static void MapSalesforceEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration);
        var readDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var shareDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Share);
        group.MapGet("/crm/providers", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository connections, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            var providers = (await connections.ListAsync(tenant.Current.TenantId, ct))
                .Where(value => (value.ProviderCode == SalesforceSettings.ProviderCode ||
                                 value.ProviderCode == HubSpotSettings.ProviderCode) &&
                                value.Status == IntegrationConnectionStatus.Active)
                .Select(value => new { value.ConnectionId, value.ProviderCode, value.DisplayName });
            return Results.Ok(providers);
        });

        readDocuments.MapGet("/documents/{documentId:guid}/crm-links", async (Guid documentId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            ISalesforceDocumentLinkRepository links, IHubSpotDocumentLinkRepository hubSpotLinks,
            ISaasAdministrationRepository access,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var salesforce = (await links.ListForDocumentAsync(tenant.Current.TenantId, documentId, ct))
                .Select(value => new { value.LinkRequestId, ProviderCode = SalesforceSettings.ProviderCode,
                    value.RecordType, value.RecordId, value.RecordName, Status = value.Status.ToString(),
                    value.CreatedAt, value.CompletedAt });
            var hubSpot = (await hubSpotLinks.ListForDocumentAsync(tenant.Current.TenantId, documentId, ct))
                .Select(value => new { value.LinkRequestId, ProviderCode = HubSpotSettings.ProviderCode,
                    value.RecordType, value.RecordId, value.RecordName, Status = value.Status.ToString(),
                    value.CreatedAt, value.CompletedAt });
            return Results.Ok(salesforce.Concat(hubSpot).OrderByDescending(value => value.CreatedAt));
        });

        shareDocuments.MapPost("/documents/{documentId:guid}/crm-links/salesforce", async (Guid documentId,
            CreateSalesforceLinkRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IIntegrationConnectionRepository connections,
            ISalesforceDocumentLinkRepository links, IWorkflowRuntimeRepository workflows,
            ISaasAdministrationRepository access, DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null || !user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId || document.CurrentVersionId is not Guid versionId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var connection = await connections.FindAsync(tenant.Current.TenantId, request.ConnectionId, ct);
            if (connection is null || connection.ProviderCode != SalesforceSettings.ProviderCode || connection.Status != IntegrationConnectionStatus.Active)
                return Results.BadRequest(new { error = "ActiveSalesforceConnectionRequired" });
            if (SalesforceSettings.Validate(connection.Settings, out _).Count > 0 || string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.BadRequest(new { error = "SalesforceConnectionInvalid" });
            var recordType = SalesforceSettings.SupportedRecordTypes.FirstOrDefault(value => value.Equals(request.RecordType, StringComparison.OrdinalIgnoreCase));
            if (recordType is null || !SalesforceId(request.RecordId) || request.RecordName?.Length > 255)
                return Results.BadRequest(new { error = "SalesforceRecordInvalid", message = "Select Account, Contact, Opportunity, or Case and provide a 15- or 18-character Salesforce record ID." });
            var manifest = await documents.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, ct);
            var source = manifest?.Artifacts.FirstOrDefault(value => value.ArtifactType == DocumentArtifactType.Original);
            if (source is null) return Results.BadRequest(new { error = "SourceArtifactRequired" });
            var workflow = await workflows.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            var snapshot = workflow is null ? "No workflow" : $"{workflow.Instance.Status}: {workflow.Instance.CurrentNodeName ?? workflow.Instance.FinalOutcome ?? "Complete"}";
            SalesforceDocumentLink link;
            try
            {
                link = await links.CreateAsync(new(Guid.NewGuid(), tenant.Current.TenantId, request.ConnectionId,
                    documentId, versionId, source.ArtifactId, recordType, request.RecordId.Trim(), request.RecordName?.Trim(),
                    workflow?.Instance.WorkflowInstanceId, snapshot[..Math.Min(snapshot.Length, 120)], 5, user.UserId), ct);
            }
            catch (InvalidOperationException)
            {
                return Results.BadRequest(new
                {
                    error = "SalesforceLinkUnavailable",
                    message = "The governed Salesforce document link could not be created."
                });
            }
            var auditMetadata = new Dictionary<string, string>
            {
                ["linkRequestId"] = link.LinkRequestId.ToString(), ["recordType"] = link.RecordType,
                ["hasRecordId"] = "True", ["sourceVersionId"] = versionId.ToString()
            };
            if (link.WorkflowInstanceId is Guid workflowInstanceId)
                auditMetadata["workflowInstanceId"] = workflowInstanceId.ToString();
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.SalesforceDocumentLinkRequested, "Document", documentId.ToString(), true, null,
                auditMetadata, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/documents/{documentId}/crm-links", link);
        });

        shareDocuments.MapPost("/documents/{documentId:guid}/crm-links/hubspot", async (Guid documentId,
            CreateHubSpotLinkRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IIntegrationConnectionRepository connections,
            IHubSpotDocumentLinkRepository links, IWorkflowRuntimeRepository workflows,
            ISaasAdministrationRepository access, DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null || !user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId || document.CurrentVersionId is not Guid versionId)
                return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var connection = await connections.FindAsync(tenant.Current.TenantId, request.ConnectionId, ct);
            if (connection is null || connection.ProviderCode != HubSpotSettings.ProviderCode ||
                connection.Status != IntegrationConnectionStatus.Active)
                return Results.BadRequest(new { error = "ActiveHubSpotConnectionRequired" });
            if (HubSpotSettings.Validate(connection.Settings, out _).Count > 0 ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.BadRequest(new { error = "HubSpotConnectionInvalid" });
            var recordType = HubSpotSettings.SupportedRecordTypes.FirstOrDefault(value =>
                value.Equals(request.RecordType, StringComparison.OrdinalIgnoreCase));
            if (recordType is null || !HubSpotId(request.RecordId) || request.RecordName?.Length > 255)
                return Results.BadRequest(new { error = "HubSpotRecordInvalid",
                    message = "Select Company, Contact, Deal, or Ticket and provide its numeric HubSpot record ID." });
            var workflow = await workflows.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            var snapshot = workflow is null ? "No workflow" :
                $"{workflow.Instance.Status}: {workflow.Instance.CurrentNodeName ?? workflow.Instance.FinalOutcome ?? "Complete"}";
            HubSpotDocumentLink link;
            try
            {
                link = await links.CreateAsync(new(Guid.NewGuid(), tenant.Current.TenantId, request.ConnectionId,
                    documentId, versionId, recordType, request.RecordId.Trim(), request.RecordName?.Trim(),
                    workflow?.Instance.WorkflowInstanceId, snapshot[..Math.Min(snapshot.Length, 120)], 5, user.UserId), ct);
            }
            catch (InvalidOperationException)
            {
                return Results.BadRequest(new
                {
                    error = "HubSpotLinkUnavailable",
                    message = "The governed HubSpot document link could not be created."
                });
            }
            var auditMetadata = new Dictionary<string, string>
            {
                ["linkRequestId"] = link.LinkRequestId.ToString(), ["recordType"] = link.RecordType,
                ["hasRecordId"] = "True", ["sourceVersionId"] = versionId.ToString(),
                ["provider"] = HubSpotSettings.ProviderCode
            };
            if (link.WorkflowInstanceId is Guid workflowInstanceId)
                auditMetadata["workflowInstanceId"] = workflowInstanceId.ToString();
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.HubSpotDocumentLinkRequested, "Document", documentId.ToString(), true, null,
                auditMetadata, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/documents/{documentId}/crm-links", link);
        });
    }

    private static bool SalesforceId(string? value) => value?.Trim() is { Length: 15 or 18 } id && id.All(char.IsLetterOrDigit);
    private static bool HubSpotId(string? value) => value?.Trim() is { Length: > 0 and <= 30 } id && id.All(char.IsDigit);
    internal sealed record CreateSalesforceLinkRequest(Guid ConnectionId, string RecordType, string RecordId, string? RecordName);
    internal sealed record CreateHubSpotLinkRequest(Guid ConnectionId, string RecordType, string RecordId, string? RecordName);
}
