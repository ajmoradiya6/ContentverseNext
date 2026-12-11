using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using Contentverse.Modules.Configuration;

namespace Contentverse.Reference.InsuranceSandboxAgent;

public sealed record ReferenceInsuranceSandboxAgentOptions(
    Uri BaseUri,
    string TenantId,
    string? AccessToken,
    Uri? TokenEndpoint,
    string? ClientId,
    string? ClientSecret,
    string? Scope,
    string WorkerInstance,
    TimeSpan PollInterval,
    int BatchSize,
    int LeaseSeconds)
{
    public static ReferenceInsuranceSandboxAgentOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Contentverse");
        var baseUriText = section["BaseUri"];
        if (!Uri.TryCreate(baseUriText, UriKind.Absolute, out var baseUri)
            || !string.Equals(baseUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Contentverse:BaseUri must be an absolute HTTP(S) URI.");
        var tenantId = section["TenantId"]?.Trim();
        var accessToken = section["AccessToken"]?.Trim();
        var tokenEndpointText = section["OAuth:TokenEndpoint"]?.Trim();
        var clientId = section["OAuth:ClientId"]?.Trim();
        var clientSecret = section["OAuth:ClientSecret"]?.Trim();
        var scope = section["OAuth:Scope"]?.Trim();
        if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Length > 200)
            throw new InvalidOperationException("Contentverse:TenantId is required.");
        var hasStaticToken = !string.IsNullOrWhiteSpace(accessToken);
        var hasAnyOAuth = !string.IsNullOrWhiteSpace(tokenEndpointText)
            || !string.IsNullOrWhiteSpace(clientId) || !string.IsNullOrWhiteSpace(clientSecret);
        if (hasStaticToken == hasAnyOAuth)
            throw new InvalidOperationException(
                "Configure exactly one authentication mode: Contentverse:AccessToken or Contentverse:OAuth client credentials.");
        Uri? tokenEndpoint = null;
        if (hasAnyOAuth)
        {
            if (!Uri.TryCreate(tokenEndpointText, UriKind.Absolute, out tokenEndpoint)
                || !SecureOrLoopback(tokenEndpoint)
                || string.IsNullOrWhiteSpace(clientId) || clientId.Length > 200
                || string.IsNullOrWhiteSpace(clientSecret))
                throw new InvalidOperationException(
                    "OAuth requires a bounded client ID, client secret, and HTTPS token endpoint; HTTP is allowed only for loopback development.");
        }
        var workerInstance = section["WorkerInstance"]?.Trim();
        if (string.IsNullOrWhiteSpace(workerInstance))
            workerInstance = Environment.MachineName.ToLowerInvariant();
        if (workerInstance.Length > 64 || workerInstance.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '.'))
            throw new InvalidOperationException("Contentverse:WorkerInstance is invalid.");
        var pollSeconds = Math.Clamp(section.GetValue("PollIntervalSeconds", 3), 1, 60);
        var batchSize = Math.Clamp(section.GetValue("BatchSize", 10), 1, 25);
        var leaseSeconds = Math.Clamp(section.GetValue("LeaseSeconds", 300), 30, 1_800);
        return new(baseUri, tenantId, accessToken, tokenEndpoint, clientId, clientSecret,
            string.IsNullOrWhiteSpace(scope) ? null : scope, workerInstance,
            TimeSpan.FromSeconds(pollSeconds), batchSize, leaseSeconds);
    }

    public bool UsesOAuth => TokenEndpoint is not null;

    private static bool SecureOrLoopback(Uri value) =>
        value.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        || value.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && value.IsLoopback;
}

public sealed class ReferenceInsuranceSandboxAgent(
    IHttpClientFactory clients,
    IConnectorAccessTokenProvider tokens,
    ReferenceInsuranceSandboxAgentOptions options,
    ILogger<ReferenceInsuranceSandboxAgent> logger) : BackgroundService
{
    public const string HttpClientName = "ReferenceInsuranceSandboxAgent";
    private const string JobBasePath =
        "/admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs";
    private readonly ReferenceInsuranceSandboxAdapter _adapter = new(Guid.NewGuid(),
        ReferenceInsuranceSandboxSettings.ConnectorSubject);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Reference insurance sandbox agent started for tenant {TenantId}; all responses are synthetic.",
            options.TenantId);
        using var timer = new PeriodicTimer(options.PollInterval);
        do
        {
            try
            {
                await PollAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpRequestException exception)
            {
                logger.LogWarning(exception,
                    "Reference insurance sandbox could not reach the Contentverse API.");
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Reference insurance sandbox polling failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var client = clients.CreateClient(HttpClientName);
        using var request = await AuthorizedJsonRequestAsync(HttpMethod.Post,
            $"{JobBasePath}/claim",
            new ClaimRequest(options.WorkerInstance, options.BatchSize, options.LeaseSeconds),
            cancellationToken);
        using var response = await client.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) tokens.Invalidate();
            logger.LogError("Reference insurance sandbox connector identity was rejected with HTTP {StatusCode}.",
                (int)response.StatusCode);
            return;
        }
        response.EnsureSuccessStatusCode();
        var jobs = await response.Content.ReadFromJsonAsync<JobLease[]>(cancellationToken)
            ?? [];
        foreach (var job in jobs)
            await ExecuteJobAsync(client, job, cancellationToken);
    }

    private async Task ExecuteJobAsync(
        HttpClient client, JobLease job, CancellationToken cancellationToken)
    {
        CompletionRequest completion;
        try
        {
            var result = await _adapter.ExecuteAsync(
                job.OperationKey, job.Request, cancellationToken);
            completion = new(options.WorkerInstance, job.Attempt, true,
                result, null, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception,
                "Synthetic operation {OperationKey} failed for job {JobId}.",
                job.OperationKey, job.JobId);
            completion = new(options.WorkerInstance, job.Attempt, false,
                null, "ReferenceSandboxExecutionFailed", null);
        }
        using var request = await AuthorizedJsonRequestAsync(HttpMethod.Post,
            $"{JobBasePath}/{job.JobId:D}/complete", completion, cancellationToken);
        using var response = await client.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            logger.LogWarning("Lease was lost before sandbox job {JobId} completed.", job.JobId);
            return;
        }
        response.EnsureSuccessStatusCode();
    }

    private async ValueTask<HttpRequestMessage> AuthorizedJsonRequestAsync<T>(
        HttpMethod method, string path, T body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body)
        };
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer", await tokens.GetAccessTokenAsync(cancellationToken));
            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private sealed record ClaimRequest(string WorkerInstance, int Take, int LeaseSeconds);
    private sealed record CompletionRequest(
        string WorkerInstance, int Attempt, bool Succeeded, JsonElement? Response,
        string? ErrorCode, string? ErrorMessage);
    private sealed record JobLease(
        Guid JobId, Guid DocumentId, Guid WorkflowInstanceId, Guid NodeId,
        Guid ConnectionId, long ConnectionVersion, string JobKind, string OperationKey,
        JsonElement Request, int Attempt, int MaximumAttempts, DateTimeOffset LeaseExpiresAt);
}
