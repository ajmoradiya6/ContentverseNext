using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;
using Contentverse.Modules.Repository;
using Contentverse.Thumbnailing;

namespace Contentverse.Worker.Document;

public sealed class ThumbnailDocumentJobProcessor(
    IContentThumbnailArtifactRepository thumbnails,
    IDocumentRepository documents,
    IEncryptedObjectStore objectStore,
    IContentThumbnailService renderer) : IDocumentJobProcessor
{
    private const long MaximumSourceBytes = 256L * 1024 * 1024;

    public async ValueTask<DocumentProcessingResult> ProcessAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default)
    {
        if (job.JobType != DocumentJobType.GenerateThumbnail)
            return Failed(job, "UnsupportedJobType", "The document worker does not implement this job type.");
        if (!TryMetadata(job, out var metadata, out var error))
            return Failed(job, "InvalidJobMetadata", error);

        var existing = await thumbnails.FindAsync(
            job.TenantId,
            metadata.DocumentId,
            metadata.ContentItemVersionId,
            metadata.Profile,
            cancellationToken);
        if (existing is not null)
            return Succeeded(job, existing.Artifact.ObjectKey, "Thumbnail already exists.");

        var source = await documents.FindArtifactAsync(
            job.TenantId,
            metadata.DocumentId,
            metadata.SourceArtifactId,
            cancellationToken);
        if (source is null) return Failed(job, "SourceArtifactMissing", "The source artifact no longer exists.");

        await using var sourceBytes = source.PlaintextSizeBytes <= MaximumSourceBytes
            ? new MemoryStream((int)source.PlaintextSizeBytes)
            : new MemoryStream();
        if (source.PlaintextSizeBytes <= MaximumSourceBytes)
        {
            await objectStore.CopyToAsync(job.TenantId, source, sourceBytes, cancellationToken);
            sourceBytes.Position = 0;
        }

        var rendered = await renderer.RenderAsync(
            sourceBytes,
            metadata.FileName,
            metadata.MediaType,
            metadata.ContentItemVersionId.ToString("N"),
            cancellationToken);
        await using var thumbnailBytes = new MemoryStream(rendered.Bytes, writable: false);
        var targetObjectKey = job.TargetObjectKey
            ?? throw new InvalidOperationException("Thumbnail job has no target object key.");
        var claimObjectKey = ClaimObjectKey(targetObjectKey, job.LeaseId
            ?? throw new InvalidOperationException("Thumbnail generation requires its queue claim identity."));
        var stored = await objectStore.PutAsync(
            job.TenantId,
            claimObjectKey,
            thumbnailBytes,
            cancellationToken);
        try
        {
            var artifact = await thumbnails.CommitAsync(new CommitContentThumbnailCommand(
                job.TenantId,
                metadata.DocumentId,
                metadata.ContentItemVersionId,
                Guid.NewGuid(),
                stored,
                metadata.Profile,
                $"{Path.GetFileNameWithoutExtension(metadata.FileName)}.thumbnail.webp",
                rendered.ContentType,
                job.RequestedByUserId,
                metadata.Generation), cancellationToken);
            return Succeeded(job, artifact.Artifact.ObjectKey, "Encrypted thumbnail artifact created.");
        }
        catch
        {
            await objectStore.DeleteAsync(job.TenantId, stored.ObjectKey, CancellationToken.None);
            var raced = await thumbnails.FindAsync(
                job.TenantId,
                metadata.DocumentId,
                metadata.ContentItemVersionId,
                metadata.Profile,
                CancellationToken.None);
            if (raced is not null)
                return Succeeded(job, raced.Artifact.ObjectKey, "Thumbnail was created concurrently.");
            throw;
        }
    }

    private static bool TryMetadata(
        DocumentProcessingJob job,
        out ThumbnailMetadata metadata,
        out string error)
    {
        metadata = default!;
        error = string.Empty;
        if (!Guid.TryParse(Value("documentId"), out var documentId) ||
            !Guid.TryParse(Value("contentItemVersionId"), out var itemVersionId) ||
            !Guid.TryParse(Value("sourceArtifactId"), out var sourceArtifactId) ||
            string.IsNullOrWhiteSpace(Value("fileName")) ||
            string.IsNullOrWhiteSpace(Value("mediaType")) ||
            string.IsNullOrWhiteSpace(Value("profile")) ||
            !int.TryParse(Value("generation"), out var generation))
        {
            error = "Required thumbnail metadata is missing or malformed.";
            return false;
        }

        metadata = new ThumbnailMetadata(
            documentId,
            itemVersionId,
            sourceArtifactId,
            Value("fileName")!,
            Value("mediaType")!,
            Value("profile")!,
            generation);
        return true;

        string? Value(string key) => job.Metadata.TryGetValue(key, out var value) ? value : null;
    }

    private static DocumentProcessingResult Succeeded(
        DocumentProcessingJob job,
        string outputObjectKey,
        string status) => new(
            job.JobId, job.TenantId, job.JobType, true, status, outputObjectKey,
            null, null, DateTimeOffset.UtcNow);

    private static DocumentProcessingResult Failed(
        DocumentProcessingJob job,
        string errorCode,
        string error) => new(
            job.JobId, job.TenantId, job.JobType, false, "Thumbnail generation failed.", null,
            errorCode, error, DateTimeOffset.UtcNow);

    private static string ClaimObjectKey(string targetObjectKey, Guid leaseId)
    {
        var slash = targetObjectKey.LastIndexOf('/');
        var dot = targetObjectKey.LastIndexOf('.');
        var prefix = slash < 0 ? string.Empty : targetObjectKey[..(slash + 1)];
        var extension = dot > slash ? targetObjectKey[dot..] : string.Empty;
        return $"{prefix}{leaseId:N}{extension}";
    }

    private sealed record ThumbnailMetadata(
        Guid DocumentId,
        Guid ContentItemVersionId,
        Guid SourceArtifactId,
        string FileName,
        string MediaType,
        string Profile,
        int Generation);
}
