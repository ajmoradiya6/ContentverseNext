using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using System.Text.Json;

namespace Contentverse.Api;

internal static class RepositoryWorkspaceEndpoints
{
    public static void MapRepositoryWorkspaceEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/repository").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/workspace", async (
            Guid roomId,
            Guid? folderId,
            string? search,
            string? customFieldIds,
            string? sortKey,
            string? sortDirection,
            bool? includeArchived,
            int? skip,
            int? take,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, roomId, folderId, user, RepositoryPermissionCodes.Browse, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);

            if (folderId is Guid requestedFolder &&
                await repository.FindFolderAsync(tenant.Current.TenantId, roomId, requestedFolder, ct) is null)
                return Results.NotFound(new { error = "FolderNotFound" });

            var page = await repository.ListAsync(
                tenant.Current.TenantId,
                roomId,
                folderId,
                search,
                includeArchived is true,
                Math.Max(skip ?? 0, 0),
                Math.Clamp(take ?? 50, 1, 100),
                ct,
                ParseFieldIds(customFieldIds),
                sortKey,
                string.Equals(sortDirection, "desc", StringComparison.OrdinalIgnoreCase),
                RepositoryAuthorization.DocumentPrincipal(user));
            return Results.Ok(page);
        });

        group.MapGet("/column-fields", async (
            Guid roomId,
            string? search,
            string? includeFieldIds,
            int? skip,
            int? take,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, roomId, null, user, RepositoryPermissionCodes.Browse, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);
            return Results.Ok(await repository.ListColumnFieldsAsync(
                tenant.Current.TenantId, roomId, search, Math.Max(skip ?? 0, 0),
                Math.Clamp(take ?? 200, 1, 500), ParseFieldIds(includeFieldIds), ct));
        });

        group.MapGet("/list-layout", async (
            Guid roomId,
            Guid? folderId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct)) return RoomAccessDenied();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, roomId, folderId, user, RepositoryPermissionCodes.Browse, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);
            if (folderId is Guid requestedFolder &&
                await repository.FindFolderAsync(tenant.Current.TenantId, roomId, requestedFolder, ct) is null)
                return Results.NotFound(new { error = "FolderNotFound" });
            return Results.Ok(await repository.ResolveListLayoutAsync(
                tenant.Current.TenantId, userId, roomId, folderId, ct));
        });

        group.MapPut("/list-layout", async (
            SaveListLayoutRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            IUserNotificationPublisher notificationPublisher,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct)) return RoomAccessDenied();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, request.FolderId, user, RepositoryPermissionCodes.Browse, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);
            RepositoryFolderRecord? layoutFolder = null;
            if (request.FolderId is Guid requestedFolder)
            {
                layoutFolder = await repository.FindFolderAsync(tenant.Current.TenantId, request.RoomId, requestedFolder, ct);
                if (layoutFolder is null) return Results.NotFound(new { error = "FolderNotFound" });
            }
            try
            {
                var previous = await repository.ResolveListLayoutAsync(
                    tenant.Current.TenantId, userId, request.RoomId, request.FolderId, ct);
                var previousCustomColumns = ExtractCustomColumnKeys(previous.Layout);
                var nextCustomColumns = ExtractCustomColumnKeys(request.Layout);
                var result = await repository.SaveListLayoutAsync(
                    tenant.Current.TenantId, userId, request.RoomId, request.FolderId,
                    request.Layout, request.ExpectedVersion, user.UserId, ct);
                if (result is not null && !previousCustomColumns.SetEquals(nextCustomColumns))
                {
                    var addedCount = nextCustomColumns.Except(previousCustomColumns).Count();
                    var removedCount = previousCustomColumns.Except(nextCustomColumns).Count();
                    var scopeName = layoutFolder?.Name;
                    if (scopeName is null)
                    {
                        var rooms = await saasAccess.GetRoomOverviewAsync(tenant.Current.TenantId, ct);
                        scopeName = rooms.Rooms.FirstOrDefault(room => room.RoomId == request.RoomId)?.DisplayName ?? "Room";
                    }
                    await TryPublishLayoutNotificationAsync(app.Logger, notificationPublisher, new(
                        tenant.Current.TenantId, user.UserId, request.RoomId,
                        "RepositoryCustomColumnsChanged", layoutFolder is null ? "RepositoryRoom" : "RepositoryFolder",
                        (layoutFolder?.FolderId ?? request.RoomId).ToString(), UserNotificationSeverity.Info,
                        $"{scopeName} columns updated", CustomColumnChangeMessage(scopeName, addedCount, removedCount),
                        layoutFolder is null
                            ? $"/documents?roomId={request.RoomId}"
                            : $"/documents?roomId={request.RoomId}&folder={layoutFolder.FolderId}",
                        false, $"repository-layout:{request.OperationId ?? Guid.NewGuid()}", user.UserId), ct);
                }
                return result is null
                    ? Results.Conflict(new { error = "ListLayoutChanged", message = "The layout changed in another session. Refresh and try again." })
                    : Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidListLayout", message = exception.Message });
            }
        });

        group.MapDelete("/list-layout", async (
            Guid roomId,
            Guid? folderId,
            long expectedVersion,
            Guid? operationId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            IUserNotificationPublisher notificationPublisher,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct)) return RoomAccessDenied();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, roomId, folderId, user, RepositoryPermissionCodes.Browse, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);
            RepositoryFolderRecord? layoutFolder = null;
            if (folderId is Guid requestedFolder)
            {
                layoutFolder = await repository.FindFolderAsync(tenant.Current.TenantId, roomId, requestedFolder, ct);
                if (layoutFolder is null) return Results.NotFound(new { error = "FolderNotFound" });
            }
            var result = await repository.ResetListLayoutAsync(
                tenant.Current.TenantId, userId, roomId, folderId, expectedVersion, ct);
            if (result is not null && layoutFolder is not null)
                await TryPublishLayoutNotificationAsync(app.Logger, notificationPublisher, new(
                    tenant.Current.TenantId, user.UserId, roomId,
                    "RepositoryLayoutInherited", "RepositoryFolder", layoutFolder.FolderId.ToString(),
                    UserNotificationSeverity.Info, $"{layoutFolder.Name} layout restored",
                    $"{layoutFolder.Name} now uses its parent layout.",
                    $"/documents?roomId={roomId}&folder={layoutFolder.FolderId}", false,
                    $"repository-layout:{operationId ?? Guid.NewGuid()}", user.UserId), ct);
            return result is null
                ? Results.Conflict(new { error = "ListLayoutChanged", message = "The layout changed in another session. Refresh and try again." })
                : Results.Ok(result);
        });

        group.MapGet("/folders", async (
            Guid roomId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            var folders = await repository.ListFolderOptionsAsync(tenant.Current.TenantId, roomId, ct);
            var visible = await repositoryPermissions.FilterFoldersAsync(
                tenant.Current.TenantId, roomId, folders.Select(value => value.FolderId).ToArray(),
                RepositoryAuthorization.Principal(user), RepositoryPermissionCodes.Browse, ct);
            return Results.Ok(folders.Where(value => visible.Contains(value.FolderId)).ToArray());
        });

        group.MapPost("/folders", async (
            CreateFolderRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, request.ParentFolderId, user,
                    RepositoryPermissionCodes.Create, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Create);
            if (request.ParentFolderId is Guid parentId &&
                await repository.FindFolderAsync(tenant.Current.TenantId, request.RoomId, parentId, ct) is not { Status: "Active" })
                return Results.BadRequest(new { error = "ParentFolderUnavailable" });

            try
            {
                var folder = await repository.CreateFolderAsync(new CreateRepositoryFolderCommand(
                    tenant.Current.TenantId, request.RoomId, request.ParentFolderId, request.Name, user.UserId), ct);
                await AppendAuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.RepositoryFolderCreated,
                    folder.FolderId, new Dictionary<string, string>
                    {
                        ["roomId"] = request.RoomId.ToString(),
                        ["name"] = folder.Name
                    }, ct);
                return Results.Created($"/api/repository/folders/{folder.FolderId}", folder);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidFolder", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "FolderConflict", message = exception.Message });
            }
        });

        group.MapPut("/folders/{folderId:guid}", async (
            Guid folderId,
            RenameFolderRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, folderId, user,
                    RepositoryPermissionCodes.Modify, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Modify);

            try
            {
                var folder = await repository.RenameFolderAsync(new RenameRepositoryFolderCommand(
                    tenant.Current.TenantId, request.RoomId, folderId, request.Name, request.RowVersion), ct);
                if (folder is null) return Results.Conflict(new { error = "FolderChanged", message = "Refresh and try again." });
                await AppendAuditAsync(audit, tenant.Current.TenantId, user.UserId, AuditAction.RepositoryFolderRenamed,
                    folderId, new Dictionary<string, string>
                    {
                        ["roomId"] = request.RoomId.ToString(),
                        ["name"] = folder.Name
                    }, ct);
                return Results.Ok(folder);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidFolder", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "FolderConflict", message = exception.Message });
            }
        });

        group.MapPost("/folders/{folderId:guid}/status", async (
            Guid folderId,
            FolderStatusRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, folderId, user,
                    RepositoryPermissionCodes.Delete, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Delete);
            if (request.Status is not ("Active" or "Archived"))
                return Results.BadRequest(new { error = "InvalidFolderStatus" });

            var changed = await repository.SetFolderStatusAsync(
                tenant.Current.TenantId, request.RoomId, folderId, request.Status, request.RowVersion, ct);
            if (!changed)
                return Results.Conflict(new
                {
                    error = "FolderNotEmptyOrChanged",
                    message = "Only empty folders can be archived. Refresh and try again."
                });

            var action = request.Status == "Archived"
                ? AuditAction.RepositoryFolderArchived
                : AuditAction.RepositoryFolderRestored;
            await AppendAuditAsync(audit, tenant.Current.TenantId, user.UserId, action, folderId,
                new Dictionary<string, string> { ["roomId"] = request.RoomId.ToString() }, ct);
            return Results.NoContent();
        });

        group.MapPut("/documents/{documentId:guid}", async (
            Guid documentId,
            UpdateDocumentRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IDocumentRepository documents,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            HttpContext http,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            var currentDocument = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (currentDocument is null || currentDocument.RoomId != request.RoomId) return Results.NotFound();
            var requiredPermission = request.Status is "Deleted" or "Archived"
                ? RepositoryPermissionCodes.Delete
                : RepositoryPermissionCodes.Modify;
            var decision = http.Items[DocumentEditLeaseFilter.DecisionItemKey]
                as DocumentEditAuthorizationDecision;
            var workflowMetadataEdit = decision?.Mode == DocumentEditAuthorizationMode.WorkflowTask &&
                request.Status == "Active" && currentDocument.Status == "Active" &&
                currentDocument.FolderId == request.FolderId;
            if (!workflowMetadataEdit)
            {
                if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                        tenant.Current.TenantId, request.RoomId, currentDocument.FolderId, user,
                        requiredPermission, ct))
                    return RepositoryAuthorization.Denied(requiredPermission);
                if (currentDocument.FolderId != request.FolderId &&
                    !await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                        tenant.Current.TenantId, request.RoomId, request.FolderId, user,
                        RepositoryPermissionCodes.Create, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Create);
            }
            if (request.Status is not ("Active" or "Archived" or "Deleted"))
                return Results.BadRequest(new { error = "InvalidDocumentStatus" });
            if (request.FolderId is Guid folderId &&
                await repository.FindFolderAsync(tenant.Current.TenantId, request.RoomId, folderId, ct) is not { Status: "Active" })
                return Results.BadRequest(new { error = "FolderUnavailable" });

            try
            {
                var document = await repository.UpdateDocumentAsync(new UpdateDocumentOrganizationCommand(
                    tenant.Current.TenantId, request.RoomId, documentId, request.FolderId,
                    request.Name, request.Status, request.RowVersion), ct);
                if (document is null)
                    return Results.Conflict(new { error = "DocumentChanged", message = "Refresh and try again." });

                var action = request.Status switch
                {
                    "Deleted" => AuditAction.DocumentDeleted,
                    "Archived" => AuditAction.DocumentArchived,
                    _ when request.PreviousStatus == "Archived" => AuditAction.DocumentRestored,
                    _ => AuditAction.DocumentOrganizationChanged
                };
                await AppendAuditAsync(audit, tenant.Current.TenantId, user.UserId, action, documentId,
                    new Dictionary<string, string>
                    {
                        ["roomId"] = request.RoomId.ToString(),
                        ["folderId"] = request.FolderId?.ToString() ?? "root",
                        ["name"] = document.Name
                    }, ct);
                return Results.Ok(document);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidDocument", message = exception.Message });
            }
        }).RequireDocumentEditLease();

        group.MapPost("/operations/copy", async (
            CopyItemRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IDocumentRepository documents,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!await HasItemPermissionAsync(tenant.Current.TenantId, request.RoomId,
                    request.ItemType, request.ItemId, user, RepositoryPermissionCodes.Read,
                    repository, documents, repositoryPermissions, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, request.DestinationFolderId, user,
                    RepositoryPermissionCodes.Create, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Create);

            try
            {
                var result = await repository.CopyItemAsync(new CopyRepositoryItemCommand(
                    tenant.Current.TenantId,
                    request.RoomId,
                    request.ItemType,
                    request.ItemId,
                    request.DestinationFolderId,
                    user.UserId), ct);
                await AppendAuditAsync(
                    audit,
                    tenant.Current.TenantId,
                    user.UserId,
                    AuditAction.RepositoryItemCopied,
                    result.ResultItemId,
                    OperationMetadata(request.RoomId, result),
                    ct);
                return Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidRepositoryOperation", message = exception.Message });
            }
            catch (KeyNotFoundException exception)
            {
                return Results.NotFound(new { error = "RepositoryItemNotFound", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "RepositoryOperationConflict", message = exception.Message });
            }
        });

        group.MapPost("/operations/move", async (
            MoveItemRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IDocumentRepository documents,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!await HasItemPermissionAsync(tenant.Current.TenantId, request.RoomId,
                    request.ItemType, request.ItemId, user, RepositoryPermissionCodes.Modify,
                    repository, documents, repositoryPermissions, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Modify);
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, request.DestinationFolderId, user,
                    RepositoryPermissionCodes.Create, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Create);

            try
            {
                var result = await repository.MoveItemAsync(new MoveRepositoryItemCommand(
                    tenant.Current.TenantId,
                    request.RoomId,
                    request.ItemType,
                    request.ItemId,
                    request.DestinationFolderId,
                    request.RowVersion), ct);
                if (result is null)
                    return Results.Conflict(new
                    {
                        error = "RepositoryItemChanged",
                        message = "The item changed or is no longer active. Refresh and try again."
                    });

                await AppendAuditAsync(
                    audit,
                    tenant.Current.TenantId,
                    user.UserId,
                    AuditAction.RepositoryItemMoved,
                    result.ResultItemId,
                    OperationMetadata(request.RoomId, result),
                    ct);
                return Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidRepositoryOperation", message = exception.Message });
            }
            catch (KeyNotFoundException exception)
            {
                return Results.NotFound(new { error = "RepositoryItemNotFound", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "RepositoryOperationConflict", message = exception.Message });
            }
        });

        group.MapPost("/operations/batch/copy", async (
            BatchItemsRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IDocumentRepository documents,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!TryCreateBatchItems(request.Items, out var items, out var validationError))
                return validationError!;
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, request.DestinationFolderId, user,
                    RepositoryPermissionCodes.Create, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Create);
            foreach (var item in items)
                if (!await HasItemPermissionAsync(tenant.Current.TenantId, request.RoomId,
                        item.ItemType, item.ItemId, user, RepositoryPermissionCodes.Read,
                        repository, documents, repositoryPermissions, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);

            try
            {
                var operationId = request.OperationId == Guid.Empty ? Guid.NewGuid() : request.OperationId;
                var result = await repository.CopyItemsAsync(new CopyRepositoryItemsCommand(
                    operationId, tenant.Current.TenantId, request.RoomId,
                    request.DestinationFolderId, user.UserId, items), ct);
                await AppendBatchAuditAsync(
                    audit, tenant.Current.TenantId, user.UserId, AuditAction.RepositoryItemsCopied,
                    request.RoomId, result.OperationId, result.Items, ct);
                return Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidRepositoryOperation", message = exception.Message });
            }
            catch (KeyNotFoundException exception)
            {
                return Results.NotFound(new { error = "RepositoryItemNotFound", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "RepositoryOperationConflict", message = exception.Message });
            }
        });

        group.MapPost("/operations/batch/move", async (
            BatchItemsRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IDocumentRepository documents,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (!TryCreateBatchItems(request.Items, out var items, out var validationError))
                return validationError!;
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, request.RoomId, request.DestinationFolderId, user,
                    RepositoryPermissionCodes.Create, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Create);
            foreach (var item in items)
                if (!await HasItemPermissionAsync(tenant.Current.TenantId, request.RoomId,
                        item.ItemType, item.ItemId, user, RepositoryPermissionCodes.Modify,
                        repository, documents, repositoryPermissions, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Modify);

            try
            {
                var operationId = request.OperationId == Guid.Empty ? Guid.NewGuid() : request.OperationId;
                var result = await repository.MoveItemsAsync(new MoveRepositoryItemsCommand(
                    operationId, tenant.Current.TenantId, request.RoomId,
                    request.DestinationFolderId, items), ct);
                await AppendBatchAuditAsync(
                    audit, tenant.Current.TenantId, user.UserId, AuditAction.RepositoryItemsMoved,
                    request.RoomId, result.OperationId, result.Items, ct);
                return Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidRepositoryOperation", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "RepositoryOperationConflict", message = exception.Message });
            }
        });

        group.MapPost("/operations/batch/status", async (
            BatchStatusRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IRepositoryWorkspaceRepository repository,
            IDocumentRepository documents,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveDocumentManagerAsync(tenant, identity, ct);
            if (user is null) return DocumentPermissionRequired();
            if (!await CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return RoomAccessDenied();
            if (request.Status is not ("Active" or "Archived" or "Deleted"))
                return Results.BadRequest(new { error = "InvalidRepositoryStatus" });
            if (!TryCreateBatchItems(request.Items, out var items, out var validationError))
                return validationError!;
            if (request.Status == "Deleted" && items.Any(item => item.ItemType != "Document"))
                return Results.BadRequest(new
                {
                    error = "InvalidDeleteSelection",
                    message = "Only documents can be deleted. Remove folders from the selection and try again."
                });
            foreach (var item in items)
                if (!await HasItemPermissionAsync(tenant.Current.TenantId, request.RoomId,
                        item.ItemType, item.ItemId, user, RepositoryPermissionCodes.Delete,
                        repository, documents, repositoryPermissions, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Delete);

            try
            {
                var operationId = request.OperationId == Guid.Empty ? Guid.NewGuid() : request.OperationId;
                var result = await repository.SetItemsStatusAsync(new SetRepositoryItemsStatusCommand(
                    operationId, tenant.Current.TenantId, request.RoomId, request.Status, items), ct);
                await AppendBatchStatusAuditAsync(
                    audit, tenant.Current.TenantId, user.UserId, request.RoomId, result, ct);
                return Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidRepositoryOperation", message = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "RepositoryOperationConflict", message = exception.Message });
            }
        });
    }

    private static IReadOnlyList<Guid> ParseFieldIds(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(item => Guid.TryParse(item, out var id) ? id : (Guid?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .Take(20)
                .ToArray();

    private static bool TryCreateBatchItems(
        IReadOnlyList<BatchItemRequest>? requestItems,
        out IReadOnlyList<RepositoryBatchItem> items,
        out IResult? error)
    {
        items = [];
        error = null;
        if (requestItems is null || requestItems.Count is < 1 or > 100)
        {
            error = Results.BadRequest(new
            {
                error = "InvalidRepositoryBatch",
                message = "Select between 1 and 100 repository items."
            });
            return false;
        }

        items = requestItems
            .Select(item => new RepositoryBatchItem(item.ItemType, item.ItemId, item.RowVersion))
            .ToArray();
        return true;
    }

    private static async ValueTask AppendBatchAuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string batchAction,
        Guid roomId,
        Guid operationId,
        IReadOnlyList<RepositoryItemOperationResult> items,
        CancellationToken cancellationToken)
    {
        var folderCount = items.Sum(item => item.FolderCount);
        var documentCount = items.Sum(item => item.DocumentCount);
        await AppendAuditAsync(audit, tenantId, userId, batchAction, operationId,
            new Dictionary<string, string>
            {
                ["roomId"] = roomId.ToString(),
                ["operationId"] = operationId.ToString(),
                ["itemCount"] = items.Count.ToString(),
                ["folderCount"] = folderCount.ToString(),
                ["documentCount"] = documentCount.ToString()
            }, cancellationToken);

        var itemAction = batchAction == AuditAction.RepositoryItemsCopied
            ? AuditAction.RepositoryItemCopied
            : AuditAction.RepositoryItemMoved;
        foreach (var item in items)
        {
            var metadata = OperationMetadata(roomId, item)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            metadata["operationId"] = operationId.ToString();
            await AppendAuditAsync(
                audit, tenantId, userId, itemAction, item.ResultItemId, metadata, cancellationToken);
        }
    }

    private static async ValueTask AppendBatchStatusAuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        Guid roomId,
        RepositoryBatchStatusResult result,
        CancellationToken cancellationToken)
    {
        var restoring = result.Status == "Active";
        var deleting = result.Status == "Deleted";
        var batchAction = deleting
            ? AuditAction.RepositoryItemsDeleted
            : restoring
                ? AuditAction.RepositoryItemsRestored
                : AuditAction.RepositoryItemsArchived;
        await AppendAuditAsync(audit, tenantId, userId, batchAction, result.OperationId,
            new Dictionary<string, string>
            {
                ["roomId"] = roomId.ToString(),
                ["operationId"] = result.OperationId.ToString(),
                ["itemCount"] = result.Items.Count.ToString(),
                ["status"] = result.Status
            }, cancellationToken);

        foreach (var item in result.Items)
        {
            var action = deleting
                ? AuditAction.DocumentDeleted
                : item.ItemType == "Folder"
                ? (restoring ? AuditAction.RepositoryFolderRestored : AuditAction.RepositoryFolderArchived)
                : (restoring ? AuditAction.DocumentRestored : AuditAction.DocumentArchived);
            await AppendAuditAsync(audit, tenantId, userId, action, item.ItemId,
                new Dictionary<string, string>
                {
                    ["roomId"] = roomId.ToString(),
                    ["operationId"] = result.OperationId.ToString()
                }, cancellationToken);
        }
    }

    private static IReadOnlyDictionary<string, string> OperationMetadata(
        Guid roomId,
        RepositoryItemOperationResult result) =>
        new Dictionary<string, string>
        {
            ["roomId"] = roomId.ToString(),
            ["itemType"] = result.ItemType,
            ["sourceItemId"] = result.SourceItemId.ToString(),
            ["destinationFolderId"] = result.DestinationFolderId?.ToString() ?? "root",
            ["folderCount"] = result.FolderCount.ToString(),
            ["documentCount"] = result.DocumentCount.ToString()
        };

    private static async ValueTask<ApplicationUser?> ResolveActiveUserAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        return resolved.IsAuthenticated && resolved.User is { IsActive: true } ? resolved.User : null;
    }

    private static async ValueTask<bool> HasItemPermissionAsync(
        string tenantId,
        Guid roomId,
        string itemType,
        Guid itemId,
        ApplicationUser user,
        string permissionCode,
        IRepositoryWorkspaceRepository workspace,
        IDocumentRepository documents,
        IRepositoryPermissionRepository permissions,
        CancellationToken cancellationToken)
    {
        Guid? folderId;
        if (string.Equals(itemType, "Folder", StringComparison.OrdinalIgnoreCase))
        {
            var folder = await workspace.FindFolderAsync(tenantId, roomId, itemId, cancellationToken);
            if (folder is null) return false;
            folderId = folder.FolderId;
        }
        else if (string.Equals(itemType, "Document", StringComparison.OrdinalIgnoreCase))
        {
            var document = await documents.FindByIdAsync(tenantId, itemId, cancellationToken);
            if (document is null || document.RoomId != roomId) return false;
            folderId = document.FolderId;
        }
        else
        {
            return false;
        }

        return await RepositoryAuthorization.HasPermissionAsync(
            permissions, tenantId, roomId, folderId, user, permissionCode, cancellationToken);
    }

    private static async ValueTask<ApplicationUser?> ResolveDocumentManagerAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        CancellationToken cancellationToken)
    {
        var user = await ResolveActiveUserAsync(tenant, identity, cancellationToken);
        return user is not null && user.CanManageDocuments() ? user : null;
    }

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

    private static IResult DocumentPermissionRequired() =>
        Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult RoomAccessDenied() =>
        Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

    private static ValueTask AppendAuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string action,
        Guid entityId,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(new AuditEvent(
            Guid.NewGuid(), tenantId, userId, action, "RepositoryItem", entityId.ToString(),
            true, null, metadata, DateTimeOffset.UtcNow), cancellationToken);

    private static async ValueTask TryPublishLayoutNotificationAsync(
        ILogger logger,
        IUserNotificationPublisher publisher,
        PublishUserNotificationCommand notification,
        CancellationToken cancellationToken)
    {
        try
        {
            await publisher.PublishAsync(notification, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Repository layout notification could not be published for {EntityId}; {ErrorType}.",
                notification.EntityId, exception.GetType().Name);
        }
    }

    private static HashSet<string> ExtractCustomColumnKeys(JsonElement? layout)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (layout is not { ValueKind: JsonValueKind.Object } value ||
            !value.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var column in columns.EnumerateArray())
            if (column.TryGetProperty("key", out var keyValue) &&
                keyValue.GetString() is { } key && key.StartsWith("field:", StringComparison.OrdinalIgnoreCase))
                result.Add(key);
        return result;
    }

    private static HashSet<string> ExtractCustomColumnKeys(JsonElement layout) =>
        ExtractCustomColumnKeys((JsonElement?)layout);

    private static string CustomColumnChangeMessage(string scopeName, int addedCount, int removedCount)
    {
        if (addedCount > 0 && removedCount > 0)
            return $"{addedCount} custom {PluralizeColumn(addedCount)} added and {removedCount} removed from {scopeName}.";
        if (addedCount > 0)
            return $"{addedCount} custom {PluralizeColumn(addedCount)} added to {scopeName}.";
        return $"{removedCount} custom {PluralizeColumn(removedCount)} removed from {scopeName}.";
    }

    private static string PluralizeColumn(int count) => count == 1 ? "column" : "columns";

    private sealed record CreateFolderRequest(Guid RoomId, Guid? ParentFolderId, string Name);
    private sealed record RenameFolderRequest(Guid RoomId, string Name, long RowVersion);
    private sealed record FolderStatusRequest(Guid RoomId, string Status, long RowVersion);
    private sealed record CopyItemRequest(
        Guid RoomId,
        string ItemType,
        Guid ItemId,
        Guid? DestinationFolderId);
    private sealed record MoveItemRequest(
        Guid RoomId,
        string ItemType,
        Guid ItemId,
        Guid? DestinationFolderId,
        long RowVersion);
    private sealed record BatchItemRequest(string ItemType, Guid ItemId, long RowVersion);
    private sealed record BatchItemsRequest(
        Guid OperationId,
        Guid RoomId,
        Guid? DestinationFolderId,
        IReadOnlyList<BatchItemRequest>? Items);
    private sealed record BatchStatusRequest(
        Guid OperationId,
        Guid RoomId,
        string Status,
        IReadOnlyList<BatchItemRequest>? Items);
    private sealed record UpdateDocumentRequest(
        Guid RoomId,
        Guid? FolderId,
        string Name,
        string Status,
        string? PreviousStatus,
        long RowVersion);
    private sealed record SaveListLayoutRequest(
        Guid RoomId,
        Guid? FolderId,
        JsonElement Layout,
        long ExpectedVersion,
        Guid? OperationId);
}
