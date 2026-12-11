using Contentverse.Thumbnailing;
using System.Text;
using ImageMagick;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;


namespace Contentverse.Api;

internal sealed record SourcePreview(int PageCount, string? Text, string? Notice, string? Html = null, int AttachmentCount = 0);

internal static class PdfCopyConverter
{
    static PdfCopyConverter()
    {
        // Outlook RTF bodies and legacy MIME charsets require code pages absent from .NET defaults.
        // Register before MsgReader initializes its RTF font/encoding types.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    internal const long MaximumBytes = 64L * 1024 * 1024;
    private const int MaximumPages = 200;
    private const long MaximumPixels = 100_000_000;
    internal static readonly SemaphoreSlim Gate = new(1, 1);

    internal static SourcePreview Inspect(Stream source, string name)
    {
        if (IsEmail(name)) { var email = EmailDocumentReader.Read(source, name); return new(1, email.Text, EmailDocumentReader.Notice, email.Html, email.Attachments.Count); }
        using var images = new MagickImageCollection();
        images.Ping(source);
        Check(images);
        return new(images.Count, null, null);
    }

    internal static byte[] Page(Stream source, int page)
    {
        using (var info = new MagickImageCollection())
        {
            info.Ping(source); Check(info);
            if (page < 1 || page > info.Count) throw new ArgumentOutOfRangeException(nameof(page));
        }
        source.Position = 0;
        using var image = new MagickImage(source, new MagickReadSettings { FrameIndex = (uint)(page - 1), FrameCount = 1 });
        image.AutoOrient();
        if (image.Width > 2000 || image.Height > 2000) image.Resize(new MagickGeometry(2000, 2000) { IgnoreAspectRatio = false });
        return image.ToByteArray(MagickFormat.Png);
    }

    internal static byte[] Convert(Stream source, string name)
    {
        if (IsEmail(name))
        {
            var email = EmailDocumentReader.Read(source, name);
            var settings = new Syncfusion.HtmlConverter.BlinkConverterSettings
            {
                EnableJavaScript = false,
                ConversionTimeout = 30000,
                EnableLocalFileAccess = false
            };
            var converter = new Syncfusion.HtmlConverter.HtmlToPdfConverter { ConverterSettings = settings };
            using var pdf = converter.Convert(email.Html, "");
            return Save(pdf);
        }
        if (Path.GetExtension(name).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var svg = NativeImagePreview.SanitizeSvg(source);
            var html = "<!doctype html><html><head><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\"><style>body{margin:0}img{max-width:100%;height:auto}</style></head><body><img src=\"data:image/svg+xml;base64," + System.Convert.ToBase64String(svg) + "\"></body></html>";
            var converter = new Syncfusion.HtmlConverter.HtmlToPdfConverter
            {
                ConverterSettings = new Syncfusion.HtmlConverter.BlinkConverterSettings
                { EnableJavaScript = false, EnableLocalFileAccess = false, ConversionTimeout = 30000 }
            };
            using var pdf = converter.Convert(html, "");
            return Save(pdf);
        }
        var readSettings = new MagickReadSettings();
        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".ico": readSettings.Format = MagickFormat.Ico; break;
        }
        using (var info = new MagickImageCollection()) { info.Ping(source, readSettings); Check(info); }
        source.Position = 0;
        byte[]? jpeg = null;
        if (Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg")
        {
            using var original = new MemoryStream(); source.CopyTo(original); jpeg = original.ToArray(); source.Position = 0;
        }
        using var images = new MagickImageCollection(source, readSettings);
        Check(images);
        using var document = new PdfDocument();
        // ICO entries are alternate sizes of one icon, not document pages.
        var pages = Path.GetExtension(name).Equals(".ico", StringComparison.OrdinalIgnoreCase)
            ? images.OrderByDescending(image => (long)image.Width * image.Height).Take(1)
            : images.AsEnumerable();
        foreach (var image in pages)
        {
            var preserveJpeg = jpeg is not null && image.Orientation is OrientationType.Undefined or OrientationType.TopLeft;
            image.AutoOrient();
            var density = image.Density;
            var dpiX = density.X; var dpiY = density.Y;
            if (density.Units == DensityUnit.PixelsPerCentimeter) { dpiX *= 2.54; dpiY *= 2.54; }
            if (density.Units == DensityUnit.Undefined || !double.IsFinite(dpiX) || dpiX <= 0) dpiX = 96;
            if (density.Units == DensityUnit.Undefined || !double.IsFinite(dpiY) || dpiY <= 0) dpiY = 96;
            var width = (float)(image.Width * 72 / dpiX);
            var height = (float)(image.Height * 72 / dpiY);
            if (width < 1 || height < 1 || width > 14400 || height > 14400)
                throw new NotSupportedException("The image page dimensions are outside the supported PDF range.");
            using var pixels = new MemoryStream(preserveJpeg ? jpeg! : image.ToByteArray(MagickFormat.Png));
            using var bitmap = new PdfBitmap(pixels);
            var section = document.Sections.Add();
            section.PageSettings.Margins.All = 0;
            var size = section.PageSettings.Size; size.Width = width; size.Height = height;
            section.PageSettings.Size = size;
            section.Pages.Add().Graphics.DrawImage(bitmap, 0, 0, width, height);
        }
        return Save(document);
    }

    private static void Check(MagickImageCollection images)
    {
        if (images.Count is < 1 or > MaximumPages || images.Any(image => (long)image.Width * image.Height > MaximumPixels)
            || images.Sum(image => (long)image.Width * image.Height) > 200_000_000)
            throw new NotSupportedException("Image conversion supports up to 200 pages, 100 megapixels per page and 200 megapixels total.");
    }
    private static bool IsEmail(string name) => Path.GetExtension(name).ToLowerInvariant() is ".msg" or ".eml";
    private static byte[] Save(PdfDocument pdf) { using var result = new MemoryStream(); pdf.Save(result); return result.ToArray(); }
}
