using Contentverse.Worker.Pdf;
using Contentverse.Contracts.Services;
using Contentverse.Platform.Workers;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Worker.Common;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IWorkerCapabilityProvider, PdfWorkerCapabilityProvider>();
builder.Services.AddSingleton<IDocumentJobProcessor>(_ => new NoOpDocumentJobProcessor("PDF worker"));
builder.Services.AddContentverseDocumentJobQueue(builder.Configuration.GetConnectionString("Contentverse")
    ?? throw new InvalidOperationException("ConnectionStrings:Contentverse is required."));
builder.Services.AddHostedService<QueuedDocumentWorker>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-pdf", "PDF Worker", "Processing");

var host = builder.Build();
host.Run();
