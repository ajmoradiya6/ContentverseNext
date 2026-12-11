using System.Security.Cryptography;
using System.Text;

namespace Contentverse.Contracts.Jobs;

public static class ThumbnailGenerationJob
{
    public const string CurrentProfile = "all-formats-webp-180x112-v7";
    public const int CurrentGeneration = 7;
    public const int InteractivePriority = 50;
    public const int BackfillPriority = 200;

    public static DocumentProcessingJob Create(
        string tenantId,
        string requestedByUserId,
        Guid documentId,
        Guid contentItemId,
        Guid contentItemVersionId,
        Guid documentVersionId,
        Guid sourceArtifactId,
        string sourceObjectKey,
        string targetObjectKey,
        string fileName,
        string mediaType,
        DateTimeOffset createdAt,
        int priority = InteractivePriority)
    {
        var jobId = DeterministicGuid($"thumbnail-job:{tenantId}:{contentItemVersionId:N}:{CurrentProfile}");
        return new DocumentProcessingJob(
            jobId,
            tenantId,
            requestedByUserId,
            DocumentJobType.GenerateThumbnail,
            sourceObjectKey,
            targetObjectKey,
            new Dictionary<string, string>
            {
                ["documentId"] = documentId.ToString("D"),
                ["contentItemId"] = contentItemId.ToString("D"),
                ["contentItemVersionId"] = contentItemVersionId.ToString("D"),
                ["documentVersionId"] = documentVersionId.ToString("D"),
                ["sourceArtifactId"] = sourceArtifactId.ToString("D"),
                ["fileName"] = fileName,
                ["mediaType"] = mediaType,
                ["profile"] = CurrentProfile,
                ["generation"] = CurrentGeneration.ToString()
            },
            createdAt,
            priority);
    }

    public static Guid TargetObjectId(Guid contentItemVersionId)
        => DeterministicGuid($"thumbnail-object:{contentItemVersionId:N}:{CurrentProfile}");

    private static Guid DeterministicGuid(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        Span<byte> guid = stackalloc byte[16];
        bytes.AsSpan(0, 16).CopyTo(guid);
        guid[7] = (byte)((guid[7] & 0x0f) | 0x50);
        guid[8] = (byte)((guid[8] & 0x3f) | 0x80);
        return new Guid(guid);
    }
}
