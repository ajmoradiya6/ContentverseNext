using Contentverse.Thumbnailing;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Viewer;

namespace Contentverse.Api;

internal static class PdfCopyEndpoints
{
    public static void MapPdfCopyEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/documents/{documentId:guid}/artifacts/{artifactId:guid}")
            .RequireAuthorizationIfKeycloak(configuration);
        group.MapGet("/source-preview", (Guid documentId, Guid artifactId, HttpContext http, CancellationToken ct) =>
            Prepare(documentId, artifactId, http, "info", null, ct))
            .AddEndpointFilter(new RepositoryDocumentPermissionFilter(RepositoryPermissionCodes.Read));
        group.MapGet("/source-pages/{page:int}", (Guid documentId, Guid artifactId, int page, HttpContext http, CancellationToken ct) =>
            Prepare(documentId, artifactId, http, "page", page, ct))
            .AddEndpointFilter(new RepositoryDocumentPermissionFilter(RepositoryPermissionCodes.Read));
        group.MapPost("/pdf-copy", (Guid documentId, Guid artifactId, HttpContext http, CancellationToken ct) =>
            Prepare(documentId, artifactId, http, "pdf", null, ct))
            .RequireDocumentEditLease();
        group.MapPost("/pdf-copy-options", (Guid documentId, Guid artifactId, HttpContext http, CancellationToken ct) =>
            Prepare(documentId, artifactId, http, "options", null, ct))
            .RequireDocumentEditLease();
        group.MapGet("/email-info", async (Guid documentId, Guid artifactId, ITenantContextAccessor tenant, IDocumentRepository documents, CancellationToken ct) =>
            Results.Ok(await documents.GetEmailAttachmentInfoAsync(tenant.Current.TenantId, documentId, artifactId, ct)))
            .AddEndpointFilter(new RepositoryDocumentPermissionFilter(RepositoryPermissionCodes.Read));
        group.MapPost("/extract-email-attachments", (Guid documentId, Guid artifactId, HttpContext http, CancellationToken ct) =>
            Prepare(documentId, artifactId, http, "extract", null, ct)).RequireDocumentEditLease();
        group.MapGet("/pdf-source", async (Guid documentId, Guid artifactId, ITenantContextAccessor tenant,
            IDocumentRepository documents, CancellationToken ct) =>
        {
            var sourceId = await documents.FindPdfSourceArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
            if (sourceId is null) return Results.Ok(new { artifactId = (Guid?)null, name = (string?)null });
            var source = await documents.FindArtifactAsync(tenant.Current.TenantId, documentId, sourceId.Value, ct);
            return Results.Ok(new { artifactId = source?.ArtifactId, name = source?.OriginalFileName });
        }).AddEndpointFilter(new RepositoryDocumentPermissionFilter(RepositoryPermissionCodes.Read));
    }

    private static async Task<IResult> Prepare(Guid documentId, Guid artifactId, HttpContext http, string mode, int? page, CancellationToken ct)
    {
        var services = http.RequestServices;
        var tenant = services.GetRequiredService<ITenantContextAccessor>();
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, services.GetRequiredService<IIdentityResolver>(), ct);
        if (user is null) return Results.Unauthorized();
        var documents = services.GetRequiredService<IDocumentRepository>();
        var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
        if (document?.RoomId is not Guid roomId || !await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId,
            services.GetRequiredService<ISaasAdministrationRepository>(), services.GetRequiredService<DeploymentProfile>(), ct))
            return Results.Json(new { error = "RoomAccessDenied" }, statusCode: 403);
        var content = services.GetRequiredService<IDocumentContentService>();
        var artifact = await content.FindArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
        if (artifact is null) return Results.NotFound();
        if (!PdfCopyFormats.Supports(artifact.OriginalFileName)) return Results.Json(new { error = "PdfCopyUnsupported" }, statusCode: 415);
        if (artifact.PlaintextSizeBytes > PdfCopyConverter.MaximumBytes) return Results.Json(new { error = "SourcePreviewTooLarge", message = "Preview and conversion are limited to 64 MiB." }, statusCode: 413);
        var capabilities = services.GetRequiredService<IDocumentCapabilityService>();
        var sourceActions = await capabilities.ResolveAsync(new(tenant.Current.TenantId, roomId, artifact.OriginalFileName, artifact.MediaType, artifact.PlaintextSizeBytes, true), ct);
        if (!sourceActions.Actions.Preview.Allowed || ((mode is "pdf" or "options") && (!sourceActions.Actions.Edit.Allowed || !sourceActions.Actions.CreateVersion.Allowed)))
            return Results.Json(new { error = "PdfCopyDenied" }, statusCode: 403);
        if (mode is "pdf" or "options")
        {
            if (!services.GetRequiredService<IOfficePreviewConverter>().IsConfigured)
                return Results.Json(new { error = "SyncfusionLicenseNotConfigured" }, statusCode: 503);
            var pdfActions = await capabilities.ResolveAsync(new(tenant.Current.TenantId, roomId, "copy.pdf", "application/pdf", 0, true), ct);
            if (!pdfActions.Actions.Preview.Allowed || !pdfActions.Actions.Annotate.Allowed || !pdfActions.Actions.CreateVersion.Allowed)
                return Results.Json(new { error = "PdfCopyDenied" }, statusCode: 403);
            var room = await services.GetRequiredService<IRoomRepository>().FindAsync(tenant.Current.TenantId, roomId, ct);
            var route = await services.GetRequiredService<IViewerRoutingService>().RouteAsync(new(
                Guid.NewGuid(), tenant.Current.TenantId, room?.DeploymentId, roomId, documentId,
                document.CurrentVersionId ?? Guid.Empty, artifactId, "application/pdf", ".pdf",
                ViewerOperation.View, user.UserId, DateTimeOffset.UtcNow, 0, true), ct);
            if (!route.Allowed) return Results.Json(new { error = route.ReasonCode, message = route.FailureReason }, statusCode: 403);
            if (mode == "options") return Results.Ok(new { capabilities = pdfActions, route });
        }
        await PdfCopyConverter.Gate.WaitAsync(ct);
        try
        {
            await using var source = new MemoryStream();
            await content.CopyArtifactToAsync(artifact, source, ct); source.Position = 0;
            if (Path.GetExtension(artifact.OriginalFileName).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var safeSvg = NativeImagePreview.SanitizeSvg(source);
                source.SetLength(0); source.Write(safeSvg); source.Position = 0;
            }
            http.Response.Headers.CacheControl = "no-store";
            if (mode == "extract")
            {
                if (!EmailDocumentReader.Supports(artifact.OriginalFileName)) return Results.BadRequest(new { error = "EmailRequired" });
                if (!sourceActions.Actions.CreateVersion.Allowed) return Results.Json(new { error = "ExtractionDenied" }, statusCode: 403);
                if ((await documents.GetEmailAttachmentInfoAsync(tenant.Current.TenantId, documentId, artifactId, ct)).Extracted)
                    return Results.Conflict(new { error = "AttachmentsAlreadyExtracted", message = "These attachments have already been extracted." });
                using var expanded = await EmailUploadBatch.ExpandAsync(
                    [new DocumentArtifactUpload(source, artifact.OriginalFileName, artifact.MediaType, DocumentArtifactType.Original)], capabilities, tenant.Current.TenantId, roomId, ct);
                var attachments = expanded.Artifacts.Skip(1).Select(a => a with { EmailSourceOrdinal = null, EmailSourceArtifactId = artifactId }).ToArray();
                if (attachments.Length == 0) return Results.Ok(new { extracted = 0 });
                var manifest = await content.AddContentItemsAsync(documentId, new(tenant.Current.TenantId, roomId, documentId,
                    document.Name, "Extracted email attachments", user.UserId, attachments, document.FolderId), ct);
                await services.GetRequiredService<Contentverse.Modules.Audit.IAuditTrail>().AppendAsync(new(
                    Guid.NewGuid(), tenant.Current.TenantId, user.UserId, Contentverse.Modules.Audit.AuditAction.DocumentContentItemAdded,
                    "Document", documentId.ToString(), true, null, new Dictionary<string,string> { ["sourceArtifactId"] = artifactId.ToString(), ["attachmentCount"] = attachments.Length.ToString() }, DateTimeOffset.UtcNow), ct);
                return Results.Ok(new { extracted = attachments.Length, manifest });
            }
            return mode switch
            {
                "pdf" => Results.File(PdfCopyConverter.Convert(source, artifact.OriginalFileName), "application/pdf"),
                "page" => Results.File(PdfCopyConverter.Page(source, page ?? 1), "image/png"),
                _ => Results.Ok(PdfCopyConverter.Inspect(source, artifact.OriginalFileName))
            };
        }
        catch (Npgsql.PostgresException exception) when (mode == "extract" && exception.SqlState == "23505")
        {
            return Results.Conflict(new { error = "AttachmentsAlreadyExtracted", message = "These attachments have already been extracted. Refresh the file list." });
        }
        catch (ArgumentException exception) when (mode == "extract")
        {
            return Results.BadRequest(new { error = "AttachmentExtractionFailed", message = exception.Message });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger("PdfCopy").LogWarning("Source preparation failed for {ArtifactId}: {ErrorType}", artifactId, exception.GetType().Name);
            return Results.Json(new { error = "SourcePreparationFailed", message = "This file could not be prepared. It may exceed the page or image limits, be damaged, or use unsupported features. Download the original to open it locally." }, statusCode: 422);
        }
        finally { PdfCopyConverter.Gate.Release(); }
    }
}
