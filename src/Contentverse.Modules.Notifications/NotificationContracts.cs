namespace Contentverse.Modules.Notifications;

public interface IEmailNotificationQueue
{
    ValueTask<EmailNotificationReceipt> EnqueueAsync(QueueEmailNotificationCommand command, CancellationToken cancellationToken = default);
    ValueTask<EmailNotificationJob?> DequeueAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    ValueTask MarkSucceededAsync(string tenantId, Guid notificationId, string workerId, int expectedAttempt, CancellationToken cancellationToken = default);
    ValueTask<EmailNotificationReceipt> MarkFailedAsync(string tenantId, Guid notificationId, string workerId, int expectedAttempt, EmailDeliveryResult result, TimeSpan retryDelay, CancellationToken cancellationToken = default);
    ValueTask<EmailNotificationReceipt?> FindAsync(string tenantId, Guid notificationId, CancellationToken cancellationToken = default);
    ValueTask<NotificationDeliveryHealth> GetHealthAsync(string tenantId, CancellationToken cancellationToken = default);
}

public interface IEmailSender
{
    ValueTask<EmailDeliveryResult> SendAsync(SmtpDeliverySettings settings, EmailDeliveryRequest request, CancellationToken cancellationToken = default);
}

public interface ISecretValueResolver
{
    ValueTask<string?> ResolveAsync(string tenantId, string secretReference, CancellationToken cancellationToken = default);
}

public interface ISmsNotificationQueue
{
    ValueTask EnqueueAsync(QueueSmsNotificationCommand command, CancellationToken cancellationToken = default);
    ValueTask<SmsNotificationJob?> DequeueAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    ValueTask MarkSucceededAsync(string tenantId, Guid notificationId, string workerId, int expectedAttempt, string? providerMessageId, CancellationToken cancellationToken = default);
    ValueTask MarkFailedAsync(string tenantId, Guid notificationId, string workerId, int expectedAttempt, SmsDeliveryResult result, TimeSpan retryDelay, CancellationToken cancellationToken = default);
}

public interface ISmsSender
{
    ValueTask<SmsDeliveryResult> SendAsync(SmsDeliveryRequest request, CancellationToken cancellationToken = default);
}
