using Contentverse.Contracts.Jobs;

namespace Contentverse.Modules.Repository;

public sealed record DocumentFullTextPage(int PageNumber, string Text);

public sealed record ReplaceDocumentFullTextCommand(
    string TenantId,
    Guid RoomId,
    Guid DocumentId,
    Guid VersionId,
    IReadOnlyList<DocumentFullTextPage> Pages,
    Guid CaptureSessionId,
    DocumentProcessingWriteClaim ProcessingClaim);

public interface IDocumentFullTextRepository
{
    ValueTask<IReadOnlyList<DocumentFullTextPage>> ReadPagesAsync(
        string tenantId,
        Guid documentId,
        Guid versionId,
        CancellationToken cancellationToken = default);

    ValueTask ReplaceAsync(
        ReplaceDocumentFullTextCommand command,
        CancellationToken cancellationToken = default);

    ValueTask DeleteAsync(
        string tenantId,
        Guid documentId,
        Guid? versionId = null,
        CancellationToken cancellationToken = default);
}
