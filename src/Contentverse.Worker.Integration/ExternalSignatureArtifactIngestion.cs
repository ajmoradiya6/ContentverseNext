using Contentverse.Modules.Configuration;
using Contentverse.Modules.Repository;

namespace Contentverse.Worker.Integration;

internal static class ExternalSignatureArtifactIngestion
{
    private const int PageSize = 100;
    private const int MaximumItems = 10_000;

    internal static async ValueTask<DocumentContentItemRecord> ResolveSourceContentItemAsync(
        IDocumentContentService documents,
        ExternalSignatureEnvelope envelope,
        CancellationToken cancellationToken)
    {
        DocumentContentCursor? cursor = null;
        var inspected = 0;
        while (inspected < MaximumItems)
        {
            var page = await documents.ListContentItemsAsync(
                envelope.TenantId, envelope.DocumentId, envelope.SourceVersionId,
                null, cursor, PageSize, cancellationToken);
            var source = page.Items.FirstOrDefault(item =>
                item.ArtifactId == envelope.SourceArtifactId);
            if (source is not null) return source;
            inspected += page.Items.Count;
            if (page.Items.Count < PageSize) break;
            var last = page.Items[^1];
            cursor = new DocumentContentCursor(last.Ordinal, last.ContentItemId);
        }

        throw new InvalidOperationException(
            "The immutable signature source artifact is not linked to a content item in its Document revision.");
    }

    internal static async ValueTask<Guid?> FindPreviouslyCommittedReturnAsync(
        IDocumentContentService documents,
        ExternalSignatureEnvelope envelope,
        Guid contentItemId,
        string provenance,
        CancellationToken cancellationToken)
    {
        for (var skip = 0; skip < MaximumItems; skip += PageSize)
        {
            var page = await documents.ListContentItemVersionsAsync(
                envelope.TenantId, envelope.DocumentId, contentItemId,
                skip, PageSize, cancellationToken);
            var existing = page.Items.FirstOrDefault(item =>
                item.CreatedBy.Equals(provenance, StringComparison.Ordinal));
            if (existing is not null) return existing.DocumentVersionId;
            if (skip + page.Items.Count >= page.Total || page.Items.Count < PageSize) break;
        }

        return null;
    }

    internal static async ValueTask<DocumentManifest> CommitReturnAsync(
        IDocumentContentService documents,
        ExternalSignatureEnvelope envelope,
        DocumentContentItemRecord source,
        string comment,
        string provenance,
        IReadOnlyList<DocumentArtifactUpload> artifacts,
        CancellationToken cancellationToken)
    {
        var current = await documents.GetManifestAsync(
            envelope.TenantId, envelope.DocumentId, null, cancellationToken)
            ?? throw new InvalidOperationException("The target Document no longer exists.");

        return await documents.AddContentItemVersionAsync(envelope.DocumentId,
            new CreateDocumentContentItemVersionCommand(
                envelope.TenantId,
                current.Document.RoomId,
                current.Document.Name,
                comment,
                provenance,
                source.ContentItemId,
                artifacts,
                current.Version.VersionId,
                current.Document.FolderId),
            cancellationToken);
    }
}
