using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Viewer;

namespace Contentverse.Api;

internal static class ViewerRoutingEndpoints
{
    public static void MapViewerRoutingEndpoints(this WebApplication app, IConfiguration configuration)
    {
        app.MapPost("/api/documents/{documentId:guid}/viewer-route", async (
            Guid documentId,
            RouteViewerRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService documents,
            IViewerRoutingService router,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, ct);
            if (!resolved.IsAuthenticated || resolved.User is not { IsActive: true } user) return Results.Unauthorized();
            var manifest = await documents.GetManifestAsync(tenant.Current.TenantId, documentId, request.VersionId, ct);
            if (manifest is null) return Results.NotFound();

            var artifact = request.ArtifactId is not null
                ? manifest.Artifacts.FirstOrDefault(x => x.ArtifactId == request.ArtifactId)
                : manifest.Artifacts.FirstOrDefault(x => x.ArtifactType == DocumentArtifactType.Original)
                  ?? manifest.Artifacts.FirstOrDefault(x => x.ArtifactType == DocumentArtifactType.Page);
            if (artifact is null) return Results.BadRequest(new { error = "ViewableArtifactNotFound" });

            var decision = await router.RouteAsync(new ViewerRoutingRequest(
                Guid.NewGuid(), tenant.Current.TenantId, request.DeploymentId, manifest.Document.RoomId,
                documentId, manifest.Version.VersionId, artifact.ArtifactId, artifact.MediaType,
                Path.GetExtension(artifact.OriginalFileName), request.Operation, user.UserId, DateTimeOffset.UtcNow), ct);

            await audit.AppendAsync(new AuditEvent(
                Guid.NewGuid(), tenant.Current.TenantId, user.UserId, AuditAction.ViewerRouted,
                "Document", documentId.ToString(), decision.Allowed, decision.FailureReason,
                new Dictionary<string, string>
                {
                    ["decisionId"] = decision.DecisionId.ToString(),
                    ["versionId"] = manifest.Version.VersionId.ToString(),
                    ["artifactId"] = artifact.ArtifactId.ToString(),
                    ["operation"] = decision.Operation.ToString(),
                    ["provider"] = decision.Provider?.ToString() ?? "None",
                    ["requiredFeature"] = decision.RequiredFeature,
                    ["reasonCode"] = decision.ReasonCode
                }, DateTimeOffset.UtcNow), ct);

            return decision.Allowed
                ? Results.Ok(decision)
                : Results.Json(decision, statusCode: StatusCodes.Status403Forbidden);
        }).RequireAuthorizationIfKeycloak(configuration);
    }

    internal sealed record RouteViewerRequest(
        ViewerOperation Operation,
        Guid? VersionId = null,
        Guid? ArtifactId = null,
        string? DeploymentId = null);
}
