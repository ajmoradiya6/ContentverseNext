using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Syncfusion.Licensing;
using ConversionLab;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5188");
builder.Configuration.AddUserSecrets<Program>(optional: true).AddEnvironmentVariables();
var license = builder.Configuration["Syncfusion:LicenseKey"];
// Reuse only the local API's Syncfusion setting; never copy or return any secrets.
foreach (var name in new[] { "appsettings.Development.json", "appsettings.json" })
{
    var path = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "../../src/Contentverse.Api", name));
    if (!string.IsNullOrWhiteSpace(license) || !File.Exists(path)) continue;
    using var settings = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    if (settings.RootElement.TryGetProperty("Syncfusion", out var section) && section.TryGetProperty("LicenseKey", out var key)) license = key.GetString();
}
if (!string.IsNullOrWhiteSpace(license)) SyncfusionLicenseProvider.RegisterLicense(license);
if (args.Contains("--self-test"))
{
    Samples.Verify(Path.Combine(builder.Environment.ContentRootPath, "samples"));
    return;
}
const long maximum = 64L * 1024 * 1024;
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maximum + 1024 * 1024);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maximum + 1024 * 1024);
var app = builder.Build();
var gate = new SemaphoreSlim(1, 1);
var results = new ConcurrentDictionary<Guid, ConversionResult>();
void Prune()
{
    foreach (var entry in results.Where(entry => entry.Value.Created < DateTimeOffset.UtcNow.AddMinutes(-30))) results.TryRemove(entry.Key, out _);
}
app.Use(async (context, next) =>
{
    if (context.Connection.RemoteIpAddress is { } address && !System.Net.IPAddress.IsLoopback(address))
    { context.Response.StatusCode = 403; return; }
    context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/status", () => { Prune(); return Results.Ok(new { app = "ContentverseConversionLab", licensed = !string.IsNullOrWhiteSpace(license), storedBytes = results.Values.Sum(x => x.Pdf.LongLength), retainedResults = results.Count, maximumBytes = maximum }); });
async Task<IResult> ConvertFile(byte[] bytes, string name, string profile, CancellationToken ct)
{
    if (bytes.Length == 0 || bytes.LongLength > maximum) return Results.BadRequest(new { error = "Choose a non-empty file up to 64 MiB." });
    if (profile is not ("standard" or "compact")) return Results.BadRequest(new { error = "Unknown conversion profile." });
    var total = Stopwatch.StartNew();
    await gate.WaitAsync(ct);
    try
    {
        Prune();
        var watch = Stopwatch.StartNew();
        var output = Converter.Convert(bytes, name, profile == "compact");
        watch.Stop();
        // Bounded, disposable preview cache. Originals are never stored by this app.
        while (results.Count >= 10 || results.Values.Sum(x => x.Pdf.LongLength) + output.Pdf.LongLength > 256L * 1024 * 1024)
        {
            var oldest = results.OrderBy(x => x.Value.Created).FirstOrDefault();
            if (oldest.Value is null) return Results.BadRequest(new { error = "Output exceeds the 256 MiB preview cache limit." });
            results.TryRemove(oldest.Key, out _);
        }
        var id = Guid.NewGuid();
        var result = new ConversionResult(output.Pdf, name, DateTimeOffset.UtcNow);
        results[id] = result;
        return Results.Ok(new {
            id, name, profile, inputBytes = bytes.LongLength, outputBytes = output.Pdf.LongLength,
            combinedBytes = bytes.LongLength + output.Pdf.LongLength, output.Pages,
            conversionMs = Math.Round(watch.Elapsed.TotalMilliseconds, 1),
            serverMs = Math.Round(total.Elapsed.TotalMilliseconds, 1), output.Notes,
            pdfUrl = $"/api/results/{id}/pdf"
        });
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
        app.Logger.LogWarning("Conversion failed: {Type}", exception.GetType().Name);
        return Results.BadRequest(new { error = exception is NotSupportedException or InvalidDataException
            ? exception.Message : "Conversion failed. The file may be encrypted, damaged, or use unsupported features. Try another sample." });
    }
    finally { gate.Release(); }
}
app.MapPost("/api/convert", async (HttpRequest request, CancellationToken ct) =>
{
    var form = await request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null || file.Length > maximum) return Results.BadRequest(new { error = "Select a file up to 64 MiB." });
    using var stream = new MemoryStream();
    await file.CopyToAsync(stream, ct);
    return await ConvertFile(stream.ToArray(), Path.GetFileName(file.FileName), form["profile"].ToString(), ct);
}).DisableAntiforgery();
app.MapPost("/api/demo/{name}", async (string name, string profile, CancellationToken ct) =>
{
    var demo = Samples.Create(name);
    return demo is null ? Results.NotFound() : await ConvertFile(demo.Value.Bytes, demo.Value.Name, profile, ct);
});
app.MapGet("/api/results/{id:guid}/pdf", (Guid id) =>
{
    Prune();
    return results.TryGetValue(id, out var result)
        ? Results.File(result.Pdf, "application/pdf", enableRangeProcessing: true)
        : Results.NotFound(new { error = "This preview expired or was cleared. Convert the file again." });
});
app.MapDelete("/api/results", () => { results.Clear(); return Results.NoContent(); });
app.Run();
record ConversionResult(byte[] Pdf, string Name, DateTimeOffset Created);
