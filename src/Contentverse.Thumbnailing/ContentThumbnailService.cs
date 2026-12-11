using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Contentverse.Contracts.Jobs;
using ImageMagick;
using Microsoft.Extensions.Caching.Memory;
using SkiaSharp;
using Syncfusion.DocIO;
using Syncfusion.DocIO.DLS;
using Syncfusion.DocIORenderer;
using Syncfusion.Pdf;
using Syncfusion.PdfToImageConverter;
using Syncfusion.XlsIO;
using Syncfusion.XlsIORenderer;

namespace Contentverse.Thumbnailing;

public sealed record ContentThumbnail(byte[] Bytes, string ContentType, string EntityTag);

public sealed record ContentThumbnailOptions(
    string FFmpegPath = "ffmpeg",
    int VideoTimeoutSeconds = 10);

public interface IContentThumbnailService
{
    ValueTask<ContentThumbnail> RenderAsync(
        Stream source,
        string fileName,
        string mediaType,
        string revisionKey,
        CancellationToken cancellationToken = default);

    ValueTask<ContentThumbnail> RenderPreviewAsync(
        Stream source,
        string fileName,
        string mediaType,
        string revisionKey,
        CancellationToken cancellationToken = default);

    ValueTask<ContentThumbnail> RenderWorkstationThumbnailAsync(
        Stream source,
        string fileName,
        string mediaType,
        string revisionKey,
        CancellationToken cancellationToken = default);
}

public sealed class ContentThumbnailService : IContentThumbnailService
{
    private const int CanvasWidth = 180;
    private const int CanvasHeight = 112;
    private const int PreviewWidth = 1400;
    private const int PreviewHeight = 1000;
    private const int TextReadLimit = 64 * 1024;
    public const string ProfileVersion = ThumbnailGenerationJob.CurrentProfile;
    private static readonly SemaphoreSlim RenderGate = new(
        Math.Clamp(Environment.ProcessorCount / 2, 1, 2));
    private static readonly Regex HtmlTag = new("<[^>]+>", RegexOptions.Compiled);
    private readonly IMemoryCache cache;
    private readonly string ffmpegPath;
    private readonly TimeSpan videoTimeout;

    static ContentThumbnailService()
    {
        // MSG RTF bodies and legacy EML charsets require Windows code pages in every host.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ContentThumbnailService(IMemoryCache cache, ContentThumbnailOptions? options = null)
    {
        this.cache = cache;
        options ??= new ContentThumbnailOptions();
        ffmpegPath = string.IsNullOrWhiteSpace(options.FFmpegPath) ? "ffmpeg" : options.FFmpegPath.Trim();
        videoTimeout = TimeSpan.FromSeconds(Math.Clamp(
            options.VideoTimeoutSeconds,
            2,
            30));
    }

    public async ValueTask<ContentThumbnail> RenderAsync(
        Stream source,
        string fileName,
        string mediaType,
        string revisionKey,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"content-thumbnail:{ProfileVersion}:{revisionKey}";
        if (cache.TryGetValue(cacheKey, out ContentThumbnail? cached) && cached is not null) return cached;

        await RenderGate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out cached) && cached is not null) return cached;
            cancellationToken.ThrowIfCancellationRequested();
            ContentThumbnail? thumbnail = null;
            try
            {
                var normalizedMediaType = NormalizeMediaType(mediaType);
                var extension = Path.GetExtension(fileName).ToLowerInvariant();
                thumbnail = normalizedMediaType switch
                {
                    "application/pdf" => RenderPdf(source, revisionKey),
                    _ when IsWord(normalizedMediaType, extension) => RenderWord(source, fileName, revisionKey),
                    _ when IsSpreadsheet(normalizedMediaType, extension) => RenderSpreadsheet(source, revisionKey),
                    _ when IsVideo(normalizedMediaType, extension) =>
                        await RenderVideoAsync(source, revisionKey, cancellationToken),
                    _ when IsText(normalizedMediaType, extension) => RenderText(source, revisionKey),
                    _ when extension == ".ico" => RenderTiff(source, revisionKey),
                    _ when extension == ".svg" => RenderSvg(source, revisionKey),
                    _ when IsTiff(normalizedMediaType, extension) => RenderTiff(source, revisionKey),
                    _ when IsEmail(normalizedMediaType, extension) => RenderEmail(source, extension, revisionKey),
                    _ when IsZip(normalizedMediaType, extension) => RenderZip(source, revisionKey),
                    _ when IsRaster(normalizedMediaType, extension) => RenderRaster(source, revisionKey),
                    _ => null
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
            {
                thumbnail = null;
            }

            thumbnail ??= RenderFormatFallback(fileName, revisionKey);
            cache.Set(cacheKey, thumbnail, new MemoryCacheEntryOptions
            {
                SlidingExpiration = TimeSpan.FromMinutes(30),
                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(8)
            });
            return thumbnail;
        }
        finally
        {
            RenderGate.Release();
        }
    }

