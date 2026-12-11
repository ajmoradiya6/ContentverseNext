using Contentverse.Reference.InsuranceSandboxAgent;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    options.UseUtcTimestamp = true;
    options.SingleLine = true;
});

var options = ReferenceInsuranceSandboxAgentOptions.From(builder.Configuration);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IConnectorAccessTokenProvider>(serviceProvider =>
    options.UsesOAuth
        ? new OAuthClientCredentialsAccessTokenProvider(
            serviceProvider.GetRequiredService<IHttpClientFactory>(), options)
        : new StaticConnectorAccessTokenProvider(options.AccessToken!));
builder.Services.AddHttpClient(ReferenceInsuranceSandboxAgent.HttpClientName, client =>
{
    client.BaseAddress = options.BaseUri;
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Add("X-Contentverse-Tenant-Id", options.TenantId);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    AutomaticDecompression = System.Net.DecompressionMethods.None,
    ConnectTimeout = TimeSpan.FromSeconds(15),
    UseCookies = false
}).RemoveAllLoggers();
builder.Services.AddHttpClient(OAuthClientCredentialsAccessTokenProvider.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        UseCookies = false
    })
    .RemoveAllLoggers();
builder.Services.AddHostedService<ReferenceInsuranceSandboxAgent>();

await builder.Build().RunAsync();
