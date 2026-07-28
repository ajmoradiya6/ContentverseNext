using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Notification;

public sealed class DryRunEmailSender(ILogger<DryRunEmailSender> logger) : IEmailSender
{
    public ValueTask<EmailDeliveryResult> SendAsync(
        SmtpDeliverySettings settings, EmailDeliveryRequest request, CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "Dry-run email notification {NotificationId}: {RecipientCount} recipients through {Host}:{Port}.",
            request.NotificationId, request.To.Count + request.Cc.Count + request.Bcc.Count, settings.Host, settings.Port);
        return ValueTask.FromResult(EmailDeliveryResult.Success());
    }
}
