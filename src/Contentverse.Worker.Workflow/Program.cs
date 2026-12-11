using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Workflows;
using Contentverse.Modules.Notifications;
using Contentverse.Platform.Time;
using Contentverse.Worker.Workflow;
using Contentverse.Worker.Common;
using Microsoft.AspNetCore.DataProtection;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    options.UseUtcTimestamp = true;
    options.SingleLine = true;
});
var connectionString = builder.Configuration.GetConnectionString("Contentverse")
    ?? builder.Configuration["PostgreSql:ConnectionString"]
    ?? throw new InvalidOperationException("PostgreSQL connection string is not configured.");

var configuredKeyRingPath = builder.Configuration["DataProtection:KeyRingPath"]
    ?? "../../data/data-protection";
var keyRingPath = Path.IsPathRooted(configuredKeyRingPath)
    ? configuredKeyRingPath
    : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configuredKeyRingPath));
Directory.CreateDirectory(keyRingPath);
builder.Services.AddDataProtection()
    .SetApplicationName("ContentverseNext.Api")
    .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
builder.Services.AddScoped<IWorkflowCapabilityProtector, DataProtectionWorkflowCapabilityProtector>();

builder.Services.AddContentversePostgreSql(connectionString);
builder.Services.AddSingleton<ISystemClock, SystemClock>();
builder.Services.AddSingleton(new WorkflowWorkerOptions(
    $"{Environment.MachineName}:{Environment.ProcessId}",
    TimeSpan.FromSeconds(builder.Configuration.GetValue("WorkflowWorker:PollIntervalSeconds", 2)),
    builder.Configuration.GetValue("WorkflowWorker:BatchSize", 25),
    builder.Configuration["WorkflowWorker:PublicBaseUrl"] ?? "http://localhost:5173/"));
var smsEndpointValue = builder.Configuration["WorkflowWorker:Sms:Endpoint"];
builder.Services.AddSingleton(new SmsWorkerOptions(
    $"{Environment.MachineName}:{Environment.ProcessId}:sms",
    TimeSpan.FromSeconds(builder.Configuration.GetValue("WorkflowWorker:Sms:PollIntervalSeconds", 2)),
    TimeSpan.FromMinutes(builder.Configuration.GetValue("WorkflowWorker:Sms:LeaseMinutes", 5)),
    ParseSmsEndpoint(smsEndpointValue),
    builder.Configuration["WorkflowWorker:Sms:SecretReference"],
    builder.Configuration["WorkflowWorker:Sms:SenderId"]));
builder.Services.AddHttpClient("WorkflowSms", client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<ISmsSender, ProviderNeutralHttpSmsSender>();
builder.Services.AddHostedService<WorkflowWorker>();
builder.Services.AddHostedService<SmsNotificationWorker>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-workflow", "Workflow Worker", "Business");
await builder.Build().RunAsync();

static Uri? ParseSmsEndpoint(string? value)
{
    if (string.IsNullOrWhiteSpace(value)) return null;
    if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint)
        || !string.IsNullOrEmpty(endpoint.UserInfo)
        || !string.IsNullOrEmpty(endpoint.Fragment)
        || (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp)
        || endpoint.Scheme == "http" && !endpoint.IsLoopback)
        throw new InvalidOperationException(
            "Workflow SMS endpoint must use HTTPS without embedded credentials or fragments; loopback HTTP is allowed for local development.");
    return endpoint;
}
