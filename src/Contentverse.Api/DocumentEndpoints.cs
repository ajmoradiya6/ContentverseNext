using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Viewer;
using Contentverse.Modules.Workflows;
using Contentverse.Thumbnailing;

namespace Contentverse.Api;

internal sealed record ReorderDocumentContentRequest(IReadOnlyList<Guid>? ContentItemIds);
internal sealed record RemoveDocumentContentRequest(IReadOnlyList<Guid>? ContentItemIds, string? Comment);
internal sealed record SelectedDocumentContentRequest(IReadOnlyList<Guid>? ContentItemIds);
internal sealed record RestoreDocumentVersionRequest(string? Comment);
internal sealed record AskDocumentQuestionRequest(string? Question);
internal sealed record UpdateDocumentMetadataRequest(
    long ExpectedDocumentRowVersion,
    IReadOnlyDictionary<string, JsonElement>? Values);
internal sealed record ArchiveEntrySummary(
    int Index,
    string Name,
    string Path,
    bool IsDirectory,
    long SizeBytes,
    long CompressedSizeBytes,
    bool HasSafePath);
internal sealed record ArchiveEntryPage(
    IReadOnlyList<ArchiveEntrySummary> Items,
    int Total,
    int Skip,
    int Take);

internal static class DocumentEndpoints
{
    public static void MapDocumentEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration);
        var createGroup = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Create);
        var readGroup = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var modifyGroup = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Modify);
        var editGroup = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireDocumentEditLease();
        var downloadGroup = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Download);

        group.MapGet("/formats", (IDocumentFormatCatalog formats) => Results.Ok(formats.List()));

        group.MapGet("/", async (Guid? roomId, bool? allRooms, string? search, int? skip, int? take,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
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
                if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                        tenant.Current.TenantId, roomId.Value, null, user,
                        RepositoryPermissionCodes.Browse, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);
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
                ct,
                RepositoryAuthorization.DocumentPrincipal(user));

            return Results.Ok(page);
        });

        createGroup.MapPost("/", async (HttpRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentContentService service, IAuditTrail audit, ISaasAdministrationRepository saasAccess,
            IRepositoryWorkspaceRepository workspace, IDocumentCapabilityService capabilities,
            IDocumentTypeRepository documentTypes, IWorkflowRepository workflows,
            IWorkflowRuntimeRepository workflowRuntime,
            DeploymentProfile deployment, ILoggerFactory loggerFactory, CancellationToken ct) =>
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
            var uploadCapabilities = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                tenant.Current.TenantId,
                roomId,
                file.FileName,
                file.ContentType,
                file.Length,
                true), ct);
            if (!uploadCapabilities.Actions.Store.Allowed)
                return CapabilityDenied(uploadCapabilities.Actions.Store);
            var documentTypeId = Guid.TryParse(form["documentTypeId"], out var parsedDocumentType)
                ? parsedDocumentType
                : (Guid?)null;
            if (documentTypeId is null)
                return Results.BadRequest(new { error = "DocumentTypeRequired", message = "Select a Document Type." });
            var documentType = (await documentTypes.ListAvailableAsync(
                    tenant.Current.TenantId, roomId.Value, ct))
                .FirstOrDefault(item => item.DocumentTypeId == documentTypeId.Value);
            if (documentType is null)
                return Results.BadRequest(new
                {
                    error = "DocumentTypeUnavailable",
                    message = "The selected Document Type is not active or available in this room."
                });
            var workflowChoice = form["workflowId"].ToString().Trim();
            if (string.IsNullOrWhiteSpace(workflowChoice))
                return Results.BadRequest(new
                {
                    error = "WorkflowSelectionRequired",
                    message = "Select an assigned workflow or choose No workflow."
                });
            CommitDocumentWorkflowSelection? workflowSelection = null;
            DocumentTypeWorkflowAssignment? selectedWorkflow = null;
            if (!string.Equals(workflowChoice, "none", StringComparison.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(workflowChoice, out var selectedWorkflowId))
                    return Results.BadRequest(new { error = "WorkflowSelectionInvalid" });
                selectedWorkflow = (await workflows.ListDocumentTypeAssignmentsAsync(
                        tenant.Current.TenantId, documentType.DocumentTypeId, ct))
                    .SingleOrDefault(item => item.WorkflowId == selectedWorkflowId);
                if (selectedWorkflow is null)
                    return Results.BadRequest(new
                    {
                        error = "WorkflowUnavailable",
                        message = "The selected workflow is no longer assigned to this Document Type."
                    });
                workflowSelection = new(selectedWorkflow.WorkflowId, selectedWorkflow.WorkflowVersionNumber);
            }
            if (documentType.MaximumDocumentSizeBytes is long maximumSize && file.Length > maximumSize)
                return Results.Json(new
                {
                    error = "DocumentTypeFileTooLarge",
                    message = $"This Document Type allows files up to {maximumSize} bytes."
                }, statusCode: StatusCodes.Status413PayloadTooLarge);
            var metadataInput = ParseMetadata(form["metadata"]);
            var metadata = DocumentMetadataValueValidator.Validate(documentType, metadataInput);
            var classification = new CommitDocumentClassification(
                documentType.DocumentTypeId,
                documentType.TypeCode,
                documentType.Name,
                documentType.RowVersion,
                metadata.Select(item => new CommitDocumentMetadataValue(
                    item.FieldId,
                    item.FieldKey,
                    item.Label,
                    item.FieldType.ToString(),
                    item.ValueJson,
                    item.IsSearchable,
                    item.IsSensitive,
                    item.UniquenessScope.ToString(),
                    item.UniquenessScope == DocumentFieldUniquenessScope.None || item.NormalizedValue is null
                        ? null
                        : Sha256(item.NormalizedValue))).ToArray());
            var folderId = Guid.TryParse(form["folderId"], out var parsedFolder) ? parsedFolder : (Guid?)null;
            if (folderId is Guid requestedFolder &&
                await workspace.FindFolderAsync(tenant.Current.TenantId, roomId.Value, requestedFolder, ct) is not { Status: "Active" })
                return Results.BadRequest(new { error = "FolderUnavailable" });
            var name = string.IsNullOrWhiteSpace(form["name"]) ? Path.GetFileName(file.FileName) : form["name"].ToString();
            await using var stream = file.OpenReadStream();
            using var expanded = await EmailUploadBatch.ExpandAsync(
                [new DocumentArtifactUpload(stream, Path.GetFileName(file.FileName), file.ContentType ?? "application/octet-stream", DocumentArtifactType.Original)], capabilities, tenant.Current.TenantId, roomId, ct);
            if (documentType.MaximumDocumentSizeBytes is long expandedMaximum && expanded.Artifacts.Sum(a => a.Content.Length) > expandedMaximum)
                return Results.Json(new { error = "DocumentTypeFileTooLarge", message = "Email and extracted attachments exceed this Document Type's size limit." }, statusCode: 413);
            var manifest = await service.CreateAsync(new CreateDocumentContentCommand(
                tenant.Current.TenantId, roomId, null, name, form["comment"], user.UserId,
                expanded.Artifacts,
                folderId, Classification: classification, WorkflowSelection: workflowSelection), ct);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentCreated, manifest, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.DocumentWorkflowSelected, "Document", manifest.Document.DocumentId.ToString(),
                true, null, new Dictionary<string, string>
                {
                    ["documentTypeId"] = documentType.DocumentTypeId.ToString(),
                    ["workflowId"] = selectedWorkflow?.WorkflowId.ToString() ?? "None",
                    ["workflowVersion"] = selectedWorkflow?.WorkflowVersionNumber.ToString() ?? "None",
                    ["triggerMode"] = selectedWorkflow?.TriggerMode.ToString() ?? "None"
                }, DateTimeOffset.UtcNow), ct);
            var startCommand = new StartDocumentWorkflowCommand(
                tenant.Current.TenantId,
                roomId.Value,
                manifest.Document.DocumentId,
                manifest.Document.Name,
                documentType.DocumentTypeId,
                user.UserId,
                WorkflowStartSource.DocumentCreated);
            if (workflowSelection is not null) try
            {
                await workflowRuntime.QueueDocumentCreatedStartAsync(startCommand, ct);
                await workflowRuntime.StartForDocumentAsync(startCommand, ct);
            }
            catch (Exception exception)
            {
                loggerFactory.CreateLogger("DocumentWorkflowTrigger").LogWarning(
                    exception,
                    "Immediate workflow trigger failed for document {DocumentId}; the durable start request will retry.",
                    manifest.Document.DocumentId);
            }
            return Results.Created($"/api/documents/{manifest.Document.DocumentId}", manifest);
        }).DisableAntiforgery();

        editGroup.MapPost("/{documentId:guid}/versions", async (Guid documentId, HttpRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentContentService service, IAuditTrail audit,
            IDocumentRepository documents, IDocumentCapabilityService capabilities,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var existing = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (existing?.RoomId is not Guid existingRoomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, existingRoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "FileRequired" });
            var uploadCapabilities = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                tenant.Current.TenantId,
                existingRoomId,
                file.FileName,
                file.ContentType,
                file.Length,
                true), ct);
            if (!uploadCapabilities.Actions.CreateVersion.Allowed)
                return CapabilityDenied(uploadCapabilities.Actions.CreateVersion);
            var contentItemId = Guid.TryParse(form["contentItemId"], out var parsedContentItem)
                ? parsedContentItem
                : (Guid?)null;
            await using var stream = file.OpenReadStream();
            var manifest = await service.AddVersionAsync(documentId, new CreateDocumentContentCommand(
                tenant.Current.TenantId, existing.RoomId, documentId,
                existing.Name,
                form["comment"], user.UserId,
                [new DocumentArtifactUpload(stream, Path.GetFileName(file.FileName), file.ContentType ?? "application/octet-stream", DocumentArtifactType.Original)],
                existing.FolderId,
                contentItemId), ct);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentVersionCreated, manifest, ct);
            return Results.Ok(manifest);
        }).DisableAntiforgery();

        modifyGroup.MapPut("/{documentId:guid}/metadata", async (
            Guid documentId, UpdateDocumentMetadataRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IDocumentTypeRepository documentTypes,
            IWorkflowRuntimeRepository workflowRuntime,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var manifest = await documents.GetManifestAsync(tenant.Current.TenantId, documentId, null, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (manifest.Classification is not { } classification)
                return Results.BadRequest(new { error = "DocumentTypeRequired" });
            if (request.ExpectedDocumentRowVersion <= 0)
                return Results.BadRequest(new { error = "DocumentRowVersionRequired" });
            if (request.Values is null || request.Values.Count > 200)
                return Results.BadRequest(new { error = "DocumentMetadataInvalid", message = "Submit at most 200 metadata values." });

            var definition = await documentTypes.FindAsync(
                tenant.Current.TenantId, classification.DocumentTypeId, ct);
            if (definition is null)
                return Results.BadRequest(new { error = "DocumentTypeUnavailable" });
            var stage = await workflowRuntime.FindStageBehaviorAsync(
                tenant.Current.TenantId, documentId, ct);
            var policies = (stage?.FieldPolicies ?? [])
                .ToDictionary(item => item.FieldKey, StringComparer.OrdinalIgnoreCase);
            var fields = definition.Fields.Where(item => !item.IsRetired).ToDictionary(
                item => item.FieldKey, StringComparer.OrdinalIgnoreCase);
            var unknown = request.Values.Keys.FirstOrDefault(key => !fields.ContainsKey(key));
            if (unknown is not null)
                throw new DocumentMetadataValidationException(
                    $"Metadata field '{unknown}' is not part of the selected Document Type.");

            foreach (var key in request.Values.Keys)
            {
                if (!policies.TryGetValue(key, out var policy)) continue;
                if (!policy.Visible || !policy.Editable)
                    return Results.Json(new { error = "WorkflowStageFieldReadOnly", fieldKey = key },
                        statusCode: StatusCodes.Status403Forbidden);
                if (!RoleAllowed(policy, user.Roles))
                    return Results.Json(new { error = "WorkflowStageFieldRoleRequired", fieldKey = key },
                        statusCode: StatusCodes.Status403Forbidden);
            }

            var merged = manifest.Classification.Metadata
                .Where(item => item.ValueJson is not null && fields.ContainsKey(item.FieldKey))
                .ToDictionary(item => item.FieldKey, item => item.ValueJson!, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in request.Values)
                merged[key] = value.GetRawText();
            foreach (var policy in policies.Values.Where(item => !string.IsNullOrWhiteSpace(item.DefaultValue)))
                if (fields.TryGetValue(policy.FieldKey, out var field) &&
                    (!merged.TryGetValue(policy.FieldKey, out var current) || IsEmptyMetadataJson(current)))
                    merged[policy.FieldKey] = StageDefaultToJson(field, policy.DefaultValue!);

            var validated = DocumentMetadataValueValidator.Validate(definition,
                merged.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray());
            var valuesByKey = validated.Where(item => item.ValueJson is not null)
                .ToDictionary(item => item.FieldKey, StringComparer.OrdinalIgnoreCase);
            foreach (var policy in policies.Values)
            {
                if (policy.Required && !valuesByKey.ContainsKey(policy.FieldKey))
                    throw new DocumentMetadataValidationException(
                        $"'{fields.GetValueOrDefault(policy.FieldKey)?.Label ?? policy.FieldKey}' is required in {stage!.StageName}.");
                if (!string.IsNullOrWhiteSpace(policy.ValidationPattern) &&
                    valuesByKey.TryGetValue(policy.FieldKey, out var candidate) &&
                    !MatchesStagePattern(MetadataText(candidate.ValueJson!), policy.ValidationPattern))
                    throw new DocumentMetadataValidationException(policy.ValidationMessage ??
                        $"'{candidate.Label}' is not valid in {stage!.StageName}.");
            }

            var mutableIds = definition.Fields.Where(item => !item.IsRetired &&
                item.FieldType != DocumentMetadataFieldType.AutoSequence).Select(item => item.FieldId).ToArray();
            var committed = validated.Where(item => item.ValueJson is not null &&
                item.FieldType != DocumentMetadataFieldType.AutoSequence).Select(item =>
                new CommitDocumentMetadataValue(item.FieldId, item.FieldKey, item.Label,
                    item.FieldType.ToString(), item.ValueJson, item.IsSearchable, item.IsSensitive,
                    item.UniquenessScope.ToString(), item.UniquenessScope == DocumentFieldUniquenessScope.None ||
                        item.NormalizedValue is null ? null : Sha256(item.NormalizedValue))).ToArray();
            var updated = await documents.UpdateMetadataAsync(new(
                tenant.Current.TenantId, documentId, definition.DocumentTypeId,
                request.ExpectedDocumentRowVersion, committed, mutableIds, user.UserId,
                stage?.WorkflowInstanceId, stage?.NodeId, stage?.StageName), ct);
            return Results.Ok(updated);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(131_072));

        editGroup.MapPost("/{documentId:guid}/versions/batch", async (
            Guid documentId,
            HttpRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            IDocumentCapabilityService capabilities,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var existing = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (existing?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var form = await request.ReadFormAsync(ct);
            var files = form.Files.GetFiles("files");
            var contentItemIds = form["contentItemId"]
                .Select(value => Guid.TryParse(value, out var parsed) ? parsed : Guid.Empty)
                .ToArray();
            if (!Guid.TryParse(form["baseDocumentVersionId"], out var baseDocumentVersionId))
                return Results.BadRequest(new { error = "BaseDocumentVersionRequired" });
            if (files.Count == 0 || files.Count > 100 || files.Count != contentItemIds.Length ||
                files.Any(file => file.Length == 0) || contentItemIds.Any(id => id == Guid.Empty) ||
                contentItemIds.Distinct().Count() != contentItemIds.Length)
                return Results.BadRequest(new { error = "InvalidChangedContentItems", maximumFiles = 100 });
            if (existing.CurrentVersionId != baseDocumentVersionId)
                return Results.Conflict(new
                {
                    error = "DocumentVersionChanged",
                    currentDocumentVersionId = existing.CurrentVersionId
                });

            foreach (var file in files)
            {
                var uploadCapabilities = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                    tenant.Current.TenantId, roomId, file.FileName, file.ContentType, file.Length, true), ct);
                if (!uploadCapabilities.Actions.CreateVersion.Allowed)
                    return CapabilityDenied(uploadCapabilities.Actions.CreateVersion);
            }

            // A source-to-PDF save must respect both the source policy and the PDF policy.
            for (var index = 0; index < files.Count; index++)
            {
                var current = await service.FindContentItemAsync(tenant.Current.TenantId, documentId, contentItemIds[index], ct);
                if (current is null) return Results.NotFound();
                if (!PdfCopyFormats.Supports(current.Name)) continue;
                var sourceActions = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                    tenant.Current.TenantId, roomId, current.Name, current.MediaType, current.SizeBytes, true), ct);
                if (!sourceActions.Actions.Edit.Allowed || !sourceActions.Actions.CreateVersion.Allowed)
                    return Results.Json(new { error = "PdfCopyDenied" }, statusCode: 403);
                if (!Path.GetExtension(files[index].FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(files[index].ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new { error = "PdfCopyRequired" }, statusCode: 415);
                if (files[index].Length > PdfCopyConverter.MaximumBytes)
                    return Results.Json(new { error = "PdfCopyTooLarge" }, statusCode: 413);
                try
                {
                    await using var validation = files[index].OpenReadStream();
                    using var pdf = new Syncfusion.Pdf.Parsing.PdfLoadedDocument(validation);
                    if (pdf.Pages.Count == 0) return Results.BadRequest(new { error = "EmptyPdfCopy" });
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return Results.Json(new { error = "InvalidPdfCopy" }, statusCode: 422);
                }
            }

            var streams = files.Select(file => file.OpenReadStream()).ToArray();
            try
            {
                var changes = files.Select((file, index) => new DocumentContentItemVersionUpload(
                    contentItemIds[index],
                    new DocumentArtifactUpload(streams[index], Path.GetFileName(file.FileName),
                        file.ContentType ?? "application/pdf", DocumentArtifactType.Original, Ordinal: index)))
                    .ToArray();
                var manifest = await service.AddContentItemVersionsAsync(documentId,
                    new CreateDocumentContentItemVersionsCommand(
                        tenant.Current.TenantId, roomId, existing.Name,
                        string.IsNullOrWhiteSpace(form["comment"])
                            ? $"Saved {files.Count} changed document {(files.Count == 1 ? "file" : "files")}"
                            : form["comment"].ToString(),
                        user.UserId, changes, baseDocumentVersionId, existing.FolderId), ct);
                await AuditAsync(audit, tenant.Current.TenantId, user.UserId,
                    AuditAction.DocumentVersionCreated, manifest, ct);
                return Results.Ok(manifest);
            }
            catch (InvalidOperationException exception) when (exception.Message == "DocumentVersionChanged")
            {
                return Results.Conflict(new { error = "DocumentVersionChanged" });
            }
            finally
            {
                foreach (var stream in streams) await stream.DisposeAsync();
            }
        }).DisableAntiforgery();

        editGroup.MapPost("/{documentId:guid}/content-items", async (
            Guid documentId,
            HttpRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            IDocumentCapabilityService capabilities,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var existing = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (existing?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { error = "FileRequired" });
            var uploadCapabilities = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                tenant.Current.TenantId,
                roomId,
                file.FileName,
                file.ContentType,
                file.Length,
                true), ct);
            if (!uploadCapabilities.Actions.Store.Allowed)
                return CapabilityDenied(uploadCapabilities.Actions.Store);

            var contentItemId = Guid.NewGuid();
            await using var stream = file.OpenReadStream();
            using var expanded = await EmailUploadBatch.ExpandAsync(
                [new DocumentArtifactUpload(stream, Path.GetFileName(file.FileName), file.ContentType ?? "application/octet-stream", DocumentArtifactType.Original)], capabilities, tenant.Current.TenantId, roomId, ct);
            var manifest = await service.AddContentItemAsync(documentId, new CreateDocumentContentCommand(
                tenant.Current.TenantId, roomId, documentId, existing.Name, form["comment"], user.UserId,
                expanded.Artifacts, existing.FolderId, contentItemId), ct);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentContentItemAdded, manifest, ct);
            var contentItem = await service.FindContentItemAsync(
                tenant.Current.TenantId, documentId, contentItemId, ct);
            if (contentItem is null)
                return Results.Problem("The committed content item could not be loaded.");
            return Results.Created(
                $"/api/documents/{documentId}/content-items/{contentItemId}",
                contentItem);
        }).DisableAntiforgery();

        editGroup.MapPost("/{documentId:guid}/content-items/batch", async (
            Guid documentId,
            HttpRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            IDocumentCapabilityService capabilities,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var existing = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (existing?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var form = await request.ReadFormAsync(ct);
            var files = form.Files.GetFiles("files");
            if (files.Count == 0 || files.Any(file => file.Length == 0))
                return Results.BadRequest(new { error = "FilesRequired" });
            if (files.Count > 500)
                return Results.BadRequest(new { error = "BatchTooLarge", maximumFiles = 500 });

            foreach (var file in files)
            {
                var uploadCapabilities = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                    tenant.Current.TenantId,
                    roomId,
                    file.FileName,
                    file.ContentType,
                    file.Length,
                    true), ct);
                if (!uploadCapabilities.Actions.Store.Allowed)
                    return CapabilityDenied(uploadCapabilities.Actions.Store);
            }

            using var expanded = await PendingFileUploadBatch.ExpandAsync(form, capabilities, tenant.Current.TenantId, roomId, ct);
            var comment = string.IsNullOrWhiteSpace(form["comment"])
                ? $"Added {files.Count} document {(files.Count == 1 ? "file" : "files")}"
                : form["comment"].ToString();
            var manifest = await service.AddContentItemsAsync(documentId, new CreateDocumentContentCommand(
                tenant.Current.TenantId,
                roomId,
                documentId,
                existing.Name,
                comment,
                user.UserId,
                expanded.Artifacts,
                existing.FolderId), ct);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentContentItemAdded, manifest, ct);
            return Results.Ok(manifest);
        }).DisableAntiforgery();

        readGroup.MapGet("/{documentId:guid}/content-items", async (
            Guid documentId,
            Guid? documentVersionId,
            string? search,
            int? afterOrdinal,
            Guid? afterId,
            int? take,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (afterOrdinal.HasValue != afterId.HasValue)
                return Results.BadRequest(new { error = "InvalidContentCursor" });

            var cursor = afterOrdinal is int ordinal && afterId is Guid itemId
                ? new DocumentContentCursor(ordinal, itemId)
                : null;
            return Results.Ok(await service.ListContentItemsAsync(
                tenant.Current.TenantId,
                documentId,
                documentVersionId,
                search,
                cursor,
                Math.Clamp(take ?? 40, 1, 100),
                ct));
        });

        readGroup.MapGet("/{documentId:guid}/content-items/{contentItemId:guid}", async (
            Guid documentId,
            Guid contentItemId,
            Guid? documentVersionId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var contentItem = documentVersionId is Guid versionId
                ? await service.FindContentItemAtVersionAsync(
                    tenant.Current.TenantId, documentId, contentItemId, versionId, ct)
                : await service.FindContentItemAsync(
                    tenant.Current.TenantId, documentId, contentItemId, ct);
            return contentItem is null ? Results.NotFound() : Results.Ok(contentItem);
        });

        readGroup.MapGet("/{documentId:guid}/content-items/{contentItemId:guid}/thumbnail", async (
            Guid documentId,
            Guid contentItemId,
            Guid? documentVersionId,
            HttpContext http,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IContentThumbnailArtifactRepository thumbnailArtifacts,
            IDocumentJobQueue jobQueue,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var contentItem = documentVersionId is Guid versionId
                ? await service.FindContentItemAtVersionAsync(
                    tenant.Current.TenantId, documentId, contentItemId, versionId, ct)
                : await service.FindContentItemAsync(
                    tenant.Current.TenantId, documentId, contentItemId, ct);
            if (contentItem is null) return Results.NotFound();

            var artifact = await service.FindArtifactAsync(
                tenant.Current.TenantId, documentId, contentItem.ArtifactId, ct);
            if (artifact is null) return Results.NotFound();

            var storedThumbnail = await thumbnailArtifacts.FindAsync(
                tenant.Current.TenantId,
                documentId,
                contentItem.ContentItemVersionId,
                ThumbnailGenerationJob.CurrentProfile,
                ct);
            if (storedThumbnail is not null)
            {
                await using var storedBytes = new MemoryStream((int)storedThumbnail.Artifact.PlaintextSizeBytes);
                await service.CopyArtifactToAsync(storedThumbnail.Artifact, storedBytes, ct);
                var storedResult = new ContentThumbnail(
                    storedBytes.ToArray(),
                    storedThumbnail.Artifact.MediaType,
                    $"\"cv-thumb-{contentItem.ContentItemVersionId:N}-{ThumbnailGenerationJob.CurrentProfile}\"");
                return ThumbnailResult(http, storedResult);
            }

            try
            {
                var targetObjectId = ThumbnailGenerationJob.TargetObjectId(contentItem.ContentItemVersionId);
                var targetObjectKey = DocumentObjectKey.Create(
                    tenant.Current.TenantId,
                    documentId,
                    contentItem.DocumentVersionId,
                    targetObjectId);
                await jobQueue.EnqueueAsync(ThumbnailGenerationJob.Create(
                    tenant.Current.TenantId,
                    user.UserId,
                    documentId,
                    contentItem.ContentItemId,
                    contentItem.ContentItemVersionId,
                    contentItem.DocumentVersionId,
                    contentItem.ArtifactId,
                    artifact.ObjectKey,
                    targetObjectKey,
                    contentItem.Name,
                    contentItem.MediaType,
                    DateTimeOffset.UtcNow), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Keep optional preview work off the interactive request even when the queue is unavailable.
            }

            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.RetryAfter = "3";
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });

        readGroup.MapGet("/{documentId:guid}/content-items/{contentItemId:guid}/versions", async (
            Guid documentId,
            Guid contentItemId,
            int? skip,
            int? take,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (await service.FindContentItemAsync(
                    tenant.Current.TenantId, documentId, contentItemId, ct) is null)
                return Results.NotFound();

            var page = await service.ListContentItemVersionsAsync(
                tenant.Current.TenantId,
                documentId,
                contentItemId,
                Math.Max(skip ?? 0, 0),
                Math.Clamp(take ?? 50, 1, 100),
                ct);
            await audit.AppendAsync(new AuditEvent(
                Guid.NewGuid(),
                tenant.Current.TenantId,
                user.UserId,
                AuditAction.DocumentContentItemVersionHistoryViewed,
                "DocumentContentItem",
                contentItemId.ToString(),
                true,
                null,
                new Dictionary<string, string> { ["documentId"] = documentId.ToString() },
                DateTimeOffset.UtcNow), ct);
            return Results.Ok(page);
        });

        editGroup.MapPost("/{documentId:guid}/content-items/{contentItemId:guid}/versions/{sourceItemVersionId:guid}/restore", async (
            Guid documentId,
            Guid contentItemId,
            Guid sourceItemVersionId,
            RestoreDocumentVersionRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            try
            {
                var manifest = await service.RestoreContentItemVersionAsync(
                    tenant.Current.TenantId,
                    documentId,
                    contentItemId,
                    sourceItemVersionId,
                    user.UserId,
                    request.Comment,
                    ct);
                await AuditRestoreAsync(
                    audit,
                    tenant.Current.TenantId,
                    user.UserId,
                    AuditAction.DocumentContentItemVersionRestored,
                    manifest,
                    sourceItemVersionId,
                    contentItemId,
                    ct);
                return Results.Ok(manifest);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        });

        editGroup.MapPost("/{documentId:guid}/content-items/reorder", async (
            Guid documentId,
            ReorderDocumentContentRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(
                    new { error = "RoomAccessDenied" },
                    statusCode: StatusCodes.Status403Forbidden);
            if (request.ContentItemIds is not { Count: >= 2 } ||
                request.ContentItemIds.Any(id => id == Guid.Empty) ||
                request.ContentItemIds.Distinct().Count() != request.ContentItemIds.Count)
                return Results.BadRequest(new { error = "InvalidContentItemOrder" });

            var manifest = await service.ReorderContentItemsAsync(
                tenant.Current.TenantId,
                documentId,
                request.ContentItemIds,
                user.UserId,
                ct);
            await AuditAsync(
                audit,
                tenant.Current.TenantId,
                user.UserId,
                AuditAction.DocumentContentItemsReordered,
                manifest,
                ct);
            return Results.Ok(manifest);
        });

        editGroup.MapPost("/{documentId:guid}/content-items/remove", async (
            Guid documentId,
            RemoveDocumentContentRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(
                    new { error = "RoomAccessDenied" },
                    statusCode: StatusCodes.Status403Forbidden);
            if (request.ContentItemIds is not { Count: > 0 } ||
                request.ContentItemIds.Any(id => id == Guid.Empty) ||
                request.ContentItemIds.Distinct().Count() != request.ContentItemIds.Count)
                return Results.BadRequest(new { error = "InvalidContentItemSelection" });

            try
            {
                var manifest = await service.RemoveContentItemsAsync(
                    tenant.Current.TenantId,
                    documentId,
                    request.ContentItemIds,
                    user.UserId,
                    request.Comment,
                    ct);
                await AuditAsync(
                    audit,
                    tenant.Current.TenantId,
                    user.UserId,
                    AuditAction.DocumentContentItemsRemoved,
                    manifest,
                    ct);
                return Results.Ok(manifest);
            }
            catch (InvalidOperationException exception)
            {
                var failure = ProjectContentItemRemovalFailure(exception);
                return Results.BadRequest(new { error = failure.Code, message = failure.Message });
            }
        });

        downloadGroup.MapPost("/{documentId:guid}/content-items/download", async (
            Guid documentId,
            SelectedDocumentContentRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (request.ContentItemIds is not { Count: > 0 } ||
                request.ContentItemIds.Any(id => id == Guid.Empty) ||
                request.ContentItemIds.Distinct().Count() != request.ContentItemIds.Count)
                return Results.BadRequest(new { error = "InvalidContentItemSelection" });

            var entries = new List<(string Name, ArtifactStorageLocator Artifact)>();
            foreach (var contentItemId in request.ContentItemIds)
            {
                var item = await service.FindContentItemAsync(
                    tenant.Current.TenantId, documentId, contentItemId, ct);
                if (item is null) return Results.NotFound();
                var artifact = await service.FindArtifactAsync(
                    tenant.Current.TenantId, documentId, item.ArtifactId, ct);
                if (artifact is null) return Results.NotFound();
                entries.Add((item.Name, artifact));
                await audit.AppendAsync(new AuditEvent(
                    Guid.NewGuid(),
                    tenant.Current.TenantId,
                    user.UserId,
                    AuditAction.DocumentArtifactDownloaded,
                    "DocumentArtifact",
                    artifact.ArtifactId.ToString(),
                    true,
                    null,
                    new Dictionary<string, string>
                    {
                        ["documentId"] = documentId.ToString(),
                        ["sha256"] = artifact.PlaintextSha256,
                        ["bulk"] = "true"
                    },
                    DateTimeOffset.UtcNow), ct);
            }
            return new ContentItemZipResult(service, entries, $"{document.Name}-files.zip");
        });

        readGroup.MapGet("/{documentId:guid}/versions", async (
            Guid documentId,
            int? skip,
            int? take,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var page = await service.ListVersionsAsync(
                tenant.Current.TenantId,
                documentId,
                Math.Max(skip ?? 0, 0),
                Math.Clamp(take ?? 50, 1, 100),
                ct);
            await audit.AppendAsync(new AuditEvent(
                Guid.NewGuid(),
                tenant.Current.TenantId,
                user.UserId,
                AuditAction.DocumentVersionHistoryViewed,
                "Document",
                documentId.ToString(),
                true,
                null,
                new Dictionary<string, string>(),
                DateTimeOffset.UtcNow), ct);
            return Results.Ok(page);
        });

        editGroup.MapPost("/{documentId:guid}/versions/{sourceVersionId:guid}/restore", async (
            Guid documentId,
            Guid sourceVersionId,
            RestoreDocumentVersionRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            try
            {
                var manifest = await service.RestoreVersionAsync(
                    tenant.Current.TenantId,
                    documentId,
                    sourceVersionId,
                    user.UserId,
                    request.Comment,
                    ct);
                await AuditRestoreAsync(
                    audit,
                    tenant.Current.TenantId,
                    user.UserId,
                    AuditAction.DocumentVersionRestored,
                    manifest,
                    sourceVersionId,
                    null,
                    ct);
                return Results.Ok(manifest);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        });

        readGroup.MapGet("/{documentId:guid}", async (Guid documentId, Guid? versionId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentContentService service, IAuditTrail audit,
            IWorkflowRuntimeRepository workflowRuntime, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            await AuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.DocumentManifestViewed, manifest, ct);
            if (manifest.Classification is { } classification)
            {
                var stage = await workflowRuntime.FindStageBehaviorAsync(tenant.Current.TenantId, documentId, ct);
                var policies = (stage?.FieldPolicies ?? []).ToDictionary(
                    item => item.FieldKey, StringComparer.OrdinalIgnoreCase);
                manifest = manifest with
                {
                    Classification = classification with
                    {
                        Metadata = classification.Metadata.Where(item =>
                                !policies.TryGetValue(item.FieldKey, out var policy) ||
                                policy.Visible && RoleAllowed(policy, user.Roles))
                            .Select(item => item.IsSensitive ? item with { ValueJson = null } : item)
                            .ToArray()
                    }
                };
            }
            return Results.Ok(manifest);
        });

        readGroup.MapGet("/{documentId:guid}/ai/index", async (
            Guid documentId, Guid? versionId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentContentService service, IDocumentSemanticIndexRepository semantic,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var status = await semantic.FindStatusAsync(tenant.Current.TenantId, documentId,
                manifest.Version.VersionId, ct);
            return Results.Ok(new
            {
                enabled = configuration.GetValue<bool>("CaptureAI:Enabled"),
                embeddingModelId = configuration["CaptureAI:EmbeddingModelId"] ?? "Qwen/Qwen3-Embedding-0.6B",
                status = status?.Status ?? "NotIndexed",
                chunkCount = status?.ChunkCount ?? 0,
                status?.ErrorCode,
                status?.ErrorMessage,
                status?.UpdatedAt,
                documentVersionId = manifest.Version.VersionId
            });
        });

        modifyGroup.MapPost("/{documentId:guid}/ai/index", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentContentService service, IDocumentFullTextRepository fullText,
            IDocumentSemanticIndexRepository semantic, IDocumentJobQueue jobs, IAuditTrail audit,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            if (!configuration.GetValue<bool>("CaptureAI:Enabled"))
                return Results.Conflict(new { error = "AiProviderDisabled" });
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, null, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var pages = await fullText.ReadPagesAsync(tenant.Current.TenantId, documentId, manifest.Version.VersionId, ct);
            if (!pages.Any(page => !string.IsNullOrWhiteSpace(page.Text)))
                return Results.Conflict(new { error = "DocumentTextUnavailable", message = "OCR or extracted page text is required before semantic indexing." });
            var modelId = configuration["CaptureAI:EmbeddingModelId"] ?? "Qwen/Qwen3-Embedding-0.6B";
            var existing = await semantic.FindStatusAsync(tenant.Current.TenantId, documentId, manifest.Version.VersionId, ct);
            if (existing?.Status is "Queued" or "Processing") return Results.Ok(existing);
            if (existing?.Status == "Ready" && existing.EmbeddingModelId == modelId) return Results.Ok(existing);
            var jobId = Guid.NewGuid();
            await semantic.MarkQueuedAsync(tenant.Current.TenantId, roomId, documentId, manifest.Version.VersionId, modelId, ct);
            await jobs.EnqueueAsync(new DocumentProcessingJob(jobId, tenant.Current.TenantId, user.UserId,
                DocumentJobType.BuildDocumentSemanticIndex, documentId.ToString("N"), null,
                new Dictionary<string, string>
                {
                    [DocumentAiJobMetadata.DocumentId] = documentId.ToString(),
                    [DocumentAiJobMetadata.VersionId] = manifest.Version.VersionId.ToString(),
                    [DocumentAiJobMetadata.RoomId] = roomId.ToString()
                }, DateTimeOffset.UtcNow, Priority: 180), ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                "document.semantic_index_requested", "Document", documentId.ToString(), true, null,
                new Dictionary<string, string> { ["versionId"] = manifest.Version.VersionId.ToString(), ["jobId"] = jobId.ToString() },
                DateTimeOffset.UtcNow), ct);
            return Results.Accepted(value: new { jobId, status = "Queued", documentVersionId = manifest.Version.VersionId });
        });

        readGroup.MapPost("/{documentId:guid}/ai/questions", async (
            Guid documentId, AskDocumentQuestionRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentContentService service,
            IDocumentSemanticIndexRepository semantic, IDocumentJobQueue jobs, IAuditTrail audit,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!configuration.GetValue<bool>("CaptureAI:Enabled"))
                return Results.Conflict(new { error = "AiProviderDisabled" });
            var question = request.Question?.Trim();
            if (string.IsNullOrWhiteSpace(question) || question.Length > 2000)
                return Results.BadRequest(new { error = "DocumentQuestionInvalid" });
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, null, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var modelId = configuration["CaptureAI:EmbeddingModelId"] ?? "Qwen/Qwen3-Embedding-0.6B";
            var index = await semantic.FindStatusAsync(tenant.Current.TenantId, documentId, manifest.Version.VersionId, ct);
            if (index?.Status != "Ready" || index.EmbeddingModelId != modelId)
                return Results.Conflict(new { error = "DocumentSemanticIndexNotReady" });
            var jobId = Guid.NewGuid();
            await jobs.EnqueueAsync(new DocumentProcessingJob(jobId, tenant.Current.TenantId, user.UserId,
                DocumentJobType.DocumentQuestionAnswer, documentId.ToString("N"), null,
                new Dictionary<string, string>
                {
                    [DocumentAiJobMetadata.DocumentId] = documentId.ToString(),
                    [DocumentAiJobMetadata.VersionId] = manifest.Version.VersionId.ToString(),
                    [DocumentAiJobMetadata.RoomId] = roomId.ToString(),
                    [DocumentAiJobMetadata.Question] = question
                }, DateTimeOffset.UtcNow, Priority: 100), ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                "document.ai_question_requested", "Document", documentId.ToString(), true, null,
                new Dictionary<string, string> { ["versionId"] = manifest.Version.VersionId.ToString(), ["jobId"] = jobId.ToString() },
                DateTimeOffset.UtcNow), ct);
            return Results.Accepted(value: new { jobId, status = "Queued" });
        });

        readGroup.MapGet("/{documentId:guid}/ai/questions/{jobId:guid}", async (
            Guid documentId, Guid jobId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentContentService service, IDocumentSemanticIndexRepository semantic,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var result = await semantic.FindAnswerJobAsync(tenant.Current.TenantId, jobId, ct);
            if (result is null || result.DocumentId != documentId) return Results.NotFound();
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, result.VersionId, ct);
            if (manifest?.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            return Results.Ok(result);
        });

        readGroup.MapGet("/{documentId:guid}/activity", async (
            Guid documentId,
            int? limit,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IAuditTrailReader audit,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, null, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var events = await audit.ListForDocumentAsync(
                tenant.Current.TenantId, documentId, limit ?? 100, ct);
            return Results.Ok(FilterDocumentActivity(events, user));
        });

        readGroup.MapGet("/{documentId:guid}/capabilities", async (
            Guid documentId,
            Guid? versionId,
            Guid? contentItemId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentCapabilityService capabilities,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var manifest = await service.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, ct);
            if (manifest is null) return Results.NotFound();
            if (manifest.Document.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var contentItem = contentItemId is Guid selectedContentItemId
                ? versionId is Guid selectedVersionId
                    ? await service.FindContentItemAtVersionAsync(
                        tenant.Current.TenantId, documentId, selectedContentItemId, selectedVersionId, ct)
                    : await service.FindContentItemAsync(
                        tenant.Current.TenantId, documentId, selectedContentItemId, ct)
                : null;
            if (contentItemId.HasValue && contentItem is null) return Results.NotFound();

            var original = contentItem is null
                ? manifest.Artifacts.FirstOrDefault(artifact =>
                        artifact.ArtifactType == DocumentArtifactType.Original)
                    ?? manifest.Artifacts.FirstOrDefault()
                : null;
            if (contentItem is null && original is null) return Results.NotFound();

            var decision = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                tenant.Current.TenantId,
                roomId,
                contentItem?.Name ?? original!.OriginalFileName,
                contentItem?.MediaType ?? original!.MediaType,
                contentItem?.SizeBytes ?? original!.SizeBytes,
                user.CanManageDocuments()), ct);
            return Results.Ok(decision);
        });

        downloadGroup.MapGet("/{documentId:guid}/artifacts/{artifactId:guid}/content", async (Guid documentId, Guid artifactId,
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

        readGroup.MapGet("/{documentId:guid}/artifacts/{artifactId:guid}/preview", async (
            Guid documentId,
            Guid artifactId,
            HttpContext http,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IContentThumbnailService thumbnails,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var artifact = await service.FindArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
            if (artifact is null) return Results.NotFound();

            await using var source = new MemoryStream(
                artifact.PlaintextSizeBytes <= int.MaxValue ? (int)artifact.PlaintextSizeBytes : 0);
            await service.CopyArtifactToAsync(artifact, source, ct);
            source.Position = 0;
            if (NativeImagePreview.MediaType(artifact.OriginalFileName) is string nativeType)
            {
                http.Response.Headers.CacheControl = "private, max-age=1800";
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
                http.Response.Headers.XContentTypeOptions = "nosniff";
                try
                {
                    var bytes = nativeType == "image/svg+xml" ? NativeImagePreview.SanitizeSvg(source) : source.ToArray();
                    return Results.Bytes(bytes, nativeType);
                }
                catch (Exception error) when (error is System.Xml.XmlException or InvalidDataException)
                {
                    return Results.UnprocessableEntity(new { error = "InvalidSvg", message = "This SVG could not be safely displayed." });
                }
            }            var preview = await thumbnails.RenderPreviewAsync(
                source,
                artifact.OriginalFileName,
                artifact.MediaType,
                $"document-{artifact.ArtifactId:N}-{artifact.PlaintextSha256}",
                ct);
            http.Response.Headers.ETag = preview.EntityTag;
            http.Response.Headers.CacheControl = "private, max-age=1800";
            return Results.Bytes(preview.Bytes, preview.ContentType);
        });

        readGroup.MapGet("/{documentId:guid}/artifacts/{artifactId:guid}/archive-entries", async (
            Guid documentId,
            Guid artifactId,
            int? skip,
            int? take,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDocumentContentService service,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId ||
                !await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var artifact = await service.FindArtifactAsync(tenant.Current.TenantId, documentId, artifactId, ct);
            if (artifact is null) return Results.NotFound();
            var mediaType = artifact.MediaType.Split(';', 2)[0].Trim().ToLowerInvariant();
            if (Path.GetExtension(artifact.OriginalFileName).ToLowerInvariant() != ".zip" &&
                mediaType is not "application/zip" and not "application/x-zip-compressed")
                return Results.BadRequest(new { error = "ArtifactIsNotZip" });
            if (artifact.PlaintextSizeBytes > 64L * 1024 * 1024)
                return Results.Json(new { error = "ArchivePreviewTooLarge" }, statusCode: StatusCodes.Status413PayloadTooLarge);

            await using var source = new MemoryStream((int)artifact.PlaintextSizeBytes);
            await service.CopyArtifactToAsync(artifact, source, ct);
            source.Position = 0;
            try
            {
                using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
                var normalizedSkip = Math.Max(skip ?? 0, 0);
                var normalizedTake = Math.Clamp(take ?? 100, 1, 200);
                var items = archive.Entries
                    .Select((entry, index) => new ArchiveEntrySummary(
                        index,
                        Path.GetFileName(entry.FullName.TrimEnd('/', '\\')),
                        entry.FullName.Replace('\\', '/'),
                        entry.FullName.EndsWith('/') || string.IsNullOrEmpty(entry.Name),
                        entry.Length,
                        entry.CompressedLength,
                        HasSafeArchivePath(entry.FullName)))
                    .Skip(normalizedSkip)
                    .Take(normalizedTake)
                    .ToArray();
                return Results.Ok(new ArchiveEntryPage(
                    items, archive.Entries.Count, normalizedSkip, normalizedTake));
            }
            catch (InvalidDataException)
            {
                return Results.BadRequest(new { error = "ArchiveIsInvalid" });
            }
        });
    }

    internal static async ValueTask<ApplicationUser?> ResolveActiveUserAsync(ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, ct);
        return resolved.IsAuthenticated && resolved.User is { IsActive: true } ? resolved.User : null;
    }

    internal static IReadOnlyList<AuditEventRecord> FilterDocumentActivity(
        IReadOnlyList<AuditEventRecord> events, ApplicationUser user)
    {
        var canManage = user.CanManageDocuments() || user.CanAdministerTenant();
        var safeMetadataKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "outcome", "state", "status", "nodeName", "workflowName", "workflowStageName"
        };
        return events.Select(value => value with
        {
            FailureReason = value.Succeeded ? null : "Operation failed.",
            Metadata = value.Metadata
                .Where(item => canManage
                    ? !IsPrivateActivityMetadataKey(item.Key)
                    : safeMetadataKeys.Contains(item.Key))
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase)
        }).ToArray();
    }

    private static bool IsPrivateActivityMetadataKey(string key)
    {
        var normalized = key.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        if (normalized.EndsWith("count", StringComparison.Ordinal)) return false;
        return normalized.Contains("token", StringComparison.Ordinal) ||
               normalized.Contains("secret", StringComparison.Ordinal) ||
               normalized.Contains("capability", StringComparison.Ordinal) ||
               normalized.Contains("email", StringComparison.Ordinal) ||
               normalized.Contains("phone", StringComparison.Ordinal) ||
               normalized.Contains("contact", StringComparison.Ordinal) ||
               normalized.Contains("recipient", StringComparison.Ordinal) ||
               normalized.Contains("payload", StringComparison.Ordinal) ||
               normalized.Contains("message", StringComparison.Ordinal) ||
               normalized.Contains("subject", StringComparison.Ordinal) ||
               normalized.Contains("body", StringComparison.Ordinal) ||
               normalized.Contains("propertyvalue", StringComparison.Ordinal) ||
               normalized.Contains("before", StringComparison.Ordinal) ||
               normalized.Contains("after", StringComparison.Ordinal) ||
               normalized.Contains("objectkey", StringComparison.Ordinal) ||
               normalized.Contains("encryptionkey", StringComparison.Ordinal) ||
               normalized.Contains("recordid", StringComparison.Ordinal) ||
               normalized.Contains("attachmentid", StringComparison.Ordinal) ||
               normalized.Contains("externalbatchid", StringComparison.Ordinal) ||
               normalized.Contains("externaldocumentid", StringComparison.Ordinal) ||
               normalized.Contains("sourcebatchid", StringComparison.Ordinal) ||
               normalized.Contains("sourcepath", StringComparison.Ordinal) ||
               normalized.Contains("relativepath", StringComparison.Ordinal);
    }

    private static (string Code, string Message) ProjectContentItemRemovalFailure(
        InvalidOperationException exception) => exception.Message switch
    {
        "Every selected file must be active and belong to this document." =>
            ("ContentItemSelectionUnavailable", "One or more selected files are no longer available."),
        "A document must retain at least one file. Delete the document instead." =>
            ("DocumentContentRequired", "A document must retain at least one file. Delete the document instead."),
        _ => ("ContentItemRemovalRejected", "The selected files could not be removed.")
    };

    private static async ValueTask<ApplicationUser?> ResolveDocumentManagerAsync(ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var user = await ResolveActiveUserAsync(tenant, identity, ct);
        return user is not null && user.CanManageDocuments() ? user : null;
    }

    internal static ValueTask AuditAsync(IAuditTrail audit, string tenantId, string userId, string action, DocumentManifest manifest, CancellationToken ct)
    {
        var metadata = new Dictionary<string, string>
        {
            ["versionId"] = manifest.Version.VersionId.ToString(),
            ["versionNumber"] = manifest.Version.VersionNumber.ToString(),
            ["artifactCount"] = manifest.Artifacts.Count.ToString()
        };
        if (manifest.Classification is { } classification)
        {
            metadata["documentTypeId"] = classification.DocumentTypeId.ToString();
            metadata["documentTypeCode"] = classification.DocumentTypeCode;
            metadata["documentTypeRowVersion"] = classification.DocumentTypeRowVersion.ToString();
            metadata["metadataFieldCount"] = classification.Metadata.Count.ToString();
        }
        return audit.AppendAsync(new AuditEvent(
            Guid.NewGuid(), tenantId, userId, action, "Document", manifest.Document.DocumentId.ToString(),
            true, null, metadata, DateTimeOffset.UtcNow), ct);
    }

    private static ValueTask AuditRestoreAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string action,
        DocumentManifest manifest,
        Guid sourceVersionId,
        Guid? contentItemId,
        CancellationToken ct)
    {
        var metadata = new Dictionary<string, string>
        {
            ["documentId"] = manifest.Document.DocumentId.ToString(),
            ["sourceVersionId"] = sourceVersionId.ToString(),
            ["newVersionId"] = manifest.Version.VersionId.ToString(),
            ["newVersionNumber"] = manifest.Version.VersionNumber.ToString()
        };
        if (contentItemId is Guid itemId)
            metadata["contentItemId"] = itemId.ToString();
        return audit.AppendAsync(new AuditEvent(
            Guid.NewGuid(),
            tenantId,
            userId,
            action,
            contentItemId.HasValue ? "DocumentContentItem" : "Document",
            contentItemId?.ToString() ?? manifest.Document.DocumentId.ToString(),
            true,
            null,
            metadata,
            DateTimeOffset.UtcNow), ct);
    }

    internal static IResult CapabilityDenied(DocumentCapabilityAction action) =>
        action.ReasonCode switch
        {
            "FileTooLarge" => Results.Json(new { error = action.ReasonCode }, statusCode: StatusCodes.Status413PayloadTooLarge),
            "FormatNotSupported" => Results.Json(new { error = action.ReasonCode }, statusCode: StatusCodes.Status415UnsupportedMediaType),
            _ => Results.Json(new { error = action.ReasonCode ?? "DocumentCapabilityDenied" }, statusCode: StatusCodes.Status403Forbidden)
        };

    internal static ValueTask<bool> CanAccessRoomAsync(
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

    private static IReadOnlyList<DocumentMetadataInput> ParseMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new DocumentMetadataValidationException("Document metadata must be a JSON object.");
            return document.RootElement.EnumerateObject()
                .Select(property => new DocumentMetadataInput(property.Name, property.Value.GetRawText()))
                .ToArray();
        }
        catch (JsonException)
        {
            throw new DocumentMetadataValidationException("Document metadata is not valid JSON.");
        }
    }

    private static bool RoleAllowed(
        WorkflowStageFieldPolicy policy,
        IReadOnlySet<string> roles) =>
        policy.AllowedRoles.Count == 0 || policy.AllowedRoles.Any(allowed =>
            roles.Any(role => role.Equals(allowed, StringComparison.OrdinalIgnoreCase)));

    private static bool IsEmptyMetadataJson(string json)
    {
        try
        {
            using var value = JsonDocument.Parse(json);
            return value.RootElement.ValueKind == JsonValueKind.Null ||
                value.RootElement.ValueKind == JsonValueKind.String &&
                    string.IsNullOrWhiteSpace(value.RootElement.GetString()) ||
                value.RootElement.ValueKind == JsonValueKind.Array &&
                    value.RootElement.GetArrayLength() == 0;
        }
        catch (JsonException) { return false; }
    }

    private static string StageDefaultToJson(
        DocumentMetadataFieldDefinition field,
        string value) => field.FieldType switch
        {
            DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency => value.Trim(),
            DocumentMetadataFieldType.Checkbox => value.Trim().ToLowerInvariant(),
            DocumentMetadataFieldType.MultiSelect => JsonSerializer.Serialize(
                value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            _ => JsonSerializer.Serialize(value.Trim())
        };

    private static string MetadataText(string json)
    {
        using var value = JsonDocument.Parse(json);
        return value.RootElement.ValueKind switch
        {
            JsonValueKind.String => value.RootElement.GetString() ?? string.Empty,
            JsonValueKind.Array => string.Join(',', value.RootElement.EnumerateArray().Select(item =>
                item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText())),
            _ => value.RootElement.GetRawText()
        };
    }

    private static bool MatchesStagePattern(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private static string Sha256(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static bool HasSafeArchivePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(normalized)) return false;
        return !normalized.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment is "." or "..");
    }

    private static IResult ThumbnailResult(HttpContext http, ContentThumbnail thumbnail)
    {
        if (http.Request.Headers.IfNoneMatch.Any(value =>
                string.Equals(value, thumbnail.EntityTag, StringComparison.Ordinal)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        http.Response.Headers.ETag = thumbnail.EntityTag;
        http.Response.Headers.CacheControl = "private, max-age=86400, immutable";
        http.Response.Headers.Vary = "Authorization, X-Contentverse-Tenant-Id";
        return Results.Bytes(thumbnail.Bytes, thumbnail.ContentType);
    }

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

    private sealed class ContentItemZipResult(
        IDocumentContentService service,
        IReadOnlyList<(string Name, ArtifactStorageLocator Artifact)> entries,
        string archiveName) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.ContentType = "application/zip";
            var safeName = Uri.EscapeDataString(Path.GetFileName(archiveName));
            httpContext.Response.Headers.ContentDisposition = $"attachment; filename*=UTF-8''{safeName}";
            httpContext.Response.Headers.CacheControl = "private, no-store";
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var archive = new ZipArchive(httpContext.Response.Body, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var (name, artifact) in entries)
            {
                var entryName = UniqueArchiveName(name, usedNames);
                var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                await using var destination = entry.Open();
                await service.CopyArtifactToAsync(artifact, destination, httpContext.RequestAborted);
            }
        }

        private static string UniqueArchiveName(string name, HashSet<string> usedNames)
        {
            var safeName = Path.GetFileName(name);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = "file";
            if (usedNames.Add(safeName)) return safeName;
            var extension = Path.GetExtension(safeName);
            var stem = Path.GetFileNameWithoutExtension(safeName);
            for (var suffix = 2; ; suffix++)
            {
                var candidate = $"{stem} ({suffix}){extension}";
                if (usedNames.Add(candidate)) return candidate;
            }
        }
    }
}
