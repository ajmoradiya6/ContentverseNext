using System.Text.Json.Serialization;
using Contentverse.Api.Infrastructure;
using Contentverse.Api;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.FeatureFlags;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Marketplace;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.UserPreferences;
using Contentverse.Infrastructure.Storage;
using Contentverse.Modules.Viewer;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;
using Contentverse.Modules.Repository;
using Contentverse.Thumbnailing;
using Microsoft.AspNetCore.DataProtection;
using Syncfusion.Licensing;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});

if (string.Equals(
        builder.Environment.EnvironmentName,
        "KeycloakLocal",
        StringComparison.OrdinalIgnoreCase))
{
    builder.Configuration.AddUserSecrets<Program>(optional: true);
}

var configuredKeyRingPath = builder.Configuration["DataProtection:KeyRingPath"]
    ?? "../../data/data-protection";
var keyRingPath = Path.IsPathRooted(configuredKeyRingPath)
    ? configuredKeyRingPath
    : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configuredKeyRingPath));
Directory.CreateDirectory(keyRingPath);
builder.Services
    .AddDataProtection()
    .SetApplicationName("ContentverseNext.Api")
    .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
builder.Services.AddScoped<IWorkflowCapabilityProtector, DataProtectionWorkflowCapabilityProtector>();
builder.Services.AddScoped<Contentverse.Modules.Capture.ICaptureAiSecretProtector, Contentverse.Capture.Hosting.CaptureAiProviderSecrets>();
builder.Services.AddHttpClient("CaptureAiProviderTest", client => client.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddScoped<AssistantActionService>();
builder.Services.AddFormPublicRateLimiting(builder.Configuration);

var deploymentProfile = DeploymentProfile.Parse(
    builder.Configuration["Deployment:Mode"]);
var usesPostgreSql = string.Equals(
    builder.Configuration["Persistence:Provider"],
    "PostgreSql",
    StringComparison.OrdinalIgnoreCase);

var syncfusionLicenseKey = builder.Configuration["Syncfusion:LicenseKey"];
if (!string.IsNullOrWhiteSpace(syncfusionLicenseKey))
    SyncfusionLicenseProvider.RegisterLicense(syncfusionLicenseKey);

builder.Services.AddSingleton<ISystemClock, SystemClock>();
builder.Services.AddSingleton(new DocumentCollaborationOptions(
    TimeSpan.FromSeconds(builder.Configuration.GetValue("DocumentCollaboration:ViewerSessionLifetimeSeconds", 90)),
    TimeSpan.FromSeconds(builder.Configuration.GetValue("DocumentCollaboration:EditLeaseLifetimeSeconds", 120))));
builder.Services.AddScoped<IDocumentCollaborationService, DocumentCollaborationService>();
builder.Services.AddScoped<IDocumentEditAuthorizationService, DocumentEditAuthorizationService>();
builder.Services.AddSingleton(deploymentProfile);
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(new ContentThumbnailOptions(
    builder.Configuration["Thumbnails:FFmpegPath"] ?? "ffmpeg",
    builder.Configuration.GetValue<int?>("Thumbnails:VideoTimeoutSeconds") ?? 10));
builder.Services.AddSingleton<IContentThumbnailService, ContentThumbnailService>();
builder.Services.AddSingleton<IDocumentAiPageRenderer, DocumentAiPageRenderer>();
builder.Services.AddSingleton<IAssistantModelProvider, OpenAiCompatibleAssistantModelProvider>();
builder.Services.AddSingleton<IAssistantToolRegistry, AssistantToolRegistry>();
builder.Services.AddSingleton<IInsuranceConnectorEvidenceSigner>(
    new HmacInsuranceConnectorEvidenceSigner(
        builder.Configuration["InsuranceConnectors:ConformanceSigningKeyId"],
        builder.Configuration["InsuranceConnectors:ConformanceSigningKey"]));
builder.Services.AddScoped<ContentverseMcpToolService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient(OpenAiCompatibleAssistantModelProvider.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient("CaptureRemoteImport")
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient("CaptureAiHealth")
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient("VendorServiceHealth", client => client.Timeout = TimeSpan.FromSeconds(5))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    .RemoveAllLoggers();
builder.Services.Configure<VendorDiagnosticsOptions>(builder.Configuration.GetSection("VendorAdministration:Diagnostics"));
builder.Services.AddHttpClient(LokiVendorDiagnosticsService.HttpClientName, client =>
    {
        var endpoint = builder.Configuration["VendorAdministration:Diagnostics:Endpoint"] ?? "http://localhost:3100";
        client.BaseAddress = new Uri(endpoint.TrimEnd('/') + "/", UriKind.Absolute);
        client.Timeout = TimeSpan.FromSeconds(10);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    .RemoveAllLoggers();
builder.Services.AddScoped<IVendorDiagnosticsService, LokiVendorDiagnosticsService>();
builder.Services.AddHttpClient("CaptureAiHealth")
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(HubSpotEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(QuickBooksOnlineEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(BusinessCentralEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(NetSuiteEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(XeroEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(SageIntacctEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(MicrosoftTeamsEndpoints.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddScoped<ITenantContextAccessor, RequestTenantContextAccessor>();
builder.Services.AddSingleton<UserNotificationChangeFeed>();
builder.Services.AddSingleton<DocumentCollaborationChangeFeed>();
builder.Services.AddKeycloakAuthentication(builder.Configuration);
builder.Services.AddSingleton<IDocumentFormatCatalog, DocumentFormatCatalog>();
builder.Services.AddScoped<IDocumentCapabilityService, DocumentCapabilityService>();
builder.Services.AddSingleton<IOfficePreviewConverter>(
    new SyncfusionOfficePreviewConverter(!string.IsNullOrWhiteSpace(syncfusionLicenseKey)));
builder.Services.AddSingleton<IFormPdfProcessor, SyncfusionFormPdfProcessor>();
var captchaProvider = builder.Configuration["Forms:Public:Captcha:Provider"] ?? "None";
if (string.Equals(captchaProvider, "CloudflareTurnstile", StringComparison.OrdinalIgnoreCase))
{
    var siteKey = builder.Configuration["Forms:Public:Captcha:SiteKey"];
    var secretKey = builder.Configuration["Forms:Public:Captcha:SecretKey"];
    if (string.IsNullOrWhiteSpace(siteKey) || string.IsNullOrWhiteSpace(secretKey))
        throw new InvalidOperationException("Cloudflare Turnstile requires both a site key and a secret key.");
    var expectedHostnames = (builder.Configuration.GetSection("Forms:Public:Captcha:ExpectedHostnames").Get<string[]>() ?? [])
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim().ToLowerInvariant())
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    builder.Services.AddSingleton(new CloudflareTurnstileOptions(secretKey, expectedHostnames,
        "contentverse_form"));
    builder.Services.AddHttpClient(CloudflareTurnstileCaptchaVerifier.HttpClientName, client =>
        {
            client.BaseAddress = new Uri("https://challenges.cloudflare.com/", UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(10);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        })
        .RemoveAllLoggers();
    builder.Services.AddSingleton<IFormCaptchaVerifier, CloudflareTurnstileCaptchaVerifier>();
}
else
{
    if (!string.Equals(captchaProvider, "None", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"Unsupported Forms CAPTCHA provider '{captchaProvider}'.");
    builder.Services.AddSingleton<IFormCaptchaVerifier, FailClosedFormCaptchaVerifier>();
}

if (usesPostgreSql)
{
    var connectionString = builder.Configuration.GetConnectionString("Contentverse")
        ?? builder.Configuration["PostgreSql:ConnectionString"]
        ?? throw new InvalidOperationException("PostgreSQL connection string is not configured.");

    builder.Services.AddContentversePostgreSql(connectionString);
    builder.Services.AddScoped<IFormCustomDomainDnsVerifier, CloudflareFormCustomDomainDnsVerifier>();
    builder.Services.AddHttpClient(CloudflareFormCustomDomainDnsVerifier.HttpClientName, client =>
        {
            client.BaseAddress = new Uri("https://cloudflare-dns.com/", UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(10);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5)
        })
        .RemoveAllLoggers();
    builder.Services.AddSingleton(new UserNotificationRetentionOptions(
        builder.Configuration.GetValue("Notifications:Retention:Enabled", true),
        TimeSpan.FromHours(builder.Configuration.GetValue("Notifications:Retention:SweepIntervalHours", 6)),
        TimeSpan.FromDays(builder.Configuration.GetValue("Notifications:Retention:DismissedDays", 30)),
        TimeSpan.FromDays(builder.Configuration.GetValue("Notifications:Retention:ResolvedDays", 90)),
        builder.Configuration.GetValue("Notifications:Retention:BatchSize", 1000)));
    builder.Services.AddSingleton(new RepositoryGovernanceNotificationOptions(
        builder.Configuration.GetValue("RepositoryGovernance:Notifications:Enabled", true),
        TimeSpan.FromMinutes(builder.Configuration.GetValue("RepositoryGovernance:Notifications:SweepIntervalMinutes", 15))));
    builder.Services.AddScoped<IVendorServiceHealthSnapshotProvider, VendorServiceHealthSnapshotProvider>();
    builder.Services.Configure<VendorIncidentMonitorOptions>(
        builder.Configuration.GetSection("VendorAdministration:IncidentMonitoring"));
    builder.Services.AddScoped<IViewerRoutingService, ViewerRoutingService>();
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
    {
        builder.Services.AddContentverseObjectStorage(builder.Configuration);
        builder.Services.AddSingleton(new FormUploadSafetyOptions(
            TimeSpan.FromSeconds(builder.Configuration.GetValue("Forms:Public:MalwareScanner:PollSeconds", 10)),
            TimeSpan.FromMinutes(builder.Configuration.GetValue("Forms:Public:Retention:CleanupMinutes", 10)),
            TimeSpan.FromMinutes(builder.Configuration.GetValue("Forms:Public:MalwareScanner:LeaseMinutes", 5)),
            builder.Configuration.GetValue("Forms:Public:MalwareScanner:BatchSize", 20)));
        var malwareProvider = builder.Configuration["Forms:Public:MalwareScanner:Provider"] ?? "None";
        if (string.Equals(malwareProvider, "ClamAv", StringComparison.OrdinalIgnoreCase))
        {
            var host = builder.Configuration["Forms:Public:MalwareScanner:ClamAv:Host"] ?? "127.0.0.1";
            var port = builder.Configuration.GetValue("Forms:Public:MalwareScanner:ClamAv:Port", 3310);
            var connectSeconds = builder.Configuration.GetValue("Forms:Public:MalwareScanner:ClamAv:ConnectTimeoutSeconds", 5);
            var scanSeconds = builder.Configuration.GetValue("Forms:Public:MalwareScanner:ClamAv:ScanTimeoutSeconds", 60);
            var chunkBytes = builder.Configuration.GetValue("Forms:Public:MalwareScanner:ClamAv:ChunkSizeBytes", 65536);
            var maximumBytes = builder.Configuration.GetValue("Forms:Public:MalwareScanner:ClamAv:MaximumStreamBytes", 25L * 1024 * 1024);
            if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 || connectSeconds is < 1 or > 30 ||
                scanSeconds is < 5 or > 300 || chunkBytes is < 4096 or > 1024 * 1024 || maximumBytes is < 1 or > 25L * 1024 * 1024)
                throw new InvalidOperationException("ClamAV Forms scanner settings are outside their safe range.");
            builder.Services.AddSingleton(new ClamAvFormScannerOptions(host.Trim(), port,
                TimeSpan.FromSeconds(connectSeconds), TimeSpan.FromSeconds(scanSeconds), chunkBytes, maximumBytes));
            builder.Services.AddSingleton<IFormMalwareScanner, ClamAvFormMalwareScanner>();
        }
        else
        {
            if (!string.Equals(malwareProvider, "None", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unsupported Forms malware scanner provider '{malwareProvider}'.");
            var localDevelopmentEnvironment = builder.Environment.IsDevelopment()
                || builder.Environment.IsEnvironment("KeycloakLocal");
            builder.Services.AddSingleton<IFormMalwareScanner>(new FailClosedFormMalwareScanner(
                localDevelopmentEnvironment && builder.Configuration.GetValue("Forms:Public:MalwareScanner:DevelopmentAllowClean", false)));
        }
        var evidenceAnalyzerEndpointValue = builder.Configuration["Workflows:Evidence:Analyzer:Endpoint"];
        var evidenceAnalyzerEndpoint = Uri.TryCreate(evidenceAnalyzerEndpointValue,
            UriKind.Absolute, out var parsedEvidenceAnalyzerEndpoint)
            ? parsedEvidenceAnalyzerEndpoint : null;
        var evidenceAnalyzerHosts = (builder.Configuration
            .GetSection("Workflows:Evidence:Analyzer:AllowedHosts").Get<string[]>() ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (evidenceAnalyzerEndpoint?.IsLoopback == true)
            evidenceAnalyzerHosts.Add(evidenceAnalyzerEndpoint.Host);
        var evidenceAnalyzerResponseBytes = builder.Configuration.GetValue(
            "Workflows:Evidence:Analyzer:MaximumResponseBytes", 65_536);
        if (evidenceAnalyzerResponseBytes is < 1_024 or > 1_048_576)
            throw new InvalidOperationException(
                "Workflow evidence analyzer response limit is outside its safe range.");
        builder.Services.AddSingleton(new WorkflowEvidenceAnalyzerOptions(
            evidenceAnalyzerEndpoint,
            builder.Configuration["Workflows:Evidence:Analyzer:SecretReference"],
            evidenceAnalyzerHosts, evidenceAnalyzerResponseBytes));
        builder.Services.AddHttpClient(
            ProviderNeutralHttpWorkflowEvidenceAnalyzer.HttpClientName,
            client => client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue(
                "Workflows:Evidence:Analyzer:TimeoutSeconds", 120)))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            }).RemoveAllLoggers();
        builder.Services.AddScoped<IWorkflowEvidenceAnalyzer>(provider =>
            evidenceAnalyzerEndpoint is null
                ? new FailClosedWorkflowEvidenceAnalyzer()
                : ActivatorUtilities.CreateInstance<ProviderNeutralHttpWorkflowEvidenceAnalyzer>(provider));
        builder.Services.AddHostedService<FormUploadSafetyWorker>();
        builder.Services.AddSingleton(new WorkflowEvidenceSafetyOptions(
            $"{Environment.MachineName}:{Environment.ProcessId}:workflow-evidence",
            TimeSpan.FromSeconds(builder.Configuration.GetValue(
                "Workflows:Evidence:MalwareScanner:PollSeconds", 10)),
            TimeSpan.FromMinutes(builder.Configuration.GetValue(
                "Workflows:Evidence:MalwareScanner:LeaseMinutes", 5)),
            builder.Configuration.GetValue(
                "Workflows:Evidence:MalwareScanner:BatchSize", 20)));
        builder.Services.AddHostedService<WorkflowEvidenceSafetyWorker>();
        builder.Services.AddSingleton(new WorkflowDocumentGenerationOptions(
            $"{Environment.MachineName}:{Environment.ProcessId}:workflow-generation",
            TimeSpan.FromSeconds(builder.Configuration.GetValue(
                "Workflows:Generation:PollSeconds", 10)),
            TimeSpan.FromMinutes(builder.Configuration.GetValue(
                "Workflows:Generation:LeaseMinutes", 10)),
            builder.Configuration.GetValue("Workflows:Generation:BatchSize", 5),
            builder.Configuration["Workflows:Generation:ServiceActorUserId"]
                ?? "contentverse-workflow-generation"));
        builder.Services.AddHostedService<WorkflowDocumentGenerationWorker>();
        builder.Services.AddSingleton(new FormFinalizationOptions(
            TimeSpan.FromSeconds(builder.Configuration.GetValue("Forms:Finalization:PollSeconds", 10)),
            TimeSpan.FromMinutes(builder.Configuration.GetValue("Forms:Finalization:LeaseMinutes", 15)),
            builder.Configuration.GetValue("Forms:Finalization:BatchSize", 5),
            builder.Configuration.GetValue("Forms:Finalization:MaximumAttempts", 10),
            builder.Configuration["Forms:Finalization:ServiceActorUserId"] ?? "contentverse-form-intake"));
        builder.Services.AddHostedService<FormSubmissionFinalizationWorker>();
    }
    builder.Services.AddHostedService<PostgreSqlConfigurationChangeListener>();
    builder.Services.AddHostedService<PostgreSqlUserNotificationChangeListener>();
    builder.Services.AddHostedService<ApiServiceHeartbeatWorker>();
    builder.Services.AddHostedService<VendorIncidentMonitorWorker>();
    builder.Services.AddHostedService<VendorAlertMonitorWorker>();
    builder.Services.AddHostedService<UserNotificationRetentionWorker>();
    builder.Services.AddHostedService<RepositoryGovernanceNotificationWorker>();
    builder.Services.AddHostedService<FormCustomDomainHealthWorker>();
}
else
{
    builder.Services.AddSingleton<IDocumentFormatPolicyRepository, NoOpDocumentFormatPolicyRepository>();
    builder.Services.AddSingleton<IAuditTrail, NullAuditTrail>();
    builder.Services.AddSingleton<ILicenseImportService, UnconfiguredLicenseImportService>();
    builder.Services.AddSingleton<IUserNotificationRepository, NullUserNotificationRepository>();
    builder.Services.AddSingleton<IUserNotificationPublisher, NullUserNotificationPublisher>();
    builder.Services.AddSingleton<ILicenseVerifier>(_ =>
    {
        var licenseMode = builder.Configuration["License:Mode"];

        if (string.Equals(licenseMode, "UnsignedJson", StringComparison.OrdinalIgnoreCase))
        {
            var configuredPath = builder.Configuration["License:UnsignedJson:Path"]
                ?? throw new InvalidOperationException("License:UnsignedJson:Path is required.");

            var licensePath = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configuredPath));

            return new UnsignedJsonLicenseVerifier(licensePath);
        }

        return new UnconfiguredLicenseVerifier();
    });
}

builder.Services.AddScoped<IFeatureFlagEvaluator, LocalFeatureFlagEvaluator>();
builder.Services.AddSingleton<IMarketplacePackCatalog, FirstPartyMarketplacePackCatalog>();
builder.Services.AddContentverseIdentity(builder.Configuration);
builder.Services.AddSingleton<StripeBillingGateway>();

var app = builder.Build();
// Resolve the catalog during startup so every built-in manifest is validated
// before the API begins accepting Marketplace requests.
_ = app.Services.GetRequiredService<IMarketplacePackCatalog>();
static bool IsSafeCorrelationId(string? value) => value is { Length: >= 1 and <= 128 }
    && value.All(character => char.IsAsciiLetterOrDigit(character)
        || character is '-' or '_' or '.' or ':');
app.Logger.LogInformation(
    "Contentverse deployment profile is {DeploymentMode}.",
    deploymentProfile.Mode);
app.Logger.LogInformation(
    "Contentverse AI assistant planner enabled: {AssistantPlannerEnabled}; model: {AssistantModel}.",
    app.Services.GetRequiredService<IAssistantModelProvider>().IsEnabled,
    builder.Configuration["AssistantAI:ModelId"] ?? builder.Configuration["CaptureAI:ModelId"] ?? "not configured");

app.Use(async (context, next) =>
{
    var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    var traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
    var suppliedCorrelationId = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    var correlationId = IsSafeCorrelationId(suppliedCorrelationId)
        ? suppliedCorrelationId! : context.TraceIdentifier;
    context.Request.Headers["X-Correlation-Id"] = correlationId;
    context.Response.Headers["X-Correlation-Id"] = correlationId;
    try { await next(context); }
    finally
    {
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt);
        app.Logger.LogInformation(
            "Request completed service=api trace_id={TraceId} correlation_id={CorrelationId} method={Method} path={Path} status={StatusCode} duration_ms={DurationMilliseconds}",
            traceId, correlationId, context.Request.Method,
            (context.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)
                ?.RoutePattern.RawText ?? "[unmatched-route]",
            context.Response.StatusCode, Math.Round(elapsed.TotalMilliseconds, 2));
    }
});

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (DeploymentModeMismatchException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "DeploymentModeMismatch",
            message = exception.Message,
            configuredMode = exception.ConfiguredMode,
            actualMode = exception.ActualMode,
            source = exception.MismatchSource
        });
    }
    catch (IdentityEmailVerificationRequiredException exception)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "VerifiedEmailRequired",
            message = exception.Message
        });
    }
    catch (SaasAdministrationConflictException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new
        {
            error = exception.ReasonCode,
            message = exception.Message
        });
    }
    catch (SaasProvisioningConflictException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new
        {
            error = exception.ReasonCode,
            message = exception.Message
        });
    }
    catch (WorkflowTaskAccessException exception)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new { error = "WorkflowTaskAccessDenied", message = exception.Message });
    }
    catch (WorkflowRuntimeException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = exception.Code, message = exception.Message });
    }
    catch (AdvancedSearchValidationException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "AdvancedSearchInvalid", message = exception.Message });
    }
    catch (SavedSearchConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (CaptureAuthenticationException exception)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { error = "CaptureAuthenticationFailed", message = exception.Message });
    }
    catch (CaptureNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "CaptureNotFound", message = exception.Message });
    }
    catch (CaptureConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "CaptureConcurrencyConflict", message = exception.Message });
    }
    catch (CaptureStateException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "CaptureStateConflict", message = exception.Message });
    }
    catch (InvalidOperationException exception)
        when (exception.Message.Contains("tenant", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "TenantContextMissing",
            message = exception.Message
        });
    }
    catch (ConfigurationConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (MarketplaceValidationException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = exception.Code, message = exception.Message });
    }
    catch (MarketplaceConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "MarketplaceConcurrencyConflict", message = exception.Message });
    }
    catch (IntegrationConnectionConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (UserPreferenceConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (UserSignatureProfileConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "SignatureProfileConcurrencyConflict", message = exception.Message });
    }
    catch (DocumentTypeConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (DocumentMetadataConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "DocumentMetadataConcurrencyConflict", message = exception.Message });
    }
    catch (DocumentTypeNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "DocumentTypeNotFound", message = exception.Message });
    }
    catch (DocumentMetadataValidationException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "DocumentMetadataInvalid", message = exception.Message });
    }
    catch (DocumentMetadataUniquenessException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "MetadataValueNotUnique", message = exception.Message });
    }
    catch (FormConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "FormConcurrencyConflict", message = exception.Message });
    }
    catch (FormConflictException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = exception.Code, message = exception.Message });
    }
    catch (FormNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "FormNotFound", message = exception.Message });
    }
    catch (FormValidationException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = exception.Code, message = exception.Message });
    }
    catch (WorkflowConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (UnifiedDocumentWorkflowConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (UnifiedDocumentWorkflowNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "WorkflowWorkNotFound", message = exception.Message });
    }
    catch (WorkflowNotFoundException exception)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new { error = "WorkflowNotFound", message = exception.Message });
    }
    catch (WorkflowValidationException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "WorkflowValidationFailed",
            message = exception.Message,
            errors = exception.Errors
        });
    }
    catch (IdentityProviderUnavailableException exception)
    {
        app.Logger.LogWarning(
            "Identity provider {ProviderId} is unavailable for requested tenant {TenantId}.",
            exception.ProviderId,
            exception.TenantId);
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "IdentityProviderUnavailable",
            message = exception.Message
        });
    }
    catch (IdentityProviderConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (DirectorySyncConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (AccessAdministrationConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (ArgumentException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "ValidationFailed", message = exception.Message });
    }
});

