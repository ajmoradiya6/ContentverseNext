using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class SapEndpoints
{
    public static void MapSapEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration);
        var readDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var shareDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Share);
        group.MapGet("/erp/providers", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository connections, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            var providers = (await connections.ListAsync(tenant.Current.TenantId, ct))
                .Where(value => value.ProviderCode == SapSettings.ProviderCode && value.Status == IntegrationConnectionStatus.Active)
                .Select(value => new { value.ConnectionId, value.ProviderCode, value.DisplayName });
            return Results.Ok(providers);
        });

        readDocuments.MapGet("/documents/{documentId:guid}/erp-links", async (Guid documentId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            ISapDocumentLinkRepository links, ISaasAdministrationRepository access,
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
            return Results.Ok(await links.ListForDocumentAsync(tenant.Current.TenantId, documentId, ct));
        });

        shareDocuments.MapPost("/documents/{documentId:guid}/erp-links/sap", async (Guid documentId,
            CreateSapLinkRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IIntegrationConnectionRepository connections,
            ISapDocumentLinkRepository links, IWorkflowRuntimeRepository workflows,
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
            if (connection is null || connection.ProviderCode != SapSettings.ProviderCode || connection.Status != IntegrationConnectionStatus.Active)
                return Results.BadRequest(new { error = "ActiveSapConnectionRequired" });
            if (SapSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null || string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.BadRequest(new { error = "SapConnectionInvalid" });
            var logicalType = SapSettings.LogicalObjectTypes.FirstOrDefault(value => value.Equals(request.ObjectType, StringComparison.OrdinalIgnoreCase));
            if (logicalType is null || !SapSettings.SafeObjectKey(request.ObjectKey) || request.ObjectLabel?.Length > 255)
                return Results.BadRequest(new { error = "SapObjectInvalid", message = "Select a supported SAP object type and enter a valid object key." });
            var manifest = await documents.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, ct);
            var source = manifest?.Artifacts.FirstOrDefault(value => value.ArtifactType == DocumentArtifactType.Original);
            if (source is null) return Results.BadRequest(new { error = "SourceArtifactRequired" });
            var workflow = await workflows.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            var snapshot = workflow is null ? "No workflow" : $"{workflow.Instance.Status}: {workflow.Instance.CurrentNodeName ?? workflow.Instance.FinalOutcome ?? "Complete"}";
            SapDocumentLink link;
            try
            {
                link = await links.CreateAsync(new(Guid.NewGuid(), tenant.Current.TenantId, request.ConnectionId,
                    documentId, versionId, source.ArtifactId, logicalType, settings.ObjectTypeMappings[logicalType],
                    request.ObjectKey.Trim(), request.ObjectLabel?.Trim(), workflow?.Instance.WorkflowInstanceId,
                    snapshot[..Math.Min(snapshot.Length, 120)], 5, user.UserId), ct);
            }
            catch (InvalidOperationException)
            {
                return Results.BadRequest(new
                {
                    error = "SapLinkUnavailable",
                    message = "The governed SAP attachment link could not be created."
                });
            }
            var auditMetadata = new Dictionary<string, string>
            {
                ["linkRequestId"] = link.LinkRequestId.ToString(), ["logicalObjectType"] = link.LogicalObjectType,
                ["sapObjectType"] = link.SapObjectType, ["hasObjectKey"] = "True",
                ["sourceVersionId"] = versionId.ToString()
            };
            if (link.WorkflowInstanceId is Guid workflowInstanceId)
                auditMetadata["workflowInstanceId"] = workflowInstanceId.ToString();
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.SapDocumentLinkRequested, "Document", documentId.ToString(), true, null,
                auditMetadata, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/documents/{documentId}/erp-links", link);
        });
    }

    internal sealed record CreateSapLinkRequest(Guid ConnectionId, string ObjectType, string ObjectKey, string? ObjectLabel);
}
