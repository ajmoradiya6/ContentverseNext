using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Notification;

public sealed record NotificationWorkerOptions(string WorkerId, TimeSpan PollInterval, TimeSpan LeaseDuration);

public sealed class NotificationWorker(
    IEmailNotificationQueue queue,
    IServiceScopeFactory scopeFactory,
    IConfigurationResolver configuration,
    ISecretValueResolver secrets,
    IEmailSender sender,
    NotificationWorkerOptions options,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Notification worker {WorkerId} started.", options.WorkerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await queue.DequeueAsync(options.WorkerId, options.LeaseDuration, stoppingToken);
                if (job is null)
                {
                    await Task.Delay(options.PollInterval, stoppingToken);
                    continue;
                }

                await ProcessAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError("Notification worker polling failed with {ErrorType}.",
                    exception.GetType().Name);
                await Task.Delay(options.PollInterval, stoppingToken);
            }
        }
    }

    private async Task ProcessAsync(EmailNotificationJob job, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var emailProfiles = scope.ServiceProvider.GetRequiredService<IEmailProfileRepository>();
        var rooms = scope.ServiceProvider.GetRequiredService<IRoomRepository>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditTrail>();
        EmailDeliveryResult result;
        try
        {
            string? deploymentId = null;
            if (job.RoomId.HasValue)
            {
                var room = await rooms.FindAsync(job.TenantId, job.RoomId.Value, cancellationToken);
                if (room is null)
                {
                    await FailAsync(job, EmailDeliveryResult.Permanent("RoomNotFound", "Room was not found for the tenant."), audit, cancellationToken);
                    return;
                }
                deploymentId = room.DeploymentId;
            }

            var enabled = await configuration.ResolveAsync(job.TenantId, deploymentId, job.RoomId, "notifications.email-enabled", cancellationToken);
            if (enabled?.Value is { } enabledValue && enabledValue.ValueKind == System.Text.Json.JsonValueKind.False)
            {
                await FailAsync(job, EmailDeliveryResult.Permanent("EmailDisabled", "Email notifications are disabled by configuration."), audit, cancellationToken);
                return;
            }

            var profile = await emailProfiles.GetEffectiveAsync(job.TenantId, job.RoomId, cancellationToken);
            if (profile is null || !profile.IsEnabled)
            {
                await FailAsync(job, EmailDeliveryResult.Permanent("EmailProfileUnavailable", "No enabled email profile is configured."), audit, cancellationToken);
                return;
            }

            string? password = null;
            if (profile.PasswordSecretReference is not null)
            {
                password = await secrets.ResolveAsync(job.TenantId, profile.PasswordSecretReference, cancellationToken);
                if (password is null)
                {
                    await FailAsync(job, EmailDeliveryResult.Permanent("EmailCredentialUnavailable", "Email credential could not be resolved."), audit, cancellationToken);
                    return;
                }
            }

            result = await sender.SendAsync(
                new SmtpDeliverySettings(profile.SmtpHost, profile.SmtpPort, profile.SecurityMode.ToString(), profile.Username, password, profile.SenderAddress, profile.SenderName),
                new EmailDeliveryRequest(job.NotificationId, job.To, job.Cc, job.Bcc, job.Subject, job.Body, job.BodyFormat),
                cancellationToken);
        }
        catch (NotSupportedException)
        {
            result = EmailDeliveryResult.Permanent("SecretProviderUnsupported", "The configured secret provider is unsupported.");
        }
        catch (InvalidOperationException)
        {
            result = EmailDeliveryResult.Permanent("NotificationConfigurationInvalid", "Email notification configuration is invalid.");
        }

        if (result.Succeeded)
        {
            await queue.MarkSucceededAsync(job.TenantId, job.NotificationId, options.WorkerId,
                job.Attempts, cancellationToken);
            await AppendAuditAsync(job, AuditAction.EmailNotificationSent, true, null, audit, cancellationToken);
            logger.LogInformation("Email notification {NotificationId} sent on attempt {Attempt}.", job.NotificationId, job.Attempts);
            return;
        }

        await FailAsync(job, result, audit, cancellationToken);
    }

    private async Task FailAsync(
        EmailNotificationJob job,
        EmailDeliveryResult result,
        IAuditTrail audit,
        CancellationToken cancellationToken)
    {
        var retryDelay = TimeSpan.FromSeconds(Math.Min(900, 15 * Math.Pow(2, Math.Max(0, job.Attempts - 1))));
        var receipt = await queue.MarkFailedAsync(job.TenantId, job.NotificationId,
            options.WorkerId, job.Attempts, result, retryDelay, cancellationToken);
        await AppendAuditAsync(job, AuditAction.EmailNotificationFailed, false, result.ErrorCode, audit, cancellationToken, receipt.Status);
        logger.LogWarning("Email notification {NotificationId} moved to {Status} after attempt {Attempt}. Error code: {ErrorCode}",
            job.NotificationId, receipt.Status, job.Attempts, result.ErrorCode);
    }

    private ValueTask AppendAuditAsync(
        EmailNotificationJob job, string action, bool succeeded, string? failureReason,
        IAuditTrail audit, CancellationToken cancellationToken,
        EmailNotificationStatus status = EmailNotificationStatus.Succeeded) =>
        audit.AppendAsync(new AuditEvent(
            Guid.NewGuid(), job.TenantId, job.RequestedByUserId, action, "EmailNotification",
            job.NotificationId.ToString(), succeeded, failureReason,
            new Dictionary<string, string>
            {
                ["attempt"] = job.Attempts.ToString(),
                ["status"] = status.ToString(),
                ["roomId"] = job.RoomId?.ToString() ?? string.Empty
            }, DateTimeOffset.UtcNow), cancellationToken);
}
