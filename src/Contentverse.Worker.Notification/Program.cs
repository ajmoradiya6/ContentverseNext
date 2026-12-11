using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Notifications;
using Contentverse.Platform.Time;
using Contentverse.Worker.Notification;
using Contentverse.Worker.Common;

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

builder.Services.AddContentversePostgreSql(connectionString);
builder.Services.AddSingleton<ISystemClock, SystemClock>();
builder.Services.AddSingleton(new NotificationWorkerOptions(
    WorkerId: $"{Environment.MachineName}:{Environment.ProcessId}",
    PollInterval: TimeSpan.FromSeconds(builder.Configuration.GetValue("NotificationWorker:PollIntervalSeconds", 2)),
    LeaseDuration: TimeSpan.FromSeconds(builder.Configuration.GetValue("NotificationWorker:LeaseDurationSeconds", 120))));

var deliveryMode = builder.Configuration["NotificationDelivery:Mode"] ?? "Unconfigured";
if (string.Equals(deliveryMode, "DryRun", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddSingleton<IEmailSender, DryRunEmailSender>();
else if (string.Equals(deliveryMode, "Smtp", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddSingleton<IEmailSender, SystemNetSmtpEmailSender>();
else
    throw new InvalidOperationException("NotificationDelivery:Mode must be explicitly configured as DryRun or Smtp.");

builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddHostedService<PostgreSqlConfigurationChangeListener>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-notification", "Notification Worker", "Business");
await builder.Build().RunAsync();