    public async ValueTask<ContentThumbnail> RenderPreviewAsync(
        Stream source,
        string fileName,
        string mediaType,
        string revisionKey,
        CancellationToken cancellationToken = default)
    {
        const string previewProfile = "content-shaped-v2";
        var previewRevisionKey = $"{revisionKey}-{previewProfile}";
        var cacheKey = $"content-preview:{previewProfile}:{revisionKey}";
        if (cache.TryGetValue(cacheKey, out ContentThumbnail? cached) && cached is not null) return cached;

        await RenderGate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out cached) && cached is not null) return cached;
            cancellationToken.ThrowIfCancellationRequested();
            ContentThumbnail? preview = null;
            try
            {
                var normalizedMediaType = NormalizeMediaType(mediaType);
                var extension = Path.GetExtension(fileName).ToLowerInvariant();
                preview = normalizedMediaType switch
                {
                    "application/pdf" => RenderPdf(source, previewRevisionKey, PreviewWidth, PreviewHeight, 82, fitCanvasToContent: true),
                    _ when IsTiff(normalizedMediaType, extension) => RenderTiff(source, previewRevisionKey, PreviewWidth, PreviewHeight, 82, fitCanvasToContent: true),
                    _ when IsRaster(normalizedMediaType, extension) => RenderRaster(source, previewRevisionKey, PreviewWidth, PreviewHeight, 82, fitCanvasToContent: true),
                    _ => null
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
            {
                preview = null;
            }

            preview ??= RenderFormatFallback(fileName, revisionKey);
            cache.Set(cacheKey, preview, new MemoryCacheEntryOptions
            {
                SlidingExpiration = TimeSpan.FromMinutes(30),
                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(8)
            });
            return preview;
        }
        finally
        {
            RenderGate.Release();
        }
    }

    public async ValueTask<ContentThumbnail> RenderWorkstationThumbnailAsync(
        Stream source,
        string fileName,
        string mediaType,
        string revisionKey,
        CancellationToken cancellationToken = default)
    {
        const string thumbnailProfile = "workstation-content-shaped-v2";
        var thumbnailRevisionKey = $"{revisionKey}-{thumbnailProfile}";
        var cacheKey = $"content-thumbnail:{thumbnailProfile}:{revisionKey}";
        if (cache.TryGetValue(cacheKey, out ContentThumbnail? cached) && cached is not null) return cached;

        await RenderGate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out cached) && cached is not null) return cached;
            cancellationToken.ThrowIfCancellationRequested();
            ContentThumbnail? thumbnail = null;
            try
            {
                var normalizedMediaType = NormalizeMediaType(mediaType);
                var extension = Path.GetExtension(fileName).ToLowerInvariant();
                thumbnail = normalizedMediaType switch
                {
                    "application/pdf" => RenderPdf(source, thumbnailRevisionKey, CanvasWidth, CanvasHeight, 66, fitCanvasToContent: true),
                    _ when IsTiff(normalizedMediaType, extension) => RenderTiff(source, thumbnailRevisionKey, CanvasWidth, CanvasHeight, 66, fitCanvasToContent: true),
                    _ when IsRaster(normalizedMediaType, extension) => RenderRaster(source, thumbnailRevisionKey, CanvasWidth, CanvasHeight, 66, fitCanvasToContent: true),
                    _ => null
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
            {
                thumbnail = null;
            }

            thumbnail ??= RenderFormatFallback(fileName, thumbnailRevisionKey);
            cache.Set(cacheKey, thumbnail, new MemoryCacheEntryOptions
            {
                SlidingExpiration = TimeSpan.FromMinutes(30),
                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(8)
            });
            return thumbnail;
        }
        finally
        {
            RenderGate.Release();
        }
    }

    private static ContentThumbnail? RenderPdf(Stream source, string revisionKey,
        int canvasWidth = CanvasWidth, int canvasHeight = CanvasHeight, int quality = 58,
        bool fitCanvasToContent = false)
    {
        source.Position = 0;
        using var converter = new PdfToImageConverter();
        converter.Load(source);
        if (converter.PageCount < 1) return null;
        using var firstPage = converter.Convert(
            pageIndex: 0,
            keepTransparency: false,
            isSkipAnnotations: false);
        return firstPage is null ? null : RenderRaster(firstPage, revisionKey, canvasWidth, canvasHeight, quality, fitCanvasToContent);
    }

    private static ContentThumbnail? RenderWord(Stream source, string fileName, string revisionKey)
    {
        source.Position = 0;
        using var document = new WordDocument(source, ResolveWordFormat(fileName));
        using var renderer = new DocIORenderer();
        using var pdf = renderer.ConvertToPDF(document);
        using var pdfStream = new MemoryStream();
        pdf.Save(pdfStream);
        pdfStream.Position = 0;
        return RenderPdf(pdfStream, revisionKey);
    }

    private static ContentThumbnail? RenderSpreadsheet(Stream source, string revisionKey)
    {
        source.Position = 0;
        using var engine = new ExcelEngine();
        var workbook = engine.Excel.Workbooks.Open(source);
        try
        {
            if (workbook.Worksheets.Count < 1) return null;
            var renderer = new XlsIORenderer();
            using var pdf = renderer.ConvertToPDF(workbook.Worksheets[0]);
            using var pdfStream = new MemoryStream();
            pdf.Save(pdfStream);
            pdfStream.Position = 0;
            return RenderPdf(pdfStream, revisionKey);
        }
        finally
        {
            workbook.Close();
        }
    }

    private async ValueTask<ContentThumbnail?> RenderVideoAsync(
        Stream source,
        string revisionKey,
        CancellationToken cancellationToken)
    {
        source.Position = 0;
        var start = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "error", "-i", "pipe:0",
            "-vf", "thumbnail=60,scale=180:112:force_original_aspect_ratio=decrease,pad=180:112:(ow-iw)/2:(oh-ih)/2:color=0xf8f8fb",
            "-frames:v", "1", "-f", "image2pipe", "-vcodec", "png", "pipe:1"
        }) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        if (!process.Start()) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(videoTimeout);
        try
        {
            await using var output = new MemoryStream();
            await using var diagnostics = new MemoryStream();
            var inputTask = source.CopyToAsync(process.StandardInput.BaseStream, timeout.Token);
            var outputTask = CopyBoundedAsync(process.StandardOutput.BaseStream, output, 4 * 1024 * 1024,
                timeout.Token);
            var errorTask = CopyBoundedAsync(process.StandardError.BaseStream, diagnostics, 64 * 1024,
                timeout.Token);
            await inputTask;
            process.StandardInput.Close();
            await Task.WhenAll(outputTask, errorTask, process.WaitForExitAsync(timeout.Token));
            if (process.ExitCode != 0 || output.Length == 0) return null;
            output.Position = 0;
            return RenderRaster(output, revisionKey);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return null;
        }
        catch (InvalidDataException)
        {
            TryKill(process);
            return null;
        }
        finally
        {
            if (!process.HasExited) TryKill(process);
        }
    }

    private static ContentThumbnail? RenderText(Stream source, string revisionKey)
    {
        var text = ReadSafeText(source, TextReadLimit);
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = WebUtility.HtmlDecode(HtmlTag.Replace(text, " "));
        return RenderTextCard([.. SplitPreviewLines(text, 7)], revisionKey, "TEXT");
    }

    private static ContentThumbnail? RenderEmail(Stream source, string extension, string revisionKey)
    {
        source.Position = 0;
        var email = EmailDocumentReader.Read(source, "message" + extension);
        var converter = new Syncfusion.HtmlConverter.HtmlToPdfConverter
        {
            ConverterSettings = new Syncfusion.HtmlConverter.BlinkConverterSettings
            {
                EnableJavaScript = false,
                EnableLocalFileAccess = false,
                ConversionTimeout = 30000,
                ViewPortSize = new(900, 560),
                CropRegion = new(0, 0, 900, 560)
            }
        };
        // Capture only the first screen of sanitized email HTML, without generating a PDF.
        var rendered = converter.ConvertToImage(email.Html, "");
        using var bytes = new MemoryStream(rendered.ImageData, writable: false);
        return RenderRaster(bytes, revisionKey);
    }
    private static ContentThumbnail? RenderSvg(Stream source, string revisionKey)
    {
        source.Position = 0;
        using var safe = new MemoryStream(NativeImagePreview.SanitizeSvg(source));
        return RenderTiff(safe, revisionKey);
    }
    private static ContentThumbnail? RenderTiff(Stream source, string revisionKey,
        int canvasWidth = CanvasWidth, int canvasHeight = CanvasHeight, int quality = 58,
        bool fitCanvasToContent = false)
    {
        source.Position = 0;
        var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        using var image = new MagickImage(source, settings);
        image.AutoOrient();
        image.Format = MagickFormat.Png;
        using var png = new MemoryStream();
        image.Write(png);
        png.Position = 0;
        return RenderRaster(png, revisionKey, canvasWidth, canvasHeight, quality, fitCanvasToContent);
    }

    private static ContentThumbnail? RenderZip(Stream source, string revisionKey)
    {
        source.Position = 0;
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var entries = archive.Entries.Take(1001).ToArray();
        var lines = new List<string>
        {
            entries.Length > 1000 ? "1,000+ items" : $"{entries.Length} item{(entries.Length == 1 ? "" : "s")}"
        };
        lines.AddRange(entries.Take(6).Select(entry => SafeArchiveName(entry.FullName)));
        return RenderTextCard(lines, revisionKey, "ZIP");
    }

    private static ContentThumbnail? RenderRaster(Stream source, string revisionKey,
        int canvasWidth = CanvasWidth, int canvasHeight = CanvasHeight, int quality = 58,
        bool fitCanvasToContent = false)
    {
        source.Position = 0;
        using var codec = SKCodec.Create(source);
        if (codec is null || codec.Info.Width < 1 || codec.Info.Height < 1) return null;

        var scale = Math.Min(1f, Math.Min(
            (float)canvasWidth / codec.Info.Width,
            (float)canvasHeight / codec.Info.Height));
        var decodedSize = codec.GetScaledDimensions(scale);
        var decodedInfo = new SKImageInfo(
            Math.Max(decodedSize.Width, 1),
            Math.Max(decodedSize.Height, 1),
            SKColorType.Bgra8888,
            SKAlphaType.Premul);
        using var decoded = new SKBitmap(decodedInfo);
        var result = codec.GetPixels(decodedInfo, decoded.GetPixels());
        if (result is not SKCodecResult.Success and not SKCodecResult.IncompleteInput) return null;

        var outputWidth = canvasWidth;
        var outputHeight = canvasHeight;
        if (fitCanvasToContent)
        {
            outputWidth = Math.Max(1, (int)Math.Round(codec.Info.Width * scale));
            outputHeight = Math.Max(1, (int)Math.Round(codec.Info.Height * scale));
        }

        using var surface = CreateSurface(outputWidth, outputHeight);
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(248, 248, 251));
        // JPEG codecs commonly decode only at discrete native scales (1/2, 1/4, 1/8).
        // GetScaledDimensions can therefore return a bitmap that is still larger than the
        // requested canvas. Always perform a final aspect-fit draw instead of centering and
        // unintentionally clipping that intermediate bitmap.
        var drawScale = Math.Min(1f, Math.Min(
            (float)outputWidth / decoded.Width,
            (float)outputHeight / decoded.Height));
        var drawWidth = decoded.Width * drawScale;
        var drawHeight = decoded.Height * drawScale;
        var left = (outputWidth - drawWidth) / 2f;
        var top = (outputHeight - drawHeight) / 2f;
        var destination = fitCanvasToContent
            ? new SKRect(0, 0, outputWidth, outputHeight)
            : new SKRect(left, top, left + drawWidth, top + drawHeight);
        canvas.DrawBitmap(decoded, destination);
        return Encode(surface, revisionKey, quality);
    }

    private static ContentThumbnail RenderTextCard(
        IReadOnlyCollection<string> lines,
        string revisionKey,
        string label)
    {
        using var surface = CreateSurface();
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        using var labelPaint = new SKPaint { Color = new SKColor(99, 71, 237), IsAntialias = true };
        using var textPaint = new SKPaint { Color = new SKColor(68, 68, 80), IsAntialias = true };
        using var labelFont = new SKFont(SKTypeface.Default, 8.5f);
        using var textFont = new SKFont(SKTypeface.Default, 8.5f);
        canvas.DrawText(label, 10, 15, SKTextAlign.Left, labelFont, labelPaint);
        var y = 31f;
        foreach (var line in lines.Take(7))
        {
            canvas.DrawText(Truncate(line, 36), 10, y, SKTextAlign.Left, textFont, textPaint);
            y += 11.5f;
        }
        return Encode(surface, revisionKey);
    }

    private static ContentThumbnail RenderFormatFallback(string fileName, string revisionKey)
    {
        var extension = Regex.Replace(
            Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant(),
            "[^A-Z0-9]",
            string.Empty);
        if (string.IsNullOrWhiteSpace(extension)) extension = "FILE";
        extension = Truncate(extension, 8);

        using var surface = CreateSurface();
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        using var borderPaint = new SKPaint
        {
            Color = new SKColor(221, 221, 230),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1
        };
        using var textPaint = new SKPaint { Color = new SKColor(92, 92, 105), IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, extension.Length > 5 ? 14 : 17);
        canvas.DrawRoundRect(new SKRect(54, 33, 126, 79), 8, 8, borderPaint);
        canvas.DrawText(extension, 90, 62, SKTextAlign.Center, font, textPaint);
        return Encode(surface, revisionKey);
    }

    private static SKSurface CreateSurface(int width = CanvasWidth, int height = CanvasHeight) => SKSurface.Create(new SKImageInfo(
        width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

    private static ContentThumbnail Encode(SKSurface surface, string revisionKey, int quality = 58)
    {
        surface.Canvas.Flush();
        using var image = surface.Snapshot();
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, quality);
        var bytes = encoded?.ToArray() ?? throw new InvalidOperationException("Thumbnail encoding failed.");
        return new ContentThumbnail(bytes, "image/webp", $"\"cv-thumb-{revisionKey}-{ProfileVersion}\"");
    }

    private static string ReadSafeText(Stream source, int byteLimit)
    {
        source.Position = 0;
        using var limited = new MemoryStream();
        var buffer = new byte[Math.Min(byteLimit, 8192)];
        var remaining = byteLimit;
        while (remaining > 0)
        {
            var read = source.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (read == 0) break;
            limited.Write(buffer, 0, read);
            remaining -= read;
        }
        limited.Position = 0;
        using var reader = new StreamReader(limited, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().Replace('\0', ' ');
    }

    private static IEnumerable<string> SplitPreviewLines(string text, int maximum)
    {
        var normalized = Regex.Replace(text, "[ \\t]+", " ");
        return normalized.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0)
            .Take(maximum);
    }

    private static string SafeArchiveName(string value)
    {
        var normalized = value.Replace('\\', '/').Trim('/');
        return string.IsNullOrWhiteSpace(normalized) ? "Folder" : Truncate(normalized, 34);
    }

    private static string Truncate(string value, int length)
        => value.Length <= length ? value : value[..Math.Max(1, length - 1)] + "…";

    private static async Task CopyBoundedAsync(
        Stream source,
        Stream destination,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Min(maximumBytes, 16_383) + 1];
        var total = 0;
        var overflow = false;
        while (true)
        {
            var remaining = maximumBytes - total;
            var readLength = overflow || remaining >= buffer.Length ? buffer.Length : remaining + 1;
            var read = await source.ReadAsync(buffer.AsMemory(0, readLength), cancellationToken);
            if (read == 0)
            {
                if (overflow) throw new InvalidDataException("Thumbnail process output exceeded the configured size limit.");
                return;
            }
            if (overflow) continue;
            if (read > remaining) { overflow = true; continue; }
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            total += read;
        }
    }

    private static void TryKill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    private static bool IsWord(string mediaType, string extension) => mediaType is
        "application/msword" or
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document" or
        "application/rtf" or "text/rtf" || extension is ".doc" or ".docx" or ".rtf";

    private static bool IsSpreadsheet(string mediaType, string extension) => mediaType is
        "application/vnd.ms-excel" or
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" or
        "text/csv" || extension is ".xls" or ".xlsx" or ".csv";

    private static bool IsVideo(string mediaType, string extension)
        => mediaType.StartsWith("video/", StringComparison.Ordinal) || extension is ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi" or ".m4v";

    private static bool IsText(string mediaType, string extension) =>
        mediaType.StartsWith("text/", StringComparison.Ordinal) ||
        mediaType is "application/xml" or "application/json" ||
        extension is ".txt" or ".log" or ".xml" or ".xsl" or ".html" or ".htm" or ".json" or ".md";

    private static bool IsTiff(string mediaType, string extension)
        => mediaType is "image/tiff" or "image/ccitt" || extension is ".tif" or ".tiff" or ".ccit";

    private static bool IsEmail(string mediaType, string extension)
        => mediaType is "message/rfc822" or "application/eml" or "application/vnd.ms-outlook" || extension is ".eml" or ".msg";

    private static bool IsZip(string mediaType, string extension)
        => mediaType is "application/zip" or "application/x-zip-compressed" || extension == ".zip";

    private static bool IsRaster(string mediaType, string extension)
        => mediaType is "image/jpeg" or "image/png" or "image/webp" or "image/gif" or "image/bmp" ||
           extension is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp";

    private static FormatType ResolveWordFormat(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".doc" or ".dot" => FormatType.Doc,
            ".rtf" => FormatType.Rtf,
            _ => FormatType.Docx
        };

    private static string NormalizeMediaType(string mediaType)
        => mediaType.Split(';', 2)[0].Trim().ToLowerInvariant();
}
