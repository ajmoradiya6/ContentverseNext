using Contentverse.Contracts.Jobs;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class ThumbnailGenerationJobTests
{
    [Fact]
    public void Create_uses_interactive_priority_by_default()
    {
        var job = Create(Guid.NewGuid());
        Assert.Equal(ThumbnailGenerationJob.InteractivePriority, job.Priority);
    }

    [Fact]
    public void Create_accepts_low_priority_backfill_work()
    {
        var itemVersionId = Guid.NewGuid();
        var job = ThumbnailGenerationJob.Create("tenant", "user", Guid.NewGuid(), Guid.NewGuid(),
            itemVersionId, Guid.NewGuid(), Guid.NewGuid(), "source", "target", "file.pdf",
            "application/pdf", DateTimeOffset.UtcNow, ThumbnailGenerationJob.BackfillPriority);
        Assert.Equal(ThumbnailGenerationJob.BackfillPriority, job.Priority);
    }

    [Fact]
    public void Create_IsDeterministicForTheSameImmutableContentRevision()
    {
        var itemVersionId = Guid.NewGuid();
        var first = Create(itemVersionId);
        var second = Create(itemVersionId);

        Assert.Equal(first.JobId, second.JobId);
        Assert.Equal(first.TargetObjectKey, second.TargetObjectKey);
        Assert.Equal(ThumbnailGenerationJob.CurrentProfile, first.Metadata["profile"]);
        Assert.Equal(DocumentJobType.GenerateThumbnail, first.JobType);
    }

    [Fact]
    public void Create_ChangesIdentityForANewContentRevision()
    {
        Assert.NotEqual(Create(Guid.NewGuid()).JobId, Create(Guid.NewGuid()).JobId);
    }

    private static DocumentProcessingJob Create(Guid itemVersionId)
    {
        var documentId = Guid.Parse("9ef6c244-d1d1-4bde-a103-ab089005a5d0");
        var targetId = ThumbnailGenerationJob.TargetObjectId(itemVersionId);
        return ThumbnailGenerationJob.Create(
            "tenant-a",
            "user-a",
            documentId,
            Guid.NewGuid(),
            itemVersionId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "source.cvobj",
            $"tenants/tenant-a/documents/{documentId:N}/objects/{targetId:N}.cvobj",
            "invoice.pdf",
            "application/pdf",
            DateTimeOffset.UtcNow);
    }
}
