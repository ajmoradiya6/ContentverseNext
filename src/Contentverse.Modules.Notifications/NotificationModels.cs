namespace Contentverse.Modules.Notifications;

public enum EmailBodyFormat { PlainText, Html }
public enum EmailNotificationStatus { Queued, Processing, RetryScheduled, Succeeded, DeadLettered }

public sealed record QueueEmailNotificationCommand(
    Guid NotificationId,
    string TenantId,
    Guid? RoomId,
    string RequestedByUserId,
    string? IdempotencyKey,
    string? CorrelationId,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string Body,
    EmailBodyFormat BodyFormat,
    int MaxAttempts,
    DateTimeOffset CreatedAt);

public sealed record EmailNotificationJob(
    Guid NotificationId,
    string TenantId,
    Guid? RoomId,
    string RequestedByUserId,
    string? CorrelationId,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string Body,
    EmailBodyFormat BodyFormat,
    EmailNotificationStatus Status,
    int Attempts,
    int MaxAttempts,
    DateTimeOffset CreatedAt);

public sealed record EmailNotificationReceipt(
    Guid NotificationId,
    string TenantId,
    EmailNotificationStatus Status,
    int Attempts,
    int MaxAttempts,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt);

public sealed record EmailDeliveryRequest(
    Guid NotificationId,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string Body,
    EmailBodyFormat BodyFormat);

public sealed record SmtpDeliverySettings(
    string Host,
    int Port,
    string SecurityMode,
    string? Username,
    string? Password,
    string SenderAddress,
    string SenderName);

public sealed record EmailDeliveryResult(bool Succeeded, bool IsTransient, string? ErrorCode, string? ErrorMessage)
{
    public static EmailDeliveryResult Success() => new(true, false, null, null);
    public static EmailDeliveryResult Transient(string code, string message) => new(false, true, code, message);
    public static EmailDeliveryResult Permanent(string code, string message) => new(false, false, code, message);
}
