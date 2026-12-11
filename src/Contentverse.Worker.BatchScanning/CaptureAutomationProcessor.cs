using System.Diagnostics;
using System.Text.Json;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Repository;
using Microsoft.Extensions.Options;

namespace Contentverse.Worker.BatchScanning;

public sealed class CaptureAutomationOptions
{
    public bool Enabled { get; set; }
    public string TesseractPath { get; set; } = "tesseract";
    public string Language { get; set; } = "eng";
    public int TimeoutSeconds { get; set; } = 600;
    public int MaximumOutputBytes { get; set; } = 16 * 1024 * 1024;
}

public sealed record CaptureAutomationPage(
    int Ordinal,
    string FileName,
    string MediaType,
    string LocalPath,
    int SubPageOrdinal = 1);

public sealed record CaptureDerivedArtifact(
    string LocalPath,
    string FileName,
    string MediaType,
    DocumentArtifactType ArtifactType,
    int Ordinal);

public sealed record CaptureAutomationOutcome(
    bool Applied,
    decimal Confidence,
    bool RequiresReview,
    string ReasonCode,
    string ResultJson,
    IReadOnlyList<CaptureOcrPageResult> PageResults,
    IReadOnlyList<CaptureDerivedArtifact> DerivedArtifacts);

public interface ICaptureAutomationProcessor
{
    ValueTask<CaptureAutomationOutcome> ProcessAsync(
        CaptureSession session,
        IReadOnlyList<CaptureAutomationPage> pages,
        CancellationToken cancellationToken = default);
}

