using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class DocumentEndpoints
{
    public static void MapDocumentEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/", async (Guid? roomId, bool? allRooms, string? search, int? skip, int? take,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository repository,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();

            IReadOnlyCollection<Guid>? allowedRoomIds = null;
            if (allRooms is true)
            {
                if (deployment.AdministrationExperience != "Saas" || user.CanonicalUserId is not Guid userId)
                    return Results.BadRequest(new { error = "AllRoomsNotAvailable" });
                allowedRoomIds = (await saasAccess.ListAccessibleRoomIdsAsync(
                    tenant.Current.TenantId, userId, ct)).ToArray();
                roomId = null;
            }
            else
            {
                if (roomId is null) return Results.BadRequest(new { error = "RoomRequired" });
                if (!await CanAccessRoomAsync(tenant, user, roomId.Value, saasAccess, deployment, ct))
                    return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            }

            var normalizedSkip = Math.Max(skip ?? 0, 0);
            var normalizedTake = Math.Clamp(take ?? 50, 1, 100);
            var page = await repository.ListAsync(
                tenant.Current.TenantId,
                roomId,
                allowedRoomIds,
                search,
                normalizedSkip,
                normalizedTake,
                ct);

            return Results.Ok(page);
        });

        group.MapPost("/", async (HttpRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentContentService service, IAuditTrail audit, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "FileRequired" });
            var roomId = Guid.TryParse(form["roomId"], out var parsedRoom) ? parsedRoom : (Guid?)null;
            if (roomId is null) return Results.BadRequest(new { error = "RoomRequired" });
            if (!await CanAccessRoomAsync(tenant, user, roomId.Value, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var name = string.IsNullOrWhiteSpace(form["name"]) ? Path.GetFileName(file.FileName) : form["name"].ToString();
            await using var stream = file.OpenReadStream();
            var manifest = await service.CreateAsync(new CreateDocumentContentCommand(
                tenant.Current.TenantId, roomId, null, name, form["comment"], user.UserId,
                [new DocumentArtifactUpload(stream, Path.GetFileName(file.FileName), file.ContentType ?? "application/octet-stream", DocumentArtifactType.Original)]), ct);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentCreated, manifest, ct);
            return Results.Created($"/api/documents/{manifest.Document.DocumentId}", manifest);
        }).DisableAntiforgery();

        group.MapPost("/{documentId:guid}/versions", async (Guid documentId, HttpRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentContentService service, IAuditTrail audit,
            IDocumentRepository documents, ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            var existing = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (existing?.RoomId is not Guid existingRoomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, existingRoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "FileRequired" });
            await using var stream = file.OpenReadStream();
            var manifest = await service.AddVersionAsync(documentId, new CreateDocumentContentCommand(
                tenant.Current.TenantId, null, documentId,
                string.IsNullOrWhiteSpace(form["name"]) ? Path.GetFileName(file.FileName) : form["name"].ToString(),
                form["comment"], user.UserId,
                [new DocumentArtifactUpload(stream, Path.GetFileName(file.FileName), file.ContentType ?? "application/octet-stream", DocumentArtifactType.Original)]), ct);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentVersionCreated, manifest, ct);
            return Results.Ok(manifest);
        }).DisableAntiforgery();

        group.MapGet("/{documentId:guid}", async (Guid documentId, Guid? versionId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentContentService service, IAuditTrail audit,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentManifestViewed, manifest, ct);
            return Results.Ok(manifest);
        });

        group.MapGet("/{documentId:guid}/artifacts/{artifactId:guid}/content", async (Guid documentId, Guid artifactId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentContentService service, IAuditTrail audit,
            IDocumentRepository documents, ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var artifact = await service.FindArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
            if (artifact is null) return Results.NotFound();
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.DocumentArtifactDownloaded, "DocumentArtifact", artifactId.ToString(), true, null,
                new Dictionary<string, string> { ["documentId"] = documentId.ToString(), ["sha256"] = artifact.PlaintextSha256 }, DateTimeOffset.UtcNow), ct);
            return new EncryptedArtifactResult(service, artifact);
        });
    }

    private static async ValueTask<ApplicationUser?> ResolveActiveUserAsync(ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, ct);
        return resolved.IsAuthenticated && resolved.User is { IsActive: true } ? resolved.User : null;
    }

    private static async ValueTask<ApplicationUser?> ResolveDocumentManagerAsync(ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var user = await ResolveActiveUserAsync(tenant, identity, ct);
        return user is not null && user.CanManageDocuments() ? user : null;
    }

    private static ValueTask AuditAsync(IAuditTrail audit, string tenantId, string userId, string action, DocumentManifest manifest, CancellationToken ct)
        => audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenantId, userId, action, "Document", manifest.Document.DocumentId.ToString(), true, null,
            new Dictionary<string, string>
            {
                ["versionId"] = manifest.Version.VersionId.ToString(),
                ["versionNumber"] = manifest.Version.VersionNumber.ToString(),
                ["artifactCount"] = manifest.Artifacts.Count.ToString()
            }, DateTimeOffset.UtcNow), ct);

    private static ValueTask<bool> CanAccessRoomAsync(
        ITenantContextAccessor tenant,
        ApplicationUser user,
        Guid roomId,
        ISaasAdministrationRepository saasAccess,
        DeploymentProfile deployment,
        CancellationToken cancellationToken) =>
        deployment.AdministrationExperience == "Saas"
            ? user.CanonicalUserId is Guid userId
                ? saasAccess.CanAccessRoomAsync(tenant.Current.TenantId, userId, roomId, cancellationToken)
                : ValueTask.FromResult(false)
            : ValueTask.FromResult(true);

    private sealed class EncryptedArtifactResult(IDocumentContentService service, ArtifactStorageLocator artifact) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.ContentType = artifact.MediaType;
            httpContext.Response.ContentLength = artifact.PlaintextSizeBytes;
            var safeName = Uri.EscapeDataString(Path.GetFileName(artifact.OriginalFileName));
            httpContext.Response.Headers.ContentDisposition = $"attachment; filename*=UTF-8''{safeName}";
            httpContext.Response.Headers.CacheControl = "private, no-store";
            await service.CopyArtifactToAsync(artifact, httpContext.Response.Body, httpContext.RequestAborted);
        }
    }
}
