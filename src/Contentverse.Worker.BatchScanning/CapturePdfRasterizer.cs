using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace Contentverse.Worker.BatchScanning;

public sealed class CapturePdfRasterizationOptions
{
    public bool Enabled { get; set; }
    public string ExecutablePath { get; set; } = "pdftoppm";
    public int Dpi { get; set; } = 300;
    public int MaximumDimensionPixels { get; set; } = 4096;
    public int MaximumPages { get; set; } = 500;
    public long MaximumRenderedBytes { get; set; } = 1024L * 1024 * 1024;
    public int TimeoutSeconds { get; set; } = 600;
}

public sealed record CapturePdfRasterizedPage(int PageNumber, string LocalPath);

public interface ICapturePdfRasterizer
{
    bool Enabled { get; }
    ValueTask<IReadOnlyList<CapturePdfRasterizedPage>> RenderAsync(
        string pdfPath, string outputDirectory, string outputName,
        CancellationToken cancellationToken = default);
}

public sealed class PopplerCapturePdfRasterizer(
    IOptions<CapturePdfRasterizationOptions> options,
    ILogger<PopplerCapturePdfRasterizer> logger) : ICapturePdfRasterizer
{
    private readonly CapturePdfRasterizationOptions _options = options.Value;
    public bool Enabled => _options.Enabled;

    public async ValueTask<IReadOnlyList<CapturePdfRasterizedPage>> RenderAsync(
        string pdfPath, string outputDirectory, string outputName,
        CancellationToken cancellationToken = default)
    {
        if (!Enabled) return [];
        ValidateOptions();
        Directory.CreateDirectory(outputDirectory);
        var prefix = Path.Combine(outputDirectory, outputName);
        var start = new ProcessStartInfo
        {
            FileName = _options.ExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
        {
            "-png", "-r", _options.Dpi.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-scale-to", _options.MaximumDimensionPixels.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-f", "1", "-l", (_options.MaximumPages + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            pdfPath, prefix
        }) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("PDF rasterizer could not be started.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"PDF rasterization is enabled but Poppler pdftoppm is unavailable at '{_options.ExecutablePath}'.", exception);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        var standardOutput = BoundedProcessOutput.ReadUtf8Async(process.StandardOutput.BaseStream, 64 * 1024,
            "PDF rasterizer standard", () => TryKill(process), timeout.Token);
        var standardError = BoundedProcessOutput.ReadUtf8Async(process.StandardError.BaseStream, 64 * 1024,
            "PDF rasterizer diagnostic", () => TryKill(process), timeout.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), standardOutput, standardError);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException($"PDF rasterization exceeded the {_options.TimeoutSeconds}-second timeout.");
        }
        _ = await standardOutput;
        var error = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidDataException($"PDF rasterization failed with exit code {process.ExitCode}: {Limit(error, 2000)}");

        var files = Directory.EnumerateFiles(outputDirectory, outputName + "-*.png", SearchOption.TopDirectoryOnly)
            .Select(path => new CapturePdfRasterizedPage(PageNumber(path, outputName), path))
            .OrderBy(page => page.PageNumber).ToArray();
        if (files.Length == 0) throw new InvalidDataException("PDF rasterization produced no pages.");
        if (files.Length > _options.MaximumPages)
            throw new InvalidDataException($"PDF exceeds the configured {_options.MaximumPages}-page rasterization limit.");
        var totalBytes = files.Sum(page => new FileInfo(page.LocalPath).Length);
        if (totalBytes > _options.MaximumRenderedBytes)
            throw new InvalidDataException("Rendered PDF pages exceed the configured temporary-data limit.");
        if (!files.Select(page => page.PageNumber).SequenceEqual(Enumerable.Range(1, files.Length)))
            throw new InvalidDataException("PDF rasterization produced a non-contiguous page sequence.");

        logger.LogInformation("Rasterized PDF {PdfName} into {PageCount} bounded PNG pages.",
            Path.GetFileName(pdfPath), files.Length);
        return files;
    }

    private void ValidateOptions()
    {
        if (string.IsNullOrWhiteSpace(_options.ExecutablePath))
            throw new InvalidOperationException("CapturePdfRasterization:ExecutablePath is required.");
        if (_options.Dpi is < 72 or > 600) throw new InvalidOperationException("PDF rasterization DPI must be between 72 and 600.");
        if (_options.MaximumDimensionPixels is < 1000 or > 10000)
            throw new InvalidOperationException("PDF rasterization maximum dimension must be between 1,000 and 10,000 pixels.");
        if (_options.MaximumPages is < 1 or > 5000) throw new InvalidOperationException("PDF rasterization page limit must be between 1 and 5,000.");
        if (_options.MaximumRenderedBytes is < 16L * 1024 * 1024 or > 10L * 1024 * 1024 * 1024)
            throw new InvalidOperationException("PDF rasterization temporary-data limit is invalid.");
        if (_options.TimeoutSeconds is < 10 or > 7200) throw new InvalidOperationException("PDF rasterization timeout must be between 10 and 7,200 seconds.");
    }

    public static int PageNumber(string path, string outputName)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        var prefix = outputName + "-";
        return stem.StartsWith(prefix, StringComparison.Ordinal) &&
               int.TryParse(stem[prefix.Length..], out var value) && value > 0
            ? value
            : throw new InvalidDataException($"Unexpected rasterized PDF page name '{Path.GetFileName(path)}'.");
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* Best effort cleanup after timeout. */ }
    }

    private static string Limit(string value, int maximum) => value.Length <= maximum ? value : value[..maximum];
}
