using System.Text.Json;

namespace Contentverse.Modules.Repository;

public sealed record RepositoryFolderRecord(
    Guid FolderId,
    Guid RoomId,
    Guid? ParentFolderId,
    string Name,
    string Status,
    long RowVersion,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int ChildFolderCount,
    int DocumentCount);

public sealed record RepositoryBreadcrumbItem(Guid FolderId, string Name);
public sealed record RepositoryFolderOption(Guid FolderId, string Path);
public sealed record RepositoryColumnField(
    Guid FieldId,
    Guid DocumentTypeId,
    string DocumentTypeCode,
    string DocumentTypeName,
    string FieldKey,
    string Label,
    string FieldType,
    bool IsSensitive);
public sealed record RepositoryColumnFieldPage(
    IReadOnlyList<RepositoryColumnField> Items,
    long Total,
    int Skip,
    int Take);

public sealed record RepositoryListLayoutResolution(
    JsonElement? Layout,
    string SourceKind,
    Guid? SourceFolderId,
    string? SourceName,
    bool HasLocalOverride,
    long LocalVersion);

public sealed record RepositoryWorkspacePage(
    IReadOnlyList<RepositoryFolderRecord> Folders,
    IReadOnlyList<DocumentListItem> Documents,
    IReadOnlyList<RepositoryBreadcrumbItem> Breadcrumbs,
    long TotalDocuments,
    int Skip,
    int Take);

public sealed record CreateRepositoryFolderCommand(
    string TenantId,
    Guid RoomId,
    Guid? ParentFolderId,
    string Name,
    string ActorUserId);

public sealed record ResolveRepositoryFolderPathCommand(
    string TenantId,
    Guid RoomId,
    Guid? BaseFolderId,
    IReadOnlyList<string> Segments,
    string ActorUserId);

public sealed record RenameRepositoryFolderCommand(
    string TenantId,
    Guid RoomId,
    Guid FolderId,
    string Name,
    long ExpectedRowVersion);

public sealed record UpdateDocumentOrganizationCommand(
    string TenantId,
    Guid RoomId,
    Guid DocumentId,
    Guid? FolderId,
    string Name,
    string Status,
    long ExpectedRowVersion);

public sealed record CopyRepositoryItemCommand(
    string TenantId,
    Guid RoomId,
    string ItemType,
    Guid ItemId,
    Guid? DestinationFolderId,
    string ActorUserId);

public sealed record MoveRepositoryItemCommand(
    string TenantId,
    Guid RoomId,
    string ItemType,
    Guid ItemId,
    Guid? DestinationFolderId,
    long ExpectedRowVersion);

public sealed record RepositoryBatchItem(
    string ItemType,
    Guid ItemId,
    long ExpectedRowVersion);

public sealed record CopyRepositoryItemsCommand(
    Guid OperationId,
    string TenantId,
    Guid RoomId,
    Guid? DestinationFolderId,
    string ActorUserId,
    IReadOnlyList<RepositoryBatchItem> Items);

public sealed record MoveRepositoryItemsCommand(
    Guid OperationId,
    string TenantId,
    Guid RoomId,
    Guid? DestinationFolderId,
    IReadOnlyList<RepositoryBatchItem> Items);

public sealed record SetRepositoryItemsStatusCommand(
    Guid OperationId,
    string TenantId,
    Guid RoomId,
    string Status,
    IReadOnlyList<RepositoryBatchItem> Items);

public sealed record RepositoryItemOperationResult(
    string ItemType,
    Guid SourceItemId,
    Guid ResultItemId,
    Guid? DestinationFolderId,
    string Name,
    int FolderCount,
    int DocumentCount);

public sealed record RepositoryBatchOperationResult(
    Guid OperationId,
    IReadOnlyList<RepositoryItemOperationResult> Items);

public sealed record RepositoryBatchStatusResult(
    Guid OperationId,
    string Status,
    IReadOnlyList<RepositoryBatchItem> Items);

public interface IRepositoryWorkspaceRepository
{
    ValueTask<RepositoryWorkspacePage> ListAsync(
        string tenantId,
        Guid roomId,
        Guid? folderId,
        string? search,
        bool includeArchived,
        int skip,
        int take,
        CancellationToken cancellationToken = default,
        IReadOnlyList<Guid>? customFieldIds = null,
        string? sortKey = null,
        bool sortDescending = false,
        DocumentAccessPrincipal? accessPrincipal = null);

    ValueTask<RepositoryColumnFieldPage> ListColumnFieldsAsync(
        string tenantId,
        Guid roomId,
        string? search,
        int skip,
        int take,
        IReadOnlyList<Guid>? includeFieldIds = null,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryListLayoutResolution> ResolveListLayoutAsync(
        string tenantId,
        Guid userId,
        Guid roomId,
        Guid? folderId,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryListLayoutResolution?> SaveListLayoutAsync(
        string tenantId,
        Guid userId,
        Guid roomId,
        Guid? folderId,
        JsonElement layout,
        long expectedVersion,
        string updatedBy,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryListLayoutResolution?> ResetListLayoutAsync(
        string tenantId,
        Guid userId,
        Guid roomId,
        Guid? folderId,
        long expectedVersion,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryFolderRecord?> FindFolderAsync(
        string tenantId,
        Guid roomId,
        Guid folderId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<RepositoryFolderOption>> ListFolderOptionsAsync(
        string tenantId,
        Guid roomId,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryFolderRecord> CreateFolderAsync(
        CreateRepositoryFolderCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryFolderRecord?> FindOrCreateFolderPathAsync(
        ResolveRepositoryFolderPathCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryFolderRecord?> RenameFolderAsync(
        RenameRepositoryFolderCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<bool> SetFolderStatusAsync(
        string tenantId,
        Guid roomId,
        Guid folderId,
        string status,
        long expectedRowVersion,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentListItem?> UpdateDocumentAsync(
        UpdateDocumentOrganizationCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryItemOperationResult> CopyItemAsync(
        CopyRepositoryItemCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryItemOperationResult?> MoveItemAsync(
        MoveRepositoryItemCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryBatchOperationResult> CopyItemsAsync(
        CopyRepositoryItemsCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryBatchOperationResult> MoveItemsAsync(
        MoveRepositoryItemsCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryBatchStatusResult> SetItemsStatusAsync(
        SetRepositoryItemsStatusCommand command,
        CancellationToken cancellationToken = default);
}
