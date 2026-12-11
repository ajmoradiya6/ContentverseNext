using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Worker.Common;
using Contentverse.Infrastructure.Storage;
using Contentverse.Platform.Time;
using Contentverse.Worker.Integration;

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
builder.Services.AddContentverseObjectStorage(builder.Configuration);
builder.Services.AddHttpClient(CloudImportExecutionWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(EmailIngestionExecutionWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(GmailIngestionExecutionWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(Microsoft365DriveExecutionWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(DocuSignExternalSignatureWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(AdobeSignExternalSignatureWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(SalesforceDocumentLinkWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(HubSpotDocumentLinkWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(QuickBooksBillWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(BusinessCentralInvoiceWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(NetSuiteVendorBillWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(XeroBillWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(SageIntacctBillWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) }).RemoveAllLoggers();
builder.Services.AddHttpClient(SapDocumentLinkWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        UseCookies = false
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(PowerAutomateExecutionWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(MicrosoftTeamsNotificationWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(SapDocumentLinkWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        UseCookies = false
    })
    .RemoveAllLoggers();
builder.Services.AddHttpClient(SalesforceDocumentLinkWorker.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    .RemoveAllLoggers();

builder.Services.AddSingleton(CloudImportWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(EmailIngestionWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(Microsoft365DriveWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(DocuSignWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(AdobeSignWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(SalesforceWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(HubSpotWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(QuickBooksWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(BusinessCentralWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(NetSuiteWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(XeroWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(SageIntacctWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(PowerAutomateWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(MicrosoftTeamsWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(SapWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(SapWorkerOptions.From(builder.Configuration));
builder.Services.AddSingleton(SalesforceWorkerOptions.From(builder.Configuration));
builder.Services.AddHostedService<CloudImportExecutionWorker>();
builder.Services.AddHostedService<EmailIngestionExecutionWorker>();
builder.Services.AddHostedService<GmailIngestionExecutionWorker>();
builder.Services.AddHostedService<Microsoft365DriveExecutionWorker>();
builder.Services.AddHostedService<DocuSignExternalSignatureWorker>();
builder.Services.AddHostedService<AdobeSignExternalSignatureWorker>();
builder.Services.AddHostedService<SalesforceDocumentLinkWorker>();
builder.Services.AddHostedService<HubSpotDocumentLinkWorker>();
builder.Services.AddHostedService<HubSpotWebhookWorker>();
builder.Services.AddHostedService<QuickBooksBillWorker>();
builder.Services.AddHostedService<BusinessCentralInvoiceWorker>();
builder.Services.AddHostedService<NetSuiteVendorBillWorker>();
builder.Services.AddHostedService<XeroBillWorker>();
builder.Services.AddHostedService<SageIntacctBillWorker>();
builder.Services.AddHostedService<PowerAutomateExecutionWorker>();
builder.Services.AddHostedService<MicrosoftTeamsNotificationWorker>();
builder.Services.AddHostedService<SapDocumentLinkWorker>();
builder.Services.AddHostedService<SapDocumentLinkWorker>();
builder.Services.AddHostedService<SalesforceDocumentLinkWorker>();
builder.Services.AddContentverseServiceHeartbeat(builder.Environment, "worker-integration", "Integration Worker", "Business");
await builder.Build().RunAsync();
