using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Workflow;

public sealed record SmsWorkerOptions(
    string WorkerId, TimeSpan PollInterval, TimeSpan LeaseDuration,
    Uri? Endpoint, string? SecretReference, string? SenderId);

public sealed class ProviderNeutralHttpSmsSender(
    IHttpClientFactory clients, ISecretValueResolver secrets, SmsWorkerOptions options) : ISmsSender
{
    public async ValueTask<SmsDeliveryResult> SendAsync(
        SmsDeliveryRequest request, CancellationToken cancellationToken = default)
    {
        if (options.Endpoint is null)
            return SmsDeliveryResult.Permanent("SmsProviderUnavailable", "No provider-neutral SMS endpoint is configured.");
        using var message = new HttpRequestMessage(HttpMethod.Post, options.Endpoint)
        {
            Content = JsonContent.Create(new
            {
                idempotencyKey = request.NotificationId.ToString("N"),
                to = request.To, from = options.SenderId, body = request.Body
            })
        };
        if (!string.IsNullOrWhiteSpace(options.SecretReference))
        {
            var secret = await secrets.ResolveAsync(request.TenantId, options.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret))
                return SmsDeliveryResult.Permanent("SmsCredentialUnavailable", "The SMS credential could not be resolved.");
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }
        try
        {
            using var response = await clients.CreateClient("WorkflowSms").SendAsync(
                message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                string? providerMessageId = null;
                if (response.Content.Headers.ContentLength is not 0)
                {
                    try
                    {
                        var body = await ExternalHttpContentReader.ReadAsStringAsync(
                            response.Content, 65_536, cancellationToken);
                        if (body is not null)
                        {
                            using var payload = JsonDocument.Parse(body);
                            if (payload.RootElement.TryGetProperty("messageId", out var id)
                                && id.ValueKind == JsonValueKind.String
                                && id.GetString() is { Length: > 0 and <= 200 } boundedId)
                                providerMessageId = boundedId;
                        }
                    }
                    catch (JsonException) { }
                }
                return SmsDeliveryResult.Success(providerMessageId);
            }
            var code = $"SmsHttp{(int)response.StatusCode}";
            return response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500
                ? SmsDeliveryResult.Transient(code, "The SMS provider requested a retry.")
                : SmsDeliveryResult.Permanent(code, "The SMS provider rejected the message.");
        }
        catch (HttpRequestException exception)
        {
            return SmsDeliveryResult.Transient("SmsTransportUnavailable", exception.GetType().Name);
        }
    }
}

public sealed class SmsNotificationWorker(
    ISmsNotificationQueue queue, ISmsSender sender, SmsWorkerOptions options,
    ILogger<SmsNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await queue.DequeueAsync(options.WorkerId, options.LeaseDuration, stoppingToken);
                if (job is null) { await Task.Delay(options.PollInterval, stoppingToken); continue; }
                var result = await sender.SendAsync(new(
                    job.NotificationId, job.TenantId, job.To, job.Body), stoppingToken);
                if (result.Succeeded)
                    await queue.MarkSucceededAsync(job.TenantId, job.NotificationId,
                        options.WorkerId, job.Attempts, result.ProviderMessageId, stoppingToken);
                else
                {
                    var retry = TimeSpan.FromSeconds(Math.Min(900, 15 * Math.Pow(2, Math.Max(0, job.Attempts - 1))));
                    await queue.MarkFailedAsync(job.TenantId, job.NotificationId,
                        options.WorkerId, job.Attempts, result, retry, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogError("SMS notification worker failed with {ErrorType}.",
                    exception.GetType().Name);
                await Task.Delay(options.PollInterval, stoppingToken);
            }
        }
    }
}
