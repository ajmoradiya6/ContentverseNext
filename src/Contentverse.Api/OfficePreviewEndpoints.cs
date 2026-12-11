using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Viewer;

namespace Contentverse.Api;

internal static class OfficePreviewEndpoints
{
    private const long DefaultMaximumPreviewBytes = 50L * 1024 * 1024;

    public static void MapOfficePreviewEndpoints(this WebApplication app, IConfiguration configuration)
    {
        app.MapPost("/api/documents/{documentId:guid}/artifacts/{artifactId:guid}/office-preview", async (
            Guid documentId,
            Guid artifactId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentRepository documents,
            IDocumentContentService content,
            IDocumentFormatCatalog formats,
            IDocumentCapabilityService capabilities,
            IOfficePreviewConverter converter,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();

            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId ||
                !await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var artifact = await content.FindArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
            if (artifact is null) return Results.NotFound();

            var definition = formats.Resolve(artifact.OriginalFileName, artifact.MediaType);
            if (definition.Handler is not (DocumentFormatHandler.SyncfusionDocument or
                DocumentFormatHandler.SyncfusionSpreadsheet))
                return Results.Json(new { error = "OfficePreviewUnsupported" }, statusCode: StatusCodes.Status415UnsupportedMediaType);

            if (!converter.IsConfigured)
                return Results.Json(new
                {
                    error = "SyncfusionLicenseNotConfigured",
                    message = "The server-side Syncfusion license is not configured."
                }, statusCode: StatusCodes.Status503ServiceUnavailable);

            var maximumBytes = configuration.GetValue<long?>("Viewer:Office:MaximumPreviewBytes")
                ?? DefaultMaximumPreviewBytes;
            if (artifact.PlaintextSizeBytes > maximumBytes)
                return Results.Json(new
                {
                    error = "OfficePreviewTooLarge",
                    message = $"Office preview is limited to {maximumBytes} bytes. Download remains available."
                }, statusCode: StatusCodes.Status413PayloadTooLarge);

            await using var source = new MemoryStream(
                artifact.PlaintextSizeBytes <= int.MaxValue ? (int)artifact.PlaintextSizeBytes : 0);
            await content.CopyArtifactToAsync(artifact, source, ct);
            source.Position = 0;

            try
            {
                var payload = await converter.ConvertAsync(
                    source,
                    artifact.OriginalFileName,
                    definition.Handler.ToString(),
                    ct);
                await audit.AppendAsync(new AuditEvent(
                    Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                    AuditAction.ViewerRouted, "DocumentArtifact", artifactId.ToString(), true, null,
                    new Dictionary<string, string>
                    {
                        ["documentId"] = documentId.ToString(),
                        ["provider"] = "Syncfusion",
                        ["handler"] = definition.Handler.ToString(),
                        ["operation"] = "OfficePreviewPrepared"
                    }, DateTimeOffset.UtcNow), ct);
                var actions = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                    tenant.Current.TenantId, roomId, artifact.OriginalFileName, artifact.MediaType,
                    artifact.PlaintextSizeBytes, true), ct);
                return Results.Ok(payload with { CanEdit = actions.Actions.Edit.Allowed && actions.Actions.CreateVersion.Allowed });
            }
            catch (NotSupportedException exception)
            {
                return Results.Json(new
                {
                    error = "OfficePreviewUnsupported",
                    message = exception.Message
                }, statusCode: StatusCodes.Status415UnsupportedMediaType);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                app.Logger.LogWarning(
                    "Office preview conversion failed for document {DocumentId}, artifact {ArtifactId} with {ErrorType}.",
                    documentId, artifactId, exception.GetType().Name);
                return Results.Json(new
                {
                    error = "OfficePreviewConversionFailed",
                    message = "The Office file could not be prepared for preview. Download remains available."
                }, statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }).RequireAuthorizationIfKeycloak(configuration)
          .AddEndpointFilter(new RepositoryDocumentPermissionFilter(RepositoryPermissionCodes.Read));

        app.MapPost("/api/documents/{documentId:guid}/artifacts/{artifactId:guid}/office-export", async (
            Guid documentId, Guid artifactId, OfficeExportRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IDocumentContentService content,
            IDocumentCapabilityService capabilities, IOfficePreviewConverter converter,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId ||
                !await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: 403);
            var artifact = await content.FindArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
            if (artifact is null) return Results.NotFound();
            if (!converter.IsConfigured)
                return Results.Json(new { error = "SyncfusionLicenseNotConfigured" }, statusCode: 503);
            if (!OfficeEditingFormats.Supports(artifact.OriginalFileName))
                return Results.Json(new { error = "OfficeExportUnsupported" }, statusCode: 415);
            var actions = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                tenant.Current.TenantId, roomId, artifact.OriginalFileName, artifact.MediaType,
                artifact.PlaintextSizeBytes, true), ct);
            if (!actions.Actions.Edit.Allowed || !actions.Actions.CreateVersion.Allowed)
                return Results.Json(new { error = "OfficeEditingDenied" }, statusCode: 403);
            try
            {
                var output = SyncfusionOfficeExporter.Export(artifact.OriginalFileName, request.Content);
                var maximumBytes = configuration.GetValue<long?>("Viewer:Office:MaximumPreviewBytes")
                    ?? DefaultMaximumPreviewBytes;
                if (output.Bytes.LongLength > maximumBytes)
                    return Results.Json(new { error = "OfficeExportTooLarge" }, statusCode: 413);
                return Results.File(output.Bytes, output.MediaType, Path.GetFileName(artifact.OriginalFileName));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                app.Logger.LogWarning("Office export failed for {DocumentId} with {ErrorType}.",
                    documentId, exception.GetType().Name);
                return Results.Json(new { error = "OfficeExportFailed", message = "The Office changes could not be exported. Your changes remain in the editor; try again." }, statusCode: 422);
            }
        }).RequireAuthorizationIfKeycloak(configuration)
          .RequireDocumentEditLease()
          .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(
              configuration.GetValue<long?>("Viewer:Office:MaximumPreviewBytes") ?? DefaultMaximumPreviewBytes));
    }
}
