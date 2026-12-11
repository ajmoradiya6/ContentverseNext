using System.IO.Compression;
using System.Text;
using ImageMagick;
using Contentverse.Thumbnailing;
using Microsoft.Extensions.Caching.Memory;
using SkiaSharp;
using Syncfusion.DocIO;
using Syncfusion.DocIO.DLS;
using Syncfusion.Pdf;
using Syncfusion.XlsIO;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class ContentThumbnailServiceTests
{
    [Fact]
    public async Task RenderAsync_DownsamplesToBoundedWebpAndCachesRevision()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreatePng(640, 480);

        var first = await service.RenderAsync(source, "sample.png", "image/png", "revision-1");
        using var cachedRequestSource = new MemoryStream();
        var second = await service.RenderAsync(
            cachedRequestSource, "sample.png", "image/png", "revision-1");

        Assert.NotNull(first);
        Assert.Same(first, second);
        AssertThumbnail(first);
    }

    [Fact]
    public async Task RenderPreviewAsync_RendersScreenSizedWebpAndCachesRevision()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreatePng(2400, 1800);

        var first = await service.RenderPreviewAsync(
            source, "scan.png", "image/png", "preview-revision-1");
        using var cachedRequestSource = new MemoryStream();
        var second = await service.RenderPreviewAsync(
            cachedRequestSource, "scan.png", "image/png", "preview-revision-1");

        Assert.Same(first, second);
        Assert.Equal("image/webp", first.ContentType);
        using var decoded = SKBitmap.Decode(first.Bytes);
        Assert.Equal(1333, decoded.Width);
        Assert.Equal(1000, decoded.Height);
    }

    [Fact]
    public async Task RenderPreviewAsync_AspectFitsLargePortraitJpegWithoutCropping()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreatePortraitJpeg(2550, 3504);

        var preview = await service.RenderPreviewAsync(
            source, "scan.jpg", "image/jpeg", "portrait-preview-revision");

        using var decoded = SKBitmap.Decode(preview.Bytes);
        Assert.Equal(728, decoded.Width);
        Assert.Equal(1000, decoded.Height);
        var top = decoded.GetPixel(decoded.Width / 2, 100);
        var bottom = decoded.GetPixel(decoded.Width / 2, decoded.Height - 100);
        Assert.True(top.Red > 180 && top.Green < 100 && top.Blue < 100,
            $"Unexpected top pixel: {top}");
        Assert.True(bottom.Blue > 180 && bottom.Red < 100 && bottom.Green < 100,
            $"Unexpected bottom pixel: {bottom}");
    }

    [Theory]
    [InlineData(2550, 3504, 82, 112)]
    [InlineData(3504, 2550, 154, 112)]
    public async Task RenderWorkstationThumbnailAsync_PreservesScannedOrientationWithoutPadding(
        int sourceWidth, int sourceHeight, int expectedWidth, int expectedHeight)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreatePng(sourceWidth, sourceHeight);

        var thumbnail = await service.RenderWorkstationThumbnailAsync(
            source, "scan.png", "image/png", $"workstation-{sourceWidth}-{sourceHeight}");

        using var decoded = SKBitmap.Decode(thumbnail.Bytes);
        Assert.Equal(expectedWidth, decoded.Width);
        Assert.Equal(expectedHeight, decoded.Height);
        Assert.Equal(sourceWidth < sourceHeight, decoded.Width < decoded.Height);
    }

    [Fact]
    public async Task RenderAsync_RendersExtensionFallbackWithoutReadingUnsupportedContent()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = new MemoryStream([1, 2, 3]);

        var thumbnail = await service.RenderAsync(
            source, "sample.dwg", "application/octet-stream", "revision-2");

        AssertThumbnail(thumbnail);
        Assert.Equal(0, source.Position);
    }

    [Fact]
    public async Task RenderAsync_RendersFirstPdfPageToBoundedWebp()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreatePdf();

        var thumbnail = await service.RenderAsync(
            source, "sample.pdf", "application/pdf", "pdf-revision-1");

        AssertThumbnail(thumbnail);
    }

    [Fact]
    public async Task RenderAsync_RendersWordDocumentToBoundedWebp()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreateWordDocument();

        var thumbnail = await service.RenderAsync(
            source,
            "sample.docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            "word-revision-1");

        AssertThumbnail(thumbnail);
    }

    [Fact]
    public async Task RenderAsync_RendersFirstSpreadsheetSheetToBoundedWebp()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreateSpreadsheet();

        var thumbnail = await service.RenderAsync(
            source,
            "sample.xlsx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "spreadsheet-revision-1");

        AssertThumbnail(thumbnail);
    }

    [Theory]
    [InlineData("notes.txt", "text/plain", "Contentverse text preview")]
    [InlineData("page.html", "text/html", "<h1>Safe HTML</h1><script>not executed</script>")]
    [InlineData("message.eml", "message/rfc822", "From: sender@example.test\r\nSubject: Approval requested\r\n\r\nPlease review this document.")]
    public async Task RenderAsync_RendersSafeTextBasedPreview(
        string fileName,
        string mediaType,
        string content)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(content));

        var thumbnail = await service.RenderAsync(
            source, fileName, mediaType, $"text-{fileName}");

        AssertThumbnail(thumbnail);
    }

    [Fact]
    public async Task RenderAsync_RendersFirstTiffPageToBoundedWebp()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreateTiff();

        var thumbnail = await service.RenderAsync(
            source, "scan.tiff", "image/tiff", "tiff-revision-1");

        AssertThumbnail(thumbnail);
    }

    [Fact]
    public async Task RenderAsync_ListsZipCentralDirectoryWithoutExtractingEntries()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = CreateZip();

        var thumbnail = await service.RenderAsync(
            source, "records.zip", "application/zip", "zip-revision-1");

        AssertThumbnail(thumbnail);
    }

    [Fact]
    public async Task RenderAsync_RealMsgProducesContentInsteadOfFormatFallback()
    {
        var path = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_MSG");
        if (string.IsNullOrEmpty(path)) return;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ContentThumbnailService(cache);
        using var source = File.OpenRead(path);
        var preview = await service.RenderAsync(source, "message.msg", "application/octet-stream", "real-msg");
        using var invalidSource = new MemoryStream([1, 2, 3]);
        var fallback = await service.RenderAsync(invalidSource, "message.msg", "application/octet-stream", "invalid-msg");
        AssertThumbnail(preview);
        Assert.False(preview.Bytes.SequenceEqual(fallback.Bytes), "Valid MSG must render email content, not the MSG fallback badge.");
    }
    [Fact]
    public async Task RenderAsync_EmailThumbnailPreservesHtmlColorsAndInlineImage()
    {
        using var png = CreatePng(400, 180);
        var eml = "From: sender@example.test\r\nSubject: HTML thumbnail\r\nMIME-Version: 1.0\r\n" +
            "Content-Type: multipart/related; boundary=preview\r\n\r\n--preview\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n\r\n" +
            "<div style=\"background-color:#ff0000;width:400px;height:180px\">HTML color block</div>" +
            "<img src=\"cid:logo\" width=\"400\" height=\"180\">\r\n--preview\r\n" +
            "Content-Type: image/png\r\nContent-ID: <logo>\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
            Convert.ToBase64String(png.ToArray()) + "\r\n--preview--\r\n";
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(eml));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var thumbnail = await new ContentThumbnailService(cache).RenderAsync(
            source, "message.eml", "message/rfc822", "html-email");
        AssertThumbnail(thumbnail);
        using var bitmap = SKBitmap.Decode(thumbnail.Bytes);
        Assert.True(bitmap.Pixels.Count(p => p.Red > 180 && p.Green < 90 && p.Blue < 90) > 100,
            "HTML background color should be visible; a text card or fallback is not sufficient.");
        Assert.True(bitmap.Pixels.Count(p => p.Blue > 170 && p.Red < 150 && p.Green > 100) > 100,
            "The embedded inline image should remain visible in the HTML thumbnail.");
        var output = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_THUMBNAIL_OUTPUT");
        if (!string.IsNullOrWhiteSpace(output)) await File.WriteAllBytesAsync(output, thumbnail.Bytes);
    }
    private static void AssertThumbnail(ContentThumbnail? thumbnail)
    {
        Assert.NotNull(thumbnail);
        Assert.Equal("image/webp", thumbnail.ContentType);
        using var decoded = SKBitmap.Decode(thumbnail.Bytes);
        Assert.Equal(180, decoded.Width);
        Assert.Equal(112, decoded.Height);
    }

    private static MemoryStream CreatePng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new MemoryStream(data.ToArray());
    }

    private static MemoryStream CreatePortraitJpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var topPaint = new SKPaint { Color = SKColors.Red };
        using var middlePaint = new SKPaint { Color = SKColors.Green };
        using var bottomPaint = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(0, 0, width, height / 3f, topPaint);
        canvas.DrawRect(0, height / 3f, width, height / 3f, middlePaint);
        canvas.DrawRect(0, height * 2f / 3f, width, height / 3f, bottomPaint);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return new MemoryStream(data.ToArray());
    }

    private static MemoryStream CreatePdf()
    {
        var stream = new MemoryStream();
        using (var document = new PdfDocument())
        {
            document.Pages.Add();
            document.Save(stream);
        }
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream CreateWordDocument()
    {
        var stream = new MemoryStream();
        using (var document = new WordDocument())
        {
            var section = document.AddSection();
            section.AddParagraph().AppendText("Contentverse thumbnail test");
            document.Save(stream, FormatType.Docx);
        }
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream CreateSpreadsheet()
    {
        var stream = new MemoryStream();
        using (var engine = new ExcelEngine())
        {
            var workbook = engine.Excel.Workbooks.Create(1);
            try
            {
                workbook.Worksheets[0].Range["A1"].Text = "Contentverse thumbnail test";
                workbook.SaveAs(stream);
            }
            finally
            {
                workbook.Close();
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream CreateTiff()
    {
        var stream = new MemoryStream();
        using var image = new MagickImage(MagickColors.CornflowerBlue, 640, 480)
        {
            Format = MagickFormat.Tiff
        };
        image.Write(stream);
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream CreateZip()
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("Invoices/2026/invoice-001.pdf");
            archive.CreateEntry("Invoices/2026/readme.txt");
        }
        stream.Position = 0;
        return stream;
    }
}
