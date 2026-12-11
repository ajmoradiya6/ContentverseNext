using System.Security.Cryptography;
using System.Text;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace Contentverse.Api;

internal static class UnifiedDocumentWorkflowEndpoints
{
    public static void MapUnifiedDocumentWorkflowEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var read = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var modify = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Modify);
        var operations = app.MapGroup("/admin/workflow-runtime")
            .RequireAuthorizationIfKeycloak(configuration);
        var external = app.MapGroup("/api/public/workflow-requests")
            .RequireRateLimiting(FormPublicRateLimiting.PolicyName);
        external.AddEndpointFilter(async (context,next) => {
            context.HttpContext.Response.Headers.CacheControl="no-store";
            context.HttpContext.Response.Headers["Referrer-Policy"]="no-referrer";
            return await next(context);
        });

        external.MapPost("/{capability}/verify",async (string capability,IUnifiedDocumentWorkflowRepository workflowWork,CancellationToken ct) => {
            var value=await workflowWork.VerifyExternalRequestRecipientAsync(capability,ct);
            return value is null?Results.NotFound():Results.Ok(value);
        }).WithMetadata(new RequestSizeLimitAttribute(1024));

        external.MapGet("/{capability}", async (string capability,
            IUnifiedDocumentWorkflowRepository workflowWork, CancellationToken ct) =>
        {
            var value = await workflowWork.MarkExternalRequestViewedAsync(capability, ct);
            return value is null ? Results.NotFound() : Results.Ok(value);
        });

        external.MapPost("/{capability}/complete", async (string capability,
            CompleteExternalRequestRequest request, IUnifiedDocumentWorkflowRepository workflowWork,
            CancellationToken ct) =>
        {
            var value = await workflowWork.CompleteExternalRequestAsync(
                new(capability, request.IdempotencyKey, request.Values), ct);
            return value is null ? Results.NotFound() : Results.Ok(value);
        }).WithMetadata(new RequestSizeLimitAttribute(131_072));

        external.MapPost("/{capability}/evidence", async (string capability,
            Guid? requirementId, HttpRequest request, IUnifiedDocumentWorkflowRepository workflowWork,
            IDocumentContentService content, CancellationToken ct) =>
        {
            var upload = requirementId.HasValue
                ? await workflowWork.FindConfiguredExternalEvidenceUploadContextAsync(capability,requirementId.Value,ct)
                : await workflowWork.FindExternalEvidenceUploadContextAsync(capability,ct);
            if (upload is null) return Results.NotFound();
            if (!request.HasFormContentType)
                return Results.BadRequest(new { error = "MultipartFormRequired" });
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            var idempotencyKey = form["idempotencyKey"].ToString().Trim();
            if (file is null || file.Length <= 0)
                return Results.BadRequest(new { error = "EvidenceFileRequired" });
            if (idempotencyKey.Length is < 8 or > 200)
                return Results.BadRequest(new { error = "IdempotencyKeyRequired" });
            if (!requirementId.HasValue && upload.CurrentFileCount >= upload.MaximumFileCount)
                return Results.Conflict(new { error = "EvidenceFileLimitReached" });
            var mediaType = string.IsNullOrWhiteSpace(file.ContentType)
                ? "application/octet-stream" : file.ContentType.Trim();
            if (upload.AcceptedMediaTypes.Count > 0
                && !upload.AcceptedMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "EvidenceMediaTypeRejected" });
            var maximumBytes = Math.Min(upload.MaximumFileSizeBytes ?? 50L * 1024 * 1024,
                100L * 1024 * 1024);
            if (file.Length > maximumBytes)
                return Results.Json(new { error = "EvidenceFileTooLarge", maximumBytes },
                    statusCode: StatusCodes.Status413PayloadTooLarge);

            var contentItemId = StableExternalUploadId(capability, requirementId.HasValue ? $"{upload.EvidenceRequirementId:N}:{idempotencyKey}" : idempotencyKey);
            var item = await content.FindContentItemAsync(
                upload.TenantId, upload.DocumentId, contentItemId, ct);
            var linkedAtomically = false;
            if (requirementId.HasValue && item is not null)
            {
                var aggregate = await workflowWork.FindForDocumentAsync(upload.TenantId,upload.DocumentId,ct);
                if(aggregate?.EvidenceRequirements.FirstOrDefault(r=>r.EvidenceRequirementId==upload.EvidenceRequirementId)?.Files.Any(f=>f.ContentItemId==contentItemId && f.ItemVersionId==item.ContentItemVersionId)!=true)
                    return Results.Conflict(new {error="EvidenceRequirementChanged"});
                var replay=await workflowWork.FindExternalRequestAsync(capability,ct);
                return replay is null?Results.NotFound():Results.Ok(replay);
            }
            if (requirementId.HasValue && upload.CurrentFileCount>=upload.MaximumFileCount)
                return Results.Conflict(new {error="EvidenceFileLimitReached"});
            if (item is null)
            {
                await using var stream = file.OpenReadStream();
                try
                {
                    await content.AddContentItemAsync(upload.DocumentId, new(
                        upload.TenantId, upload.RoomId, upload.DocumentId, upload.DocumentName,
                        "Evidence supplied through a private Workflow request",
                        $"external:{upload.ExternalRequestId:N}",
                        [new(stream, Path.GetFileName(file.FileName), mediaType,
                            DocumentArtifactType.Original)], upload.FolderId, contentItemId,
                        EvidenceContentContext: new(upload.EvidenceRequirementId,
                            contentItemId, upload.ParticipantId,
                            WorkflowEvidenceArrivalChannel.ExternalRequest.ToString(),
                            upload.EvidenceRowVersion, upload.ExternalRequestId,
                            idempotencyKey)), ct);
                }
                catch (WorkflowEvidenceContentCommitException error)
                {
                    return error.Code switch
                    {
                        "EvidenceRequirementNotFound" => Results.NotFound(),
                        "EvidenceMediaTypeRejected" or "EvidenceFileTooLarge"
                            or "EvidenceParticipantInvalid" => Results.BadRequest(new { error = error.Code }),
                        _ => Results.Conflict(new { error = error.Code })
                    };
                }
                linkedAtomically = true;
                item = await content.FindContentItemAsync(
                    upload.TenantId, upload.DocumentId, contentItemId, ct)
                    ?? throw new InvalidOperationException(
                        "Uploaded evidence content item could not be loaded.");
            }
            if (!linkedAtomically) try
            {
                await workflowWork.LinkEvidenceFileAsync(new(
                    upload.TenantId, upload.DocumentId, upload.EvidenceRequirementId,
                    contentItemId, item.ContentItemVersionId, upload.ParticipantId,
                    WorkflowEvidenceArrivalChannel.ExternalRequest,
                    upload.EvidenceRowVersion, $"external:{upload.ExternalRequestId:N}", null), ct);
            }
            catch (UnifiedDocumentWorkflowConcurrencyException)
            {
                // The upload has a deterministic same-Document identity, but a requirement race
                // must not be mistaken for a successful evidence link. Prove an earlier replay
                // linked this exact immutable version or retry once against authoritative state.
                var aggregate = await workflowWork.FindForDocumentAsync(
                    upload.TenantId, upload.DocumentId, ct);
                var requirement = aggregate?.EvidenceRequirements.FirstOrDefault(value =>
                    value.EvidenceRequirementId == upload.EvidenceRequirementId);
                if (requirement is null)
                    return Results.Conflict(new { error = "EvidenceRequirementChanged" });
                var alreadyLinked = requirement.Files.Any(value =>
                    value.ContentItemId == contentItemId
                    && value.ItemVersionId == item.ContentItemVersionId);
                if (!alreadyLinked)
                {
                    if (requirement.Files.Count >= requirement.MaximumFileCount)
                        return Results.Conflict(new { error = "EvidenceFileLimitReached" });
                    try
                    {
                        await workflowWork.LinkEvidenceFileAsync(new(
                            upload.TenantId, upload.DocumentId,
                            upload.EvidenceRequirementId, contentItemId,
                            item.ContentItemVersionId, upload.ParticipantId,
                            WorkflowEvidenceArrivalChannel.ExternalRequest,
                            requirement.RowVersion,
                            $"external:{upload.ExternalRequestId:N}", null), ct);
                    }
                    catch (UnifiedDocumentWorkflowConcurrencyException)
                    {
                        return Results.Conflict(new { error = "EvidenceRequirementChanged" });
                    }
                }
            }
            var completed = linkedAtomically
                ? await workflowWork.FindExternalRequestAsync(capability, ct)
                : await workflowWork.CompleteExternalRequestAsync(
                    new(capability, idempotencyKey), ct);
            return completed is null ? Results.NotFound() : Results.Ok(completed);
        }).DisableAntiforgery()
          .WithMetadata(new RequestSizeLimitAttribute(101L * 1024 * 1024));

        operations.MapGet("/search-projection-health", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IUnifiedDocumentWorkflowRepository workflowWork, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await workflowWork.GetProjectionHealthAsync(
                tenant.Current.TenantId, ct));
        });

        operations.MapPost("/search-projections/{documentId:guid}/rebuild", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IUnifiedDocumentWorkflowRepository workflowWork, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await workflowWork.RebuildProjectionAsync(tenant.Current.TenantId, documentId, ct);
            return value is null ? Results.NotFound() : Results.Ok(value);
        });

        operations.MapPost("/evidence/{documentId:guid}/{evidenceRequirementId:guid}/{evidenceFileId:guid}/processing", async (
            Guid documentId, Guid evidenceRequirementId, Guid evidenceFileId,
            RecordEvidenceProcessingRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IUnifiedDocumentWorkflowRepository workflowWork,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(await workflowWork.RecordEvidenceProcessingAsync(new(
                tenant.Current.TenantId, documentId, evidenceRequirementId, evidenceFileId,
                request.MalwareScanState, request.ProcessingResults ?? new Dictionary<string, string>(),
                request.ProposedFields ?? new Dictionary<string, string>(),
                request.RowVersion, admin.User.UserId, request.NodeId), ct));
        });

        read.MapGet("/{documentId:guid}/workflow-work", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IUnifiedDocumentWorkflowRepository workflowWork,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            var value = await workflowWork.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            return value is null ? Results.NoContent() : Results.Ok(FilterPrivateParticipantData(value, access.User!));
        });

        read.MapGet("/{documentId:guid}/workflow-stage-fields", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IWorkflowRuntimeRepository runtime,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            var value = await runtime.FindStageBehaviorAsync(tenant.Current.TenantId, documentId, ct);
            if (value is null) return Results.NoContent();
            var roles = access.User!.Roles;
            return Results.Ok(value with
            {
                FieldPolicies = value.FieldPolicies.Select(policy =>
                {
                    var allowed = policy.AllowedRoles.Count == 0 || policy.AllowedRoles.Any(role =>
                        roles.Any(userRole => userRole.Equals(role, StringComparison.OrdinalIgnoreCase)));
                    return policy with
                    {
                        Visible = policy.Visible && allowed,
                        Editable = policy.Editable && allowed,
                        AllowedRoles = []
                    };
                }).ToArray()
            });
        });

        modify.MapPost("/{documentId:guid}/workflow-participants", async (
            Guid documentId, SaveParticipantRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            var value = await workflowWork.SaveParticipantAsync(ToCommand(null, documentId, request,
                tenant.Current.TenantId, access.User!.UserId), ct);
            return Results.Created($"/api/documents/{documentId}/workflow-participants/{value.ParticipantId}", value);
        });

        modify.MapPut("/{documentId:guid}/workflow-participants/{participantId:guid}", async (
            Guid documentId, Guid participantId, SaveParticipantRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            return Results.Ok(await workflowWork.SaveParticipantAsync(ToCommand(participantId,
                documentId, request, tenant.Current.TenantId, access.User!.UserId), ct));
        });

        modify.MapPost("/{documentId:guid}/workflow-evidence-requirements", async (
            Guid documentId, CreateEvidenceRequirementRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            var value = await workflowWork.CreateEvidenceRequirementAsync(new(
                tenant.Current.TenantId, documentId, request.WorkflowInstanceId, request.DefinitionNodeId,
                request.RequirementCode, request.Label, request.ResponsibleRoleCode,
                request.ResponsibleParticipantId, request.RequirementRuleJson, request.MinimumFileCount,
                request.MaximumFileCount, request.AcceptedMediaTypes ?? [], request.MaximumFileSizeBytes,
                request.DestinationJson, request.VerificationPolicyJson, request.ReminderPolicyJson,
                request.CorrectionPolicyJson, request.DueAt, access.User!.UserId), ct);
            return Results.Created($"/api/documents/{documentId}/workflow-evidence-requirements/{value.EvidenceRequirementId}", value);
        });

        modify.MapPost("/{documentId:guid}/workflow-evidence-requirements/{evidenceRequirementId:guid}/transition", async (
            Guid documentId, Guid evidenceRequirementId, TransitionEvidenceRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            var value = await workflowWork.TransitionEvidenceAsync(new(tenant.Current.TenantId,
                documentId, evidenceRequirementId, request.State, request.Reason, request.RowVersion,
                access.User!.UserId, request.NodeId), ct);
            return Results.Ok(value);
        });

        modify.MapPost("/{documentId:guid}/workflow-evidence-requirements/{evidenceRequirementId:guid}/files", async (
            Guid documentId, Guid evidenceRequirementId, LinkEvidenceFileRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            var value = await workflowWork.LinkEvidenceFileAsync(new(
                tenant.Current.TenantId, documentId, evidenceRequirementId,
                request.ContentItemId, request.ItemVersionId, request.SuppliedByParticipantId,
                request.ArrivalChannel, request.RowVersion, access.User!.UserId, request.NodeId), ct);
            return Results.Ok(value);
        });

        modify.MapPost("/{documentId:guid}/workflow-evidence-requirements/{evidenceRequirementId:guid}/files/{evidenceFileId:guid}/review", async (
            Guid documentId, Guid evidenceRequirementId, Guid evidenceFileId,
            ReviewEvidenceFileRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            return Results.Ok(await workflowWork.ReviewEvidenceFileAsync(new(
                tenant.Current.TenantId, documentId, evidenceRequirementId, evidenceFileId,
                request.ReviewState, request.Reason, request.RowVersion,
                access.User!.UserId, request.NodeId), ct));
        });

        modify.MapPost("/{documentId:guid}/workflow-external-requests", async (
            Guid documentId, CreateExternalRequestRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            var value = await workflowWork.CreateExternalRequestAsync(new(
                tenant.Current.TenantId, documentId, request.WorkflowInstanceId, request.NodeId,
                request.ParticipantId, request.EvidenceRequirementId, request.RequestKind,
                request.Channel, request.AllowedAction, request.RequestPayloadJson,
                request.MaximumReminders, request.MaximumCorrectionRounds, request.DueAt,
                request.ExpiresAt, request.NextReminderAt, request.IdempotencyKey,
                access.User!.UserId), ct);
            return Results.Created($"/api/documents/{documentId}/workflow-external-requests/{value.Request.ExternalRequestId}",
                new { value.Request, capability = value.CapabilityToken,
                    publicUrl = $"/external-request/{value.CapabilityToken}" });
        });

        modify.MapPost("/{documentId:guid}/workflow-external-requests/{externalRequestId:guid}/revoke", async (
            Guid documentId, Guid externalRequestId, RevokeExternalRequestRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IUnifiedDocumentWorkflowRepository workflowWork, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(documentId, tenant, identity, documents, saasAccess, deployment, ct);
            if (access.Error is not null) return access.Error;
            if (!CanManageParticipantData(access.User!)) return ParticipantManagementDenied();
            return Results.Ok(await workflowWork.RevokeExternalRequestAsync(new(
                tenant.Current.TenantId, documentId, externalRequestId, request.RowVersion,
                request.Reason, access.User!.UserId), ct));
        });
    }

    private static SaveWorkflowParticipantCommand ToCommand(Guid? participantId, Guid documentId,
        SaveParticipantRequest request, string tenantId, string actor) => new(
        participantId, tenantId, documentId, request.WorkflowInstanceId, request.RoleCode,
        request.RoleName, request.ParticipantType, request.DisplayName, request.OrganizationName,
        request.PreferredChannel, request.LanguageCode, request.TimeZoneId,
        request.VerificationStatus, request.ConsentStatus,
        request.CommunicationRestrictions ?? new Dictionary<string, string>(), request.Source,
        request.SourceReference, (request.ContactPoints ?? []).Select(point =>
            new SaveWorkflowParticipantContactPoint(point.ContactPointId, point.Channel,
                point.Label, point.Value, point.IsPrimary, point.VerificationStatus,
                point.RowVersion)).ToArray(), request.RowVersion, actor, request.NodeId);

    internal static UnifiedDocumentWorkflowWork FilterPrivateParticipantData(
        UnifiedDocumentWorkflowWork value, ApplicationUser user)
    {
        if (user.CanManageDocuments() || user.CanAdministerTenant()) return value;
        return value with
        {
            Participants = value.Participants.Select(participant => participant with
            {
                ContactPoints = [],
                CommunicationRestrictions = new Dictionary<string, string>(),
                SourceReference = null
            }).ToArray(),
            EvidenceRequirements = value.EvidenceRequirements.Select(requirement => requirement with
            {
                RequirementRuleJson = "{}",
                AcceptedMediaTypes = [],
                MaximumFileSizeBytes = null,
                DestinationJson = "{}",
                VerificationPolicyJson = "{}",
                ReminderPolicyJson = "{}",
                CorrectionPolicyJson = "{}",
                Files = requirement.Files.Select(file => file with
                {
                    ProcessingResults = new Dictionary<string, string>()
                }).ToArray()
            }).ToArray(),
            Communications = value.Communications.Select(delivery => delivery with
            {
                ProviderKey = string.Empty,
                TemplateKey = string.Empty,
                LastErrorCode = null
            }).ToArray()
        };
    }

    internal static bool CanManageParticipantData(ApplicationUser user)
        => user.CanManageDocuments() || user.CanAdministerTenant();

    private static IResult ParticipantManagementDenied()
        => Results.Json(new { error = "DocumentManagementRequired" },
            statusCode: StatusCodes.Status403Forbidden);

    private static async ValueTask<DocumentAccessResult> ResolveAccessAsync(Guid documentId,
        ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
        ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct)
    {
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
        if (user is null) return new(null, Results.Unauthorized());
        var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
        if (document?.RoomId is not Guid roomId) return new(null, Results.NotFound());
        if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
            return new(null, Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden));
        return new(user, null);
    }

    internal sealed record SaveParticipantContactPointRequest(Guid? ContactPointId,
        WorkflowCommunicationChannel Channel, string Label, string Value, bool IsPrimary,
        WorkflowParticipantVerificationStatus VerificationStatus, long? RowVersion);
    internal sealed record LinkEvidenceFileRequest(Guid ContentItemId, Guid ItemVersionId,
        Guid? SuppliedByParticipantId, WorkflowEvidenceArrivalChannel ArrivalChannel,
        long RowVersion, Guid? NodeId);
    internal sealed record SaveParticipantRequest(Guid? WorkflowInstanceId, string RoleCode,
        string RoleName, WorkflowParticipantType ParticipantType, string DisplayName,
        string? OrganizationName, WorkflowCommunicationChannel PreferredChannel,
        string? LanguageCode, string? TimeZoneId,
        WorkflowParticipantVerificationStatus VerificationStatus,
        WorkflowParticipantConsentStatus ConsentStatus,
        IReadOnlyDictionary<string, string>? CommunicationRestrictions,
        WorkflowParticipantSource Source, string? SourceReference,
        IReadOnlyList<SaveParticipantContactPointRequest>? ContactPoints,
        long? RowVersion, Guid? NodeId);
    internal sealed record CreateEvidenceRequirementRequest(Guid? WorkflowInstanceId,
        Guid? DefinitionNodeId, string RequirementCode, string Label,
        string? ResponsibleRoleCode, Guid? ResponsibleParticipantId,
        string RequirementRuleJson, int MinimumFileCount, int MaximumFileCount,
        IReadOnlyList<string>? AcceptedMediaTypes, long? MaximumFileSizeBytes,
        string DestinationJson, string VerificationPolicyJson, string ReminderPolicyJson,
        string CorrectionPolicyJson, DateTimeOffset? DueAt);
    internal sealed record TransitionEvidenceRequest(WorkflowEvidenceState State,
        string? Reason, long RowVersion, Guid? NodeId);
    internal sealed record RecordEvidenceProcessingRequest(
        WorkflowEvidenceMalwareScanState MalwareScanState,
        IReadOnlyDictionary<string, string>? ProcessingResults,
        IReadOnlyDictionary<string, string>? ProposedFields,
        long RowVersion, Guid? NodeId);
    internal sealed record ReviewEvidenceFileRequest(WorkflowEvidenceReviewState ReviewState,
        string Reason, long RowVersion, Guid? NodeId);
    internal sealed record CreateExternalRequestRequest(Guid WorkflowInstanceId, Guid NodeId,
        Guid ParticipantId, Guid? EvidenceRequirementId, WorkflowExternalRequestKind RequestKind,
        WorkflowCommunicationChannel Channel, string AllowedAction, string RequestPayloadJson,
        int MaximumReminders, int MaximumCorrectionRounds, DateTimeOffset? DueAt,
        DateTimeOffset ExpiresAt, DateTimeOffset? NextReminderAt, string IdempotencyKey);
    internal sealed record RevokeExternalRequestRequest(long RowVersion, string Reason);
    internal sealed record CompleteExternalRequestRequest(
        string IdempotencyKey,
        IReadOnlyDictionary<string, string?>? Values = null);
    private static Guid StableExternalUploadId(string capability, string idempotencyKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{capability}\n{idempotencyKey}"));
        Span<byte> value = stackalloc byte[16];
        bytes.AsSpan(0, 16).CopyTo(value);
        value[7] = (byte)((value[7] & 0x0f) | 0x50);
        value[8] = (byte)((value[8] & 0x3f) | 0x80);
        return new Guid(value);
    }
    private sealed record DocumentAccessResult(ApplicationUser? User, IResult? Error);
}