public sealed class TesseractCaptureAutomationProcessor(
    IOptions<CaptureAutomationOptions> options,
    ILogger<TesseractCaptureAutomationProcessor> logger) : ICaptureAutomationProcessor
{
    private static readonly HashSet<string> SupportedImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/tiff"
    };

    private readonly CaptureAutomationOptions _options = options.Value;

    public async ValueTask<CaptureAutomationOutcome> ProcessAsync(
        CaptureSession session,
        IReadOnlyList<CaptureAutomationPage> pages,
        CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            return NotApplied("AutomationDisabled", pages);

        if (!CaptureSessionSettings.RequiresTextRecognition(session.ScannerSettings))
            return NotApplied("TextRecognitionNotRequested", pages);

        if (pages.Any(page => !SupportedImageTypes.Contains(page.MediaType)))
            return NotApplied("InputAlreadyDocumentOrUnsupportedForOcr", pages);

        if (string.IsNullOrWhiteSpace(_options.TesseractPath))
            throw new InvalidOperationException("CaptureAutomation:TesseractPath is required when automation is enabled.");
        if (_options.TimeoutSeconds is < 10 or > 7200)
            throw new InvalidOperationException("CaptureAutomation:TimeoutSeconds must be between 10 and 7200.");
        if (_options.MaximumOutputBytes is < 64 * 1024 or > 64 * 1024 * 1024)
            throw new InvalidOperationException("CaptureAutomation:MaximumOutputBytes must be between 64 KiB and 64 MiB.");

        var root = Path.GetDirectoryName(pages[0].LocalPath)
            ?? throw new InvalidOperationException("Capture automation working directory is unavailable.");
        var inputList = Path.Combine(root, "ocr-input.txt");
        var outputBase = Path.Combine(root,
            $"searchable-document-{pages.Min(page => page.Ordinal):D6}-{pages.Max(page => page.Ordinal):D6}");
        var orderedPages = pages.OrderBy(page => page.Ordinal).ThenBy(page => page.SubPageOrdinal).ToArray();
        await File.WriteAllLinesAsync(inputList, orderedPages.Select(page => page.LocalPath), cancellationToken);

        var confidenceSamples = new List<decimal>();
        var renderedResults = new List<(CaptureAutomationPage Page, CaptureOcrPageResult Result, IReadOnlyList<decimal> Samples)>(pages.Count);
        foreach (var page in orderedPages)
        {
            var tsv = await RunAsync([page.LocalPath, "stdout", "-l", Language(), "tsv"], captureOutput: true, cancellationToken);
            var samples = CaptureAutomationPolicy.ParseTesseractWordConfidences(tsv);
            confidenceSamples.AddRange(samples);
            renderedResults.Add((page, CaptureAutomationPolicy.ParseTesseractPageResult(page.Ordinal, tsv), samples));
        }
        var pageResults = renderedResults.GroupBy(item => item.Page.Ordinal).OrderBy(group => group.Key)
            .Select(group => new CaptureOcrPageResult(
                group.Key,
                string.Join(Environment.NewLine + "--- PDF PAGE ---" + Environment.NewLine,
                    group.OrderBy(item => item.Page.SubPageOrdinal).Select(item => item.Result.Text)),
                group.SelectMany(item => item.Samples).DefaultIfEmpty(0m).Average()))
            .ToArray();

        var contentSearchMode = CaptureSessionSettings.ContentSearch(session.ScannerSettings);
        var pdfPath = outputBase + ".pdf";
        var textPath = outputBase + ".txt";
        if (contentSearchMode != CaptureContentSearchMode.Disabled)
        {
            await RunAsync([inputList, outputBase, "-l", Language(), "pdf", "txt"], captureOutput: false, cancellationToken);
            if (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length == 0)
                throw new InvalidOperationException("Tesseract did not produce a searchable PDF.");
        }

        var confidence = confidenceSamples.Count == 0
            ? 0m
            : decimal.Round(confidenceSamples.Average(), 4, MidpointRounding.AwayFromZero);
        var confidenceControlsAutomation = CaptureSessionSettings.UsesOcrMetadata(session.ScannerSettings) ||
            CaptureSessionSettings.UsesMixedDocumentTypes(session.ScannerSettings);
        var requiresReview = confidenceControlsAutomation && CaptureAutomationPolicy.RequiresReview(
            confidence, session.AutomaticProcessingThreshold, session.ReviewApproved);
        var reasonCode = requiresReview ? "OcrConfidenceBelowThreshold" : "OcrConfidenceAccepted";
        var result = JsonSerializer.Serialize(new
        {
            provider = "Tesseract",
            language = Language(),
            sourcePageCount = pageResults.Length,
            renderedPageCount = pages.Count,
            wordCount = confidenceSamples.Count,
            confidence,
            threshold = session.AutomaticProcessingThreshold,
            metadataPopulationMode = CaptureSessionSettings.MetadataMode(session.ScannerSettings).ToString(),
            contentSearchMode = contentSearchMode.ToString(),
            requiresReview,
            reasonCode
        });

        var artifacts = new List<CaptureDerivedArtifact>();
        if (contentSearchMode != CaptureContentSearchMode.Disabled)
            artifacts.Add(new(pdfPath, "searchable-document.pdf", "application/pdf", DocumentArtifactType.Preview, pages.Count));
        if (contentSearchMode == CaptureContentSearchMode.Repository &&
            File.Exists(textPath) && new FileInfo(textPath).Length > 0)
            artifacts.Add(new(textPath, "ocr-text.txt", "text/plain", DocumentArtifactType.ExtractedText, pages.Count + 1));

        logger.LogInformation(
            "Capture OCR completed for session {SessionId}: confidence {Confidence}, threshold {Threshold}, review {RequiresReview}.",
            session.SessionId, confidence, session.AutomaticProcessingThreshold, requiresReview);
        return new(true, confidence, requiresReview, reasonCode, result, pageResults, artifacts);
    }

    private CaptureAutomationOutcome NotApplied(string reasonCode, IReadOnlyList<CaptureAutomationPage> pages)
    {
        var result = JsonSerializer.Serialize(new
        {
            provider = "PassThrough",
            pageCount = pages.Count,
            confidence = 1m,
            requiresReview = false,
            reasonCode
        });
        return new(false, 1m, false, reasonCode, result,
            pages.Select(page => new CaptureOcrPageResult(page.Ordinal, string.Empty, 1m)).ToArray(), []);
    }

    private string Language() => string.IsNullOrWhiteSpace(_options.Language) ? "eng" : _options.Language.Trim();

    private async Task<string> RunAsync(
        IReadOnlyList<string> arguments,
        bool captureOutput,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = _options.TesseractPath,
            UseShellExecute = false,
            RedirectStandardOutput = captureOutput,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Tesseract could not be started.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"Tesseract is unavailable at '{_options.TesseractPath}'. Install it or disable CaptureAutomation.", exception);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        var standardOutput = captureOutput
            ? BoundedProcessOutput.ReadUtf8Async(process.StandardOutput.BaseStream, _options.MaximumOutputBytes,
                "Tesseract OCR", () => TryKill(process), timeout.Token)
            : Task.FromResult(string.Empty);
        var standardError = BoundedProcessOutput.ReadUtf8Async(process.StandardError.BaseStream, 64 * 1024,
            "Tesseract diagnostic", () => TryKill(process), timeout.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), standardOutput, standardError);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException($"Tesseract exceeded the {_options.TimeoutSeconds}-second capture timeout.");
        }

        var output = await standardOutput;
        var error = await standardError;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Tesseract failed with exit code {process.ExitCode}: {Limit(error, 2000)}");
        return output;
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* Best effort cleanup after timeout. */ }
    }

    private static string Limit(string value, int maximum) => value.Length <= maximum ? value : value[..maximum];
}
