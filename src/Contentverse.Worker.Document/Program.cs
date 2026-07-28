using Contentverse.Worker.Document;
using Contentverse.Contracts.Services;
using Contentverse.Platform.Workers;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Worker.Common;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IWorkerCapabilityProvider, DocumentWorkerCapabilityProvider>();
builder.Services.AddSingleton<IDocumentJobProcessor>(_ => new NoOpDocumentJobProcessor("Document worker"));
builder.Services.AddContentverseDocumentJobQueue(builder.Configuration.GetConnectionString("Contentverse")
    ?? throw new InvalidOperationException("ConnectionStrings:Contentverse is required."));
builder.Services.AddHostedService<QueuedDocumentWorker>();

var host = builder.Build();
host.Run();
