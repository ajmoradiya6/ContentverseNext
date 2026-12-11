using Contentverse.Thumbnailing;
using System.Text;
using Contentverse.Api;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Viewer;
using MimeKit;
using ImageMagick;
using Syncfusion.Pdf.Parsing;
using Syncfusion.Pdf;
using Xunit;

namespace Contentverse.Api.Tests;
public sealed class EmailViewerTests
{
    private static byte[] Sample()
    {
        using var image = new MagickImage(MagickColors.Red, 30, 20);
        var png = image.ToByteArray(MagickFormat.Png);
        var body = new BodyBuilder { HtmlBody = "<table><tr><td>Invoice 12345</td><td><img src='cid:logo'></td></tr></table><script>alert(1)</script><img src='https://invalid.example/track'><a href='file:///secret'>Bad link</a><p style='background-image:url(https://invalid.example/css)'>Test</p>" };
        var inline = body.LinkedResources.Add("logo.png", png); inline.ContentId = "logo";
        body.Attachments.Add("photo.jpg", image.ToByteArray(MagickFormat.Jpeg));
        body.Attachments.Add("invoice.pdf", Encoding.ASCII.GetBytes("%PDF-1.7 test"));
        body.Attachments.Add("forwarded.eml", Encoding.ASCII.GetBytes("From: nested@example.com\r\nSubject: Nested\r\n\r\nNested message"));
        using var message = new MimeMessage { Subject = "Mixed attachments", Body = body.ToMessageBody() };
        message.From.Add(MailboxAddress.Parse("sender@example.com"));
        using var stream = new MemoryStream(); message.WriteTo(stream); return stream.ToArray();
    }
    [Fact]
    public async Task Inline_images_stay_in_body_and_three_attachments_become_independent_uploads()
    {
        using var stream = new MemoryStream(Sample());
        var parsed = EmailDocumentReader.Read(stream, "message.eml");
        Assert.Equal(new[]{"photo.jpg", "invoice.pdf", "forwarded.eml"}, parsed.Attachments.Select(p => p.Name));
        Assert.Contains("data:image/png;base64,", parsed.Html);
        Assert.Contains("<table", parsed.Html);
        Assert.DoesNotContain("<script", parsed.Html);
        Assert.DoesNotContain("https://invalid.example", parsed.Html);
        Assert.DoesNotContain("file:///", parsed.Html);
        stream.Position = 0;
        var capabilities = new DocumentCapabilityService(new DocumentFormatCatalog(), new NoOpDocumentFormatPolicyRepository());
        using var expanded = await EmailUploadBatch.ExpandAsync([new(stream,"message.eml","message/rfc822",DocumentArtifactType.Original)], capabilities,"tenant",null,default);
        Assert.Equal(4, expanded.Artifacts.Count);
        Assert.Equal(0, stream.Position);
        Assert.All(expanded.Artifacts.Skip(1), a => Assert.Equal(0, a.EmailSourceOrdinal));
        Assert.Equal("image/jpeg", expanded.Artifacts[1].MediaType);
        Assert.Equal("application/pdf", expanded.Artifacts[2].MediaType);
        Assert.Equal("message/rfc822", expanded.Artifacts[3].MediaType);
        // Nested email remains one file; extraction is deliberately not recursive.
        Assert.Equal(parsed.Attachments[2].Data, ((MemoryStream)expanded.Artifacts[3].Content).ToArray());
    }
    [Fact]
    public void Html_pdf_contains_email_text()
    {
        using var stream = new MemoryStream(Sample());
        using var pdf = new PdfLoadedDocument(PdfCopyConverter.Convert(stream, "message.eml"));
        Assert.Contains("Invoice 12345", string.Join("\n", pdf.Pages.Cast<PdfLoadedPage>().Select(p => p.ExtractText())));
        Assert.Contains("forwarded.eml", string.Join("\n", pdf.Pages.Cast<PdfLoadedPage>().Select(p => p.ExtractText())));
    }
}