app.MapGet("/health/live", () => Results.Ok(new { status = "Live" }));

if (usesPostgreSql)
{
    app.MapGet("/health/ready", async (
        IRepositoryPermissionRepository repository,
        IConfiguration configuration,
        CancellationToken cancellationToken) =>
    {
        var readiness = await repository.GetAuthorizationReadinessAsync(null, cancellationToken);
        var required = configuration.GetValue("RepositoryPermissions:RequireCutoverForReadiness", true);
        var payload = new
        {
            status = !required || readiness.IsReady ? "Ready" : "NotReady",
            repositoryAuthorization = readiness
        };
        return required && !readiness.IsReady
            ? Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.Ok(payload);
    });
}
else
{
    app.MapGet("/health/ready", () => Results.Ok(new
    {
        status = "Ready",
        repositoryAuthorization = new { enforced = false, reason = "PostgreSQL persistence is not enabled." }
    }));
}

if (string.Equals(builder.Configuration["Identity:Mode"], "Keycloak", StringComparison.OrdinalIgnoreCase))
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.UseRateLimiter();

if (usesPostgreSql)
{
    app.UseMiddleware<DeploymentProfileValidationMiddleware>();
}

app.MapGet("/platform/status", async (
    ITenantContextAccessor tenantContextAccessor,
    IIdentityResolver identityResolver,
    IFeatureFlagEvaluator featureFlags,
    ISystemClock clock,
    CancellationToken cancellationToken) =>
{
    var tenant = tenantContextAccessor.Current;
    var identity = await identityResolver.ResolveCurrentUserAsync(tenant, cancellationToken);

    return Results.Ok(new
    {
        status = "Ready",
        checkedAt = clock.UtcNow,
        tenant,
        identity
    });
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapGet("/identity/me", async (
    ITenantContextAccessor tenantContextAccessor,
    IIdentityResolver identityResolver,
    CancellationToken cancellationToken) =>
{
    var identity = await identityResolver.ResolveCurrentUserAsync(
        tenantContextAccessor.Current,
        cancellationToken);

    return identity.IsAuthenticated
        ? Results.Ok(identity.User)
        : Results.Unauthorized();
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapGet("/features/{featureName}/status", async (
    string featureName,
    ITenantContextAccessor tenantContextAccessor,
    IFeatureFlagEvaluator featureFlags,
    IIdentityResolver identityResolver,
    IAuditTrail auditTrail,
    CancellationToken cancellationToken) =>
{
    var tenant = tenantContextAccessor.Current;
    var identity = await identityResolver.ResolveCurrentUserAsync(tenant, cancellationToken);
    var decision = await featureFlags.IsEnabledAsync(featureName, cancellationToken);

    await auditTrail.AppendAsync(
        new AuditEvent(
            Guid.NewGuid(),
            tenant.TenantId,
            identity.User?.UserId,
            AuditAction.FeatureChecked,
            EntityType: "Feature",
            EntityId: featureName,
            decision.IsEnabled,
            decision.IsEnabled ? null : decision.Reason,
            new Dictionary<string, string>
            {
                ["licenseTrustLevel"] = decision.LicenseTrustLevel.ToString()
            },
            DateTimeOffset.UtcNow),
        cancellationToken);

    return decision.IsEnabled
        ? Results.Ok(decision)
        : Results.Json(decision, statusCode: StatusCodes.Status403Forbidden);
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapPost("/admin/license/import", async (
    UnsignedLicenseDocument license,
    ILicenseImportService licenseImportService,
    IAuditTrail auditTrail,
    IIdentityResolver identityResolver,
    ITenantContextAccessor tenantContextAccessor,
    DeploymentProfile configuredDeployment,
    CancellationToken cancellationToken) =>
{
    var requestTenant = tenantContextAccessor.Current;

    if (!string.Equals(requestTenant.TenantId, license.TenantId, StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new
        {
            error = "TenantMismatch",
            message = "Request tenant must match license tenant."
        });
    }

    configuredDeployment.EnsureLicenseCompatible(
        license.DeploymentMode,
        license.LicenseId);

    var identity = await identityResolver.ResolveCurrentUserAsync(requestTenant, cancellationToken);
    var result = await licenseImportService.ImportUnsignedAsync(license, cancellationToken);

    await auditTrail.AppendAsync(
        new AuditEvent(
            Guid.NewGuid(),
            license.TenantId,
            identity.User?.UserId,
            AuditAction.LicenseImported,
            EntityType: "License",
            EntityId: license.LicenseId,
            Succeeded: true,
            FailureReason: null,
            Metadata: new Dictionary<string, string>
            {
                ["trustLevel"] = result.TrustLevel.ToString(),
                ["featureCount"] = result.ImportedFeatureCount.ToString(),
                ["limitCount"] = result.ImportedLimitCount.ToString(),
                ["planCount"] = result.ImportedPlanCount.ToString(),
                ["seatPoolCount"] = result.ImportedSeatPoolCount.ToString()
            },
            DateTimeOffset.UtcNow),
        cancellationToken);

    return Results.Ok(result);
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapConfigurationEndpoints(builder.Configuration);
app.MapNotificationEndpoints(builder.Configuration);
app.MapUserPreferenceEndpoints(builder.Configuration);
app.MapIdentityProviderEndpoints(builder.Configuration);
if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
{
    app.MapDocumentEndpoints(builder.Configuration);
    if (usesPostgreSql)
        app.MapDocumentCollaborationEndpoints(builder.Configuration);
    app.MapAssistantEndpoints(builder.Configuration);
    app.MapContentverseMcpEndpoints(builder.Configuration);
    app.MapRepositoryWorkspaceEndpoints(builder.Configuration);
    app.MapRepositoryPermissionEndpoints(builder.Configuration);
    app.MapViewerRoutingEndpoints(builder.Configuration);
    app.MapOfficePreviewEndpoints(builder.Configuration);
    app.MapPdfCopyEndpoints(builder.Configuration);
    app.MapPendingFileEndpoints(builder.Configuration);
}
if (usesPostgreSql)
{
    app.MapWorkspaceEndpoints(builder.Configuration);
    app.MapWorkflowEndpoints(builder.Configuration);
    app.MapWorkflowRuntimeEndpoints(builder.Configuration);
    app.MapUnifiedDocumentWorkflowEndpoints(builder.Configuration);
    app.MapWorkflowIntegrationCallbackEndpoints();
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapUserSignatureProfileEndpoints(builder.Configuration);
    app.MapAdvancedSearchEndpoints(builder.Configuration);
    app.MapDocumentTypeEndpoints(builder.Configuration);
    app.MapFormEndpoints(builder.Configuration);
    app.MapFormCustomDomainRoute();
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapPublicFormEndpoints();
    app.MapIntegrationEndpoints(builder.Configuration);
    app.MapMarketplaceEndpoints(builder.Configuration);
    app.MapInsuranceConnectorEndpoints(builder.Configuration);
    app.MapInsuranceClaimDecisionEndpoints(builder.Configuration);
    app.MapHubSpotEndpoints(builder.Configuration);
    app.MapQuickBooksOnlineEndpoints(builder.Configuration);
    app.MapBusinessCentralEndpoints(builder.Configuration);
    app.MapNetSuiteEndpoints(builder.Configuration);
    app.MapXeroEndpoints(builder.Configuration);
    app.MapSageIntacctEndpoints(builder.Configuration);
    app.MapMicrosoftTeamsEndpoints(builder.Configuration);
    app.MapPowerAutomateEndpoints();
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapExternalSignatureEndpoints(builder.Configuration);
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapSalesforceEndpoints(builder.Configuration);
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapSapEndpoints(builder.Configuration);
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapCaptureEndpoints(builder.Configuration);
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
        app.MapCloudImportEndpoints(builder.Configuration);
    if (deploymentProfile.Mode is Contentverse.Platform.Deployment.DeploymentMode.Saas)
    {
        app.MapVendorAdministrationEndpoints(builder.Configuration);
        app.MapSaasOnboardingEndpoints(builder.Configuration);
        app.MapSaasAdministrationEndpoints(builder.Configuration);
        app.MapThumbnailOperationsEndpoints(builder.Configuration);
        app.MapSaasBillingEndpoints(builder.Configuration);
    }
    else
    {
        app.MapAccessAdministrationEndpoints(builder.Configuration);
    }
}

app.Run();

internal static class EndpointConventionBuilderExtensions
{
    public static TBuilder RequireAuthorizationIfKeycloak<TBuilder>(
        this TBuilder builder,
        IConfiguration configuration)
        where TBuilder : IEndpointConventionBuilder
    {
        if (string.Equals(configuration["Identity:Mode"], "Keycloak", StringComparison.OrdinalIgnoreCase))
        {
            builder.RequireAuthorization();
        }

        return builder;
    }
}
