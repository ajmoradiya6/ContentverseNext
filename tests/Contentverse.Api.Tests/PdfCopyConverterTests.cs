using System.Text;
using ImageMagick;
using Syncfusion.Pdf.Parsing;
using Syncfusion.Pdf;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class PdfCopyConverterTests
{
    [Theory]
    [InlineData(MagickFormat.Png, "image.png")]
    [InlineData(MagickFormat.Jpeg, "image.jpg")]
    [InlineData(MagickFormat.Bmp, "image.bmp")]
    [InlineData(MagickFormat.WebP, "image.webp")]
    public void Image_copy_is_readable_and_preserves_dimensions(MagickFormat format, string name)
    {
        using var image = new MagickImage(MagickColors.White, 600, 300);
        image.Density = new Density(150, 150, DensityUnit.PixelsPerInch);
        var bytes = image.ToByteArray(format);
        using var source = new MemoryStream(bytes);
        using var pdf = new PdfLoadedDocument(PdfCopyConverter.Convert(source, name));
        Assert.Single(pdf.Pages.Cast<PdfLoadedPage>());
        Assert.True(pdf.Pages[0].Size.Width > pdf.Pages[0].Size.Height);
        Assert.Equal(bytes, source.ToArray());
        if (format is MagickFormat.Png or MagickFormat.Jpeg)
        {
            Assert.InRange(pdf.Pages[0].Size.Width, 287, 289);
            Assert.InRange(pdf.Pages[0].Size.Height, 143, 145);
        }
    }

    [Theory]
    [InlineData("file_example_favicon.ico")]
    [InlineData("file_example_SVG_30kB.svg")]
    public void Customer_icon_and_svg_convert_to_pdf(string name)
    {
        var directory = Environment.GetEnvironmentVariable("CONTENTVERSE_IMAGE_SAMPLES");
        if (string.IsNullOrEmpty(directory)) return;
        using var file = File.OpenRead(Path.Combine(directory, name));
        using var source = new MemoryStream();
        if (name.EndsWith(".svg")) source.Write(Contentverse.Thumbnailing.NativeImagePreview.SanitizeSvg(file));
        else file.CopyTo(source);
        source.Position = 0;
        using var pdf = new PdfLoadedDocument(PdfCopyConverter.Convert(source, name));
        Assert.True(pdf.Pages.Count > 0);
    }
    [Fact]
    public void Multipage_tiff_keeps_all_pages_and_preview_selects_each_page()
    {
        using var images = new MagickImageCollection();
        images.Add(new MagickImage(MagickColors.White, 320, 640));
        images.Add(new MagickImage(MagickColors.Black, 640, 320));
        using var source = new MemoryStream(images.ToByteArray(MagickFormat.Tiff));
        Assert.Equal(2, PdfCopyConverter.Inspect(source, "scan.tiff").PageCount);
        source.Position = 0;
        using var pdf = new PdfLoadedDocument(PdfCopyConverter.Convert(source, "scan.tiff"));
        Assert.Equal(2, pdf.Pages.Count);
        source.Position = 0;
        using var page = new MagickImage(PdfCopyConverter.Page(source, 2));
        Assert.Equal(640u, page.Width);
        source.Position = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfCopyConverter.Page(source, 3));
    }

    [Fact]
    public void Email_html_is_displayed_as_text_and_pdf_includes_body_and_limitation()
    {
        var bytes = Encoding.UTF8.GetBytes("From: sender@example.com\r\nTo: reviewer@example.com\r\nSubject: Test message\r\nMIME-Version: 1.0\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>Review amount 12345</p><script>alert('bad')</script><img src='https://invalid.example/pixel'>");
        using var source = new MemoryStream(bytes);
        var preview = PdfCopyConverter.Inspect(source, "mail.eml");
        Assert.Contains("Review amount 12345", preview.Text);
        Assert.DoesNotContain("<script", preview.Text);
        Assert.DoesNotContain("alert", preview.Text);
        Assert.NotNull(preview.Notice);
        source.Position = 0;
        using var pdf = new PdfLoadedDocument(PdfCopyConverter.Convert(source, "mail.eml"));
        var text = string.Join("\n", pdf.Pages.Cast<PdfLoadedPage>().Select(p => p.ExtractText()));
        Assert.Contains("Review amount 12345", text);
        Assert.DoesNotContain("alert", text);
        Assert.NotNull(preview.Html);
    }

    [Fact]
    public void Legacy_windows_encoding_is_available_before_email_parsing()
    {
        using var source = new MemoryStream(Encoding.ASCII.GetBytes(
            "From: sender@example.com\r\nSubject: Charset test\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=windows-1252\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\nAmount =80 10"));
        var preview = PdfCopyConverter.Inspect(source, "legacy.eml");
        Assert.Contains("Amount \u20ac 10", preview.Text);
        Assert.Equal(1252, Encoding.GetEncoding("Windows-1252").CodePage);
    }

    [Fact]
    public void Configured_msg_sample_can_be_previewed_and_converted()
    {
        var path = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_MSG");
        if (string.IsNullOrEmpty(path)) return;
        using var source = File.OpenRead(path);
        var preview = PdfCopyConverter.Inspect(source, "sample.msg");
        Assert.False(string.IsNullOrWhiteSpace(preview.Text));
        Assert.Contains("Subject:", preview.Text);
        source.Position = 0;
        using var pdf = new PdfLoadedDocument(PdfCopyConverter.Convert(source, "sample.msg"));
        Assert.True(pdf.Pages.Count > 0);
        Assert.Contains("Subject:", pdf.Pages[0].ExtractText());
    }

    [Fact]
    public void Excessive_page_count_is_rejected_before_conversion()
    {
        using var images = new MagickImageCollection();
        for (var i=0; i<201; i++) images.Add(new MagickImage(MagickColors.White, 1, 1));
        using var source = new MemoryStream(images.ToByteArray(MagickFormat.Tiff));
        Assert.Throws<NotSupportedException>(() => PdfCopyConverter.Convert(source, "scan.tiff"));
    }
}
