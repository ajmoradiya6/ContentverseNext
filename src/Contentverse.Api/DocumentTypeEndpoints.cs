using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace Contentverse.Api;

internal static class DocumentTypeEndpoints
{
    public static void MapDocumentTypeEndpoints(this WebApplication app, IConfiguration configuration)
    {
        app.MapGet("/api/document-types", async (
            Guid roomId,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            [FromServices] IWorkflowRepository workflows,
            [FromServices] ISaasAdministrationRepository saasAccess,
            [FromServices] DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var definitions = await repository.ListAvailableAsync(tenant.Current.TenantId, roomId, ct);
            var results = await Task.WhenAll(definitions.Select(async definition =>
            {
                var assignedWorkflows = await workflows.ListDocumentTypeAssignmentsAsync(
                    tenant.Current.TenantId, definition.DocumentTypeId, ct);
                return new
                {
                    definition.DocumentTypeId,
                    definition.TypeCode,
                    definition.Name,
                    definition.Description,
                    definition.IconKey,
                    definition.NamingPattern,
                    definition.AllowMultipleFiles,
                    definition.MaximumDocumentSizeBytes,
                    definition.RowVersion,
                    Workflows = assignedWorkflows,
                    Fields = definition.Fields
                        .Where(field => !field.IsRetired)
                        .OrderBy(field => field.Ordinal)
                        .Select(field => new
                        {
                            field.FieldId,
                            field.FieldKey,
                            field.Label,
                            field.FieldType,
                            field.Ordinal,
                            field.IsRequired,
                            field.IsSearchable,
                            field.IsSensitive,
                            field.UniquenessScope,
                            DefaultValue = field.IsSensitive ? null : field.DefaultValue,
                            field.Options,
                            field.HelpText
                        })
                };
            }));
            return Results.Ok(results);
        }).RequireAuthorizationIfKeycloak(configuration);

        var group = app.MapGroup("/admin/document-types")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("", async (
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/{documentTypeId:guid}", async (
            Guid documentTypeId,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var definition = await repository.FindAsync(tenant.Current.TenantId, documentTypeId, ct);
            return definition is null ? Results.NotFound() : Results.Ok(definition);
        });

        group.MapPost("/{documentTypeId:guid}/naming-preview", async (
            Guid documentTypeId,
            [FromBody] DocumentNamingPreviewRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var definition = await repository.FindAsync(tenant.Current.TenantId, documentTypeId, ct);
            if (definition is null) return Results.NotFound();

            var values = (request.Values ?? new Dictionary<string, JsonElement>())
                .ToDictionary(pair => pair.Key, pair => (object?)pair.Value, StringComparer.OrdinalIgnoreCase);
            values["submissionReference"] = string.IsNullOrWhiteSpace(request.SubmissionReference)
                ? "FRM-2026-000001"
                : request.SubmissionReference.Trim();
            values["submittedDate"] = request.SubmittedDate ?? DateTimeOffset.UtcNow;
            values["documentTypeCode"] = definition.TypeCode;
            var result = DocumentNamingPolicy.Resolve(
                definition.NamingPattern,
                values,
                definition.Fields.Where(field => !field.IsRetired).Select(field => field.FieldKey).ToArray(),
                required: true);
            return Results.Ok(result);
        });

        group.MapPost("", async (
            [FromBody] SaveDocumentTypeDraftRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveDraftAsync(
                request.ToCommand(null, tenant.Current.TenantId, admin.User.UserId), ct);
            return Results.Created($"/admin/document-types/{saved.DocumentTypeId}", saved);
        });

        group.MapPut("/{documentTypeId:guid}/draft", async (
            Guid documentTypeId,
            [FromBody] SaveDocumentTypeDraftRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var before = await repository.FindAsync(tenant.Current.TenantId, documentTypeId, ct);
            if (before is null) return Results.NotFound();
            var saved = await repository.SaveDraftAsync(
                request.ToCommand(documentTypeId, tenant.Current.TenantId, admin.User.UserId), ct);
            return Results.Ok(saved);
        });

        group.MapPost("/{documentTypeId:guid}/activate", async (
            Guid documentTypeId,
            [FromBody] DocumentTypeLifecycleRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var before = await repository.FindAsync(tenant.Current.TenantId, documentTypeId, ct);
            if (before is null) return Results.NotFound();
            var saved = await repository.ActivateAsync(
                tenant.Current.TenantId, documentTypeId, request.RowVersion, admin.User.UserId, ct);
            return Results.Ok(saved);
        });

        group.MapPost("/{documentTypeId:guid}/archive", async (
            Guid documentTypeId,
            [FromBody] DocumentTypeLifecycleRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IDocumentTypeRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var before = await repository.FindAsync(tenant.Current.TenantId, documentTypeId, ct);
            if (before is null) return Results.NotFound();
            var saved = await repository.ArchiveAsync(
                tenant.Current.TenantId, documentTypeId, request.RowVersion, admin.User.UserId, ct);
            return Results.Ok(saved);
        });
    }

    internal sealed record SaveDocumentTypeDraftRequest(
        string TypeCode,
        string Name,
        string? Description,
        string? IconKey,
        DocumentTypeRoomScope RoomScope,
        string? NamingPattern,
        bool AllowMultipleFiles,
        long? MaximumDocumentSizeBytes,
        Guid? DefaultWorkflowId,
        IReadOnlyList<Guid>? RoomIds,
        IReadOnlyList<SaveDocumentMetadataFieldRequest>? Fields,
        long? RowVersion)
    {
        public SaveDocumentTypeDraftCommand ToCommand(
            Guid? documentTypeId,
            string tenantId,
            string changedBy) =>
            new(
                documentTypeId,
                tenantId,
                TypeCode,
                Name,
                Description,
                IconKey,
                RoomScope,
                NamingPattern,
                AllowMultipleFiles,
                MaximumDocumentSizeBytes,
                DefaultWorkflowId,
                RoomIds,
                Fields?.Select((field, index) => field.ToCommand(index)).ToArray(),
                RowVersion,
                changedBy);
    }

    internal sealed record SaveDocumentMetadataFieldRequest(
        Guid? FieldId,
        string FieldKey,
        string Label,
        DocumentMetadataFieldType FieldType,
        int? Ordinal,
        bool IsRequired,
        bool IsSearchable,
        bool IsSensitive,
        DocumentFieldUniquenessScope UniquenessScope,
        string? DefaultValue,
        IReadOnlyList<string>? Options,
        string? HelpText,
        bool IsRetired)
    {
        public SaveDocumentMetadataFieldCommand ToCommand(int fallbackOrdinal) =>
            new(
                FieldId,
                FieldKey,
                Label,
                FieldType,
                Ordinal ?? fallbackOrdinal,
                IsRequired,
                IsSearchable,
                IsSensitive,
                UniquenessScope,
                DefaultValue,
                Options,
                HelpText,
                IsRetired);
    }

    internal sealed record DocumentTypeLifecycleRequest(long RowVersion);

    internal sealed record DocumentNamingPreviewRequest(
        IReadOnlyDictionary<string, JsonElement>? Values,
        string? SubmissionReference,
        DateTimeOffset? SubmittedDate);
}
