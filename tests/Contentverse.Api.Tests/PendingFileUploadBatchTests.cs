using Contentverse.Api;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Viewer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using MimeKit;
using Syncfusion.Pdf;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class PendingFileUploadBatchTests
{
    private static DocumentCapabilityService Policy() => new(new DocumentFormatCatalog(), new NoOpDocumentFormatPolicyRepository());
    private static FormFile File(string field, string name, string mime, byte[] bytes) => new(new MemoryStream(bytes), 0, bytes.Length, field, name) { Headers = new HeaderDictionary(), ContentType = mime };
    private static byte[] Pdf() { using var pdf = new PdfDocument(); pdf.Pages.Add(); using var stream = new MemoryStream(); pdf.Save(stream); return stream.ToArray(); }
    [Fact]
    public async Task Converted_email_preserves_source_and_attachment_and_keeps_pending_item_identity()
    {
        var body = new BodyBuilder { TextBody = "Email draft" }; body.Attachments.Add("invoice.pdf", Pdf());
        using var mail = new MimeMessage { Subject = "Draft", Body = body.ToMessageBody() };
        using var bytes = new MemoryStream(); mail.WriteTo(bytes);
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var form = new FormCollection(new Dictionary<string, StringValues> { ["pendingContentItemId"] = new[] { first.ToString(), second.ToString() } },
            new FormFileCollection { File("files", "mail.pdf", "application/pdf", Pdf()),
                File("files", "next.pdf", "application/pdf", Pdf()), File("originalSource_0", "mail.eml", "message/rfc822", bytes.ToArray()) });
        using var batch = await PendingFileUploadBatch.ExpandAsync(form, Policy(), "tenant", Guid.NewGuid(), default);
        Assert.Equal(new[] { "mail.eml", "mail.pdf", "invoice.pdf", "next.pdf" }, batch.Artifacts.Select(a => a.FileName));
        Assert.Equal(DocumentArtifactType.Other, batch.Artifacts[0].ArtifactType);
        Assert.Equal(0, batch.Artifacts[1].PdfSourceOrdinal);
        Assert.Equal(first, batch.Artifacts[1].NewContentItemId);
        Assert.Equal(0, batch.Artifacts[2].EmailSourceOrdinal);
        Assert.Equal(second, batch.Artifacts[3].NewContentItemId);
        Assert.Equal(3, batch.Artifacts.Count(a => a.ArtifactType == DocumentArtifactType.Original));
    }
    [Fact]
    public async Task Ordinary_uploads_keep_order_without_conversion_or_source_artifacts()
    {
        var form = new FormCollection(new Dictionary<string, StringValues>(), new FormFileCollection {
            File("files", "one.png", "image/png", [1,2]), File("files", "two.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [3,4]) });
        using var batch = await PendingFileUploadBatch.ExpandAsync(form, Policy(), "tenant", Guid.NewGuid(), default);
        Assert.Equal(new[] { "one.png", "two.docx" }, batch.Artifacts.Select(a => a.FileName));
        Assert.All(batch.Artifacts, a => { Assert.Null(a.PdfSourceOrdinal); Assert.Equal(DocumentArtifactType.Original, a.ArtifactType); });
    }
    [Fact]
    public async Task Duplicate_pending_ids_are_rejected_before_commit()
    {
        var id = Guid.NewGuid().ToString();
        var form = new FormCollection(new Dictionary<string, StringValues> { ["pendingContentItemId"] = new[] { id, id } },
            new FormFileCollection { File("files", "a.pdf", "application/pdf", Pdf()), File("files", "b.pdf", "application/pdf", Pdf()) });
        await Assert.ThrowsAsync<ArgumentException>(() => PendingFileUploadBatch.ExpandAsync(form, Policy(), "tenant", Guid.NewGuid(), default));
    }
    [Fact]
    public async Task Arbitrary_source_cannot_be_attached_to_a_pending_pdf()
    {
        var form = new FormCollection(new Dictionary<string, StringValues>(), new FormFileCollection {
            File("files", "a.pdf", "application/pdf", Pdf()), File("originalSource_0", "a.exe", "application/octet-stream", [1,2]) });
        await Assert.ThrowsAsync<ArgumentException>(() => PendingFileUploadBatch.ExpandAsync(form, Policy(), "tenant", Guid.NewGuid(), default));
    }
}
