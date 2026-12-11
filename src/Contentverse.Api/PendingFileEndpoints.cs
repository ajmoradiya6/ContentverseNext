using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Viewer;
using Contentverse.Thumbnailing;

namespace Contentverse.Api;

internal static class PendingFileEndpoints
{
    public static void MapPendingFileEndpoints(this WebApplication app, IConfiguration configuration)
    {
        app.MapPost("/api/documents/{documentId:guid}/pending-files/{mode}", async (
            Guid documentId, string mode, HttpContext http, ITenantContextAccessor tenant,
            IIdentityResolver identity, IDocumentRepository documents, IDocumentCapabilityService capabilities,
            IDocumentFormatCatalog formats, IOfficePreviewConverter office, ISaasAdministrationRepository access,
            DeploymentProfile deployment, IRoomRepository rooms, IViewerRoutingService routing, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId || !await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, ct))
                return Results.StatusCode(403);
            if (mode is not ("options" or "pdf-options" or "preview" or "page" or "pdf" or "export")) return Results.NotFound();
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            var metadataOnly = mode is "options" or "pdf-options" or "export";
            var length = file?.Length ?? (long.TryParse(form["size"], out var size) ? size : 0);
            var mediaType = file?.ContentType ?? form["mediaType"].ToString();
            if ((!metadataOnly && file is null) || length <= 0 || (!metadataOnly && length > PdfCopyConverter.MaximumBytes)) return Results.BadRequest(new { error = "InvalidPendingFile", message = "Preview requires a nonempty file of at most 64 MiB." });
            var name = Path.GetFileName(file?.FileName ?? form["name"].ToString());
            var actions = await capabilities.ResolveAsync(new(tenant.Current.TenantId, roomId, name, mediaType, length, true), ct);
            if (!actions.Actions.Store.Allowed || !actions.Actions.Preview.Allowed) return Results.StatusCode(403);
            var definition = formats.Resolve(name, mediaType);
            var handler = definition.Handler.ToString();
            var isPdfCopy = mode is "pdf" or "pdf-options";
            if ((isPdfCopy || mode == "export") && (!actions.Actions.Edit.Allowed || !actions.Actions.CreateVersion.Allowed)) return Results.StatusCode(403);
            if (isPdfCopy && !PdfCopyFormats.Supports(name)) return Results.StatusCode(415);
            if (isPdfCopy) {
                actions = await capabilities.ResolveAsync(new(tenant.Current.TenantId, roomId, "copy.pdf", "application/pdf", 0, true), ct);
                if (!actions.Actions.Preview.Allowed || !actions.Actions.Annotate.Allowed || !actions.Actions.CreateVersion.Allowed) return Results.StatusCode(403);
            }
            if (mode is "options" or "pdf-options") {
                var room = await rooms.FindAsync(tenant.Current.TenantId, roomId, ct);
                var route = await routing.RouteAsync(new(Guid.NewGuid(), tenant.Current.TenantId, room?.DeploymentId, roomId, documentId,
                    document.CurrentVersionId ?? Guid.Empty, Guid.Empty, isPdfCopy ? "application/pdf" : mediaType,
                    isPdfCopy ? ".pdf" : Path.GetExtension(name), ViewerOperation.View, user.UserId, DateTimeOffset.UtcNow, length, true) { IsTransient = true }, ct);
                return Results.Ok(new { capabilities = actions, route });
            }
            if ((isPdfCopy || mode == "export" || handler.StartsWith("Syncfusion") && handler != "SyncfusionPdf") && !office.IsConfigured) return Results.StatusCode(503);
            await PdfCopyConverter.Gate.WaitAsync(ct);
            try {
                if (mode == "export") {
                    if (handler is not ("SyncfusionDocument" or "SyncfusionSpreadsheet")) return Results.StatusCode(415);
                    using var model = JsonDocument.Parse(form["content"].ToString());
                    var result = SyncfusionOfficeExporter.Export(name, model.RootElement);
                    return Results.File(result.Bytes, result.MediaType, name);
                }
                await using var source = new MemoryStream();
                await file!.CopyToAsync(source, ct); source.Position = 0;
                if (mode == "pdf") return Results.File(PdfCopyConverter.Convert(source, name), "application/pdf");
                if (mode == "page") return Results.File(PdfCopyConverter.Page(source, int.TryParse(form["page"], out var page) ? page : 1), "image/png");
                if (handler is "SyncfusionDocument" or "SyncfusionSpreadsheet") {
                    var preview = await office.ConvertAsync(source, name, handler, ct);
                    return Results.Ok(preview with { CanEdit = actions.Actions.Edit.Allowed && actions.Actions.CreateVersion.Allowed });
                }
                if (Path.GetExtension(name).Equals(".svg", StringComparison.OrdinalIgnoreCase)) return Results.File(NativeImagePreview.SanitizeSvg(source), "image/svg+xml");
                if (PdfCopyFormats.Supports(name)) return Results.Ok(PdfCopyConverter.Inspect(source, name));
                return Results.StatusCode(415);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                app.Logger.LogWarning("Pending file {Mode} failed: {ErrorType}", mode, ex.GetType().Name);
                return Results.Json(new { error = "PendingFilePreparationFailed", message = "This pending file could not be prepared. The draft has not been saved." }, statusCode: 422);
            } finally { PdfCopyConverter.Gate.Release(); }
        }).RequireAuthorizationIfKeycloak(configuration).RequireDocumentEditLease().DisableAntiforgery()
          .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(140L * 1024 * 1024),
              new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { ValueLengthLimit = 128 * 1024 * 1024, MultipartBodyLengthLimit = 140L * 1024 * 1024 });
    }
}
