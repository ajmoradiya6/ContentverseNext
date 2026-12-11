using Contentverse.Worker.Office;
using Contentverse.Contracts.Services;
using Contentverse.Platform.Workers;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Worker.Common;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IWorkerCapabilityProvider, OfficeWorkerCapabilityProvider>();
builder.Services.AddSingleton<IDocumentJobProcessor>(_ => new NoOpDocumentJobProcessor("Office worker"));
builder.Services.AddContentverseDocumentJobQueue(builder.Configuration.GetConnectionString("Contentverse")
    ?? throw new InvalidOperationException("ConnectionStrings:Contentverse is required."));
builder.Services.AddHostedService<QueuedDocumentWorker>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-office", "Office Worker", "Processing");

var host = builder.Build();
host.Run();
