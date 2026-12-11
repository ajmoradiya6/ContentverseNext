using Contentverse.Worker.Document;
using Contentverse.Contracts.Services;
using Contentverse.Platform.Workers;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Infrastructure.Storage;
using Contentverse.Thumbnailing;
using Contentverse.Worker.Common;
using Microsoft.Extensions.Caching.Memory;
using Contentverse.Platform.Time;
using Syncfusion.Licensing;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IWorkerCapabilityProvider, DocumentWorkerCapabilityProvider>();
builder.Services.AddSingleton<ISystemClock, SystemClock>();
var connectionString = builder.Configuration.GetConnectionString("Contentverse")
    ?? throw new InvalidOperationException("ConnectionStrings:Contentverse is required.");
var syncfusionLicenseKey = builder.Configuration["Syncfusion:LicenseKey"];
if (!string.IsNullOrWhiteSpace(syncfusionLicenseKey))
    SyncfusionLicenseProvider.RegisterLicense(syncfusionLicenseKey);
builder.Services.AddContentversePostgreSql(connectionString);
builder.Services.AddContentverseObjectStorage(builder.Configuration);
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(new ContentThumbnailOptions(
    builder.Configuration["Thumbnails:FFmpegPath"] ?? "ffmpeg",
    builder.Configuration.GetValue<int?>("Thumbnails:VideoTimeoutSeconds") ?? 10));
builder.Services.AddSingleton<IContentThumbnailService, ContentThumbnailService>();
builder.Services.AddScoped<IDocumentJobProcessor, ThumbnailDocumentJobProcessor>();
builder.Services.AddHostedService<QueuedDocumentWorker>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-document", "Document Worker", "Processing");

var host = builder.Build();
host.Run();
