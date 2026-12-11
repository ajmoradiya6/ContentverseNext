using Microsoft.AspNetCore.DataProtection;
using Contentverse.Modules.Capture;
using Contentverse.Worker.BatchScanning;
using Contentverse.Contracts.Services;
using Contentverse.Platform.Workers;
using Contentverse.Platform.Time;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Infrastructure.Storage;
using Contentverse.Modules.Viewer;
using Contentverse.Worker.Common;

var builder = Host.CreateApplicationBuilder(args);
var providerKeyRingPath = builder.Configuration["DataProtection:KeyRingPath"] ?? "../../data/data-protection";
providerKeyRingPath = Path.IsPathRooted(providerKeyRingPath) ? providerKeyRingPath : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, providerKeyRingPath));
builder.Services.AddDataProtection().SetApplicationName("ContentverseNext.Api").PersistKeysToFileSystem(new DirectoryInfo(providerKeyRingPath));
builder.Services.AddScoped<ICaptureAiSecretProtector, Contentverse.Capture.Hosting.CaptureAiProviderSecrets>();
builder.Services.AddSingleton<IWorkerCapabilityProvider, BatchScanningWorkerCapabilityProvider>();
builder.Services.AddSingleton<ISystemClock, SystemClock>();
var connectionString = builder.Configuration.GetConnectionString("Contentverse")
    ?? throw new InvalidOperationException("ConnectionStrings:Contentverse is required.");
builder.Services.AddContentversePostgreSql(connectionString);
builder.Services.AddContentverseObjectStorage(builder.Configuration);
builder.Services.AddSingleton<IDocumentFormatCatalog, DocumentFormatCatalog>();
builder.Services.AddScoped<IDocumentCapabilityService, DocumentCapabilityService>();
builder.Services.Configure<CaptureAutomationOptions>(builder.Configuration.GetSection("CaptureAutomation"));
builder.Services.Configure<CapturePdfRasterizationOptions>(builder.Configuration.GetSection("CapturePdfRasterization"));
builder.Services.Configure<CaptureStagingCleanupOptions>(builder.Configuration.GetSection("CaptureStagingCleanup"));
builder.Services.Configure<CaptureHealthAlertOptions>(builder.Configuration.GetSection("CaptureHealthAlerts"));
builder.Services.Configure<CaptureAiOptions>(builder.Configuration.GetSection("CaptureAI"));
builder.Services.AddHttpClient(CaptureAiOptions.HttpClientName)
    .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(CaptureAiOptions.EmbeddingHttpClientName)
    .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddSingleton<ICapturePdfRasterizer, PopplerCapturePdfRasterizer>();
builder.Services.AddSingleton<ICaptureAutomationProcessor, TesseractCaptureAutomationProcessor>();
builder.Services.AddSingleton<ICaptureFieldExtractionProcessor, SchemaGuidedOcrFieldExtractionProcessor>();
builder.Services.AddScoped<CaptureStagingCleanupProcessor>();
builder.Services.AddScoped<CaptureHealthAlertProcessor>();
builder.Services.AddScoped<BatchScanImportProcessor>();
builder.Services.AddScoped<CaptureAiInferenceProcessor>();
builder.Services.AddScoped<ICaptureAutomaticAiProcessor>(services => services.GetRequiredService<CaptureAiInferenceProcessor>());
builder.Services.AddScoped<DocumentSemanticAiProcessor>();
builder.Services.AddScoped<IDocumentJobProcessor, BatchScanningDocumentJobProcessor>();
builder.Services.AddHostedService<QueuedDocumentWorker>();
builder.Services.AddHostedService<CaptureStagingCleanupWorker>();
builder.Services.AddHostedService<CaptureHealthAlertWorker>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-batch-scanning", "Batch Scanning Worker", "Capture");

var host = builder.Build();
host.Run();
