namespace Contentverse.Modules.DocumentTypes;

public interface IDocumentTypeRepository
{
    ValueTask<IReadOnlyList<DocumentTypeSummary>> ListAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentTypeDefinition?> FindAsync(
        string tenantId,
        Guid documentTypeId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<DocumentTypeDefinition>> ListAvailableAsync(
        string tenantId,
        Guid roomId,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentTypeDefinition> SaveDraftAsync(
        SaveDocumentTypeDraftCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentTypeDefinition> ActivateAsync(
        string tenantId,
        Guid documentTypeId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentTypeDefinition> ArchiveAsync(
        string tenantId,
        Guid documentTypeId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default);
}
