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
    DateTimeOffset CreatedAt,
    DateTimeOffset LeaseExpiresAt);

public sealed record EmailNotificationReceipt(
    Guid NotificationId,
    string TenantId,
    EmailNotificationStatus Status,
    int Attempts,
    int MaxAttempts,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt);

public sealed record NotificationDeliveryHealth(
    int GeneratedLast24Hours,
    int UnreadInApp,
    int ActionRequiredInApp,
    int QueuedEmails,
    int ProcessingEmails,
    int RetryScheduledEmails,
    int DeadLetteredEmails,
    int DeliveredLast24Hours,
    DateTimeOffset? OldestPendingEmailAt,
    DateTimeOffset? LastDeliveredEmailAt,
    DateTimeOffset? LastFailedEmailAt,
    string? LastFailureCode);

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

public sealed record QueueSmsNotificationCommand(
    Guid NotificationId, string TenantId, Guid? RoomId, string RequestedByUserId,
    string IdempotencyKey, string? CorrelationId, string To, string Body,
    int MaxAttempts, DateTimeOffset CreatedAt);

public sealed record SmsNotificationJob(
    Guid NotificationId, string TenantId, Guid? RoomId, string RequestedByUserId,
    string? CorrelationId, string To, string Body, int Attempts, int MaxAttempts,
    DateTimeOffset CreatedAt, DateTimeOffset LeaseExpiresAt);

public sealed record SmsDeliveryResult(
    bool Succeeded, bool IsTransient, string? ProviderMessageId,
    string? ErrorCode, string? ErrorMessage)
{
    public static SmsDeliveryResult Success(string? providerMessageId) => new(true, false, providerMessageId, null, null);
    public static SmsDeliveryResult Transient(string code, string message) => new(false, true, null, code, message);
    public static SmsDeliveryResult Permanent(string code, string message) => new(false, false, null, code, message);
}

public sealed record SmsDeliveryRequest(Guid NotificationId, string TenantId, string To, string Body);
