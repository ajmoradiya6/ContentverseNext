namespace Contentverse.Modules.Notifications;

public interface IEmailNotificationQueue
{
    ValueTask<EmailNotificationReceipt> EnqueueAsync(QueueEmailNotificationCommand command, CancellationToken cancellationToken = default);
    ValueTask<EmailNotificationJob?> DequeueAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    ValueTask MarkSucceededAsync(Guid notificationId, string workerId, CancellationToken cancellationToken = default);
    ValueTask<EmailNotificationReceipt> MarkFailedAsync(Guid notificationId, string workerId, EmailDeliveryResult result, TimeSpan retryDelay, CancellationToken cancellationToken = default);
    ValueTask<EmailNotificationReceipt?> FindAsync(string tenantId, Guid notificationId, CancellationToken cancellationToken = default);
}

public interface IEmailSender
{
    ValueTask<EmailDeliveryResult> SendAsync(SmtpDeliverySettings settings, EmailDeliveryRequest request, CancellationToken cancellationToken = default);
}

public interface ISecretValueResolver
{
    ValueTask<string?> ResolveAsync(string tenantId, string secretReference, CancellationToken cancellationToken = default);
}
