namespace Contentverse.Modules.Notifications;

public enum UserNotificationSeverity { Info, Attention, Urgent }
public enum UserNotificationView { All, Unread, ActionRequired }

public sealed record UserNotification(
    Guid NotificationId,
    string EventType,
    string EntityType,
    string EntityId,
    Guid? RoomId,
    UserNotificationSeverity Severity,
    string Title,
    string Message,
    string ActionUrl,
    bool RequiresAction,
    DateTimeOffset? ReadAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset CreatedAt);

public sealed record UserNotificationPage(
    IReadOnlyList<UserNotification> Items,
    int TotalCount,
    int UnreadCount,
    int ActionRequiredCount,
    string? NextCursor);

public sealed record PublishUserNotificationCommand(
    string TenantId,
    string RecipientUserId,
    Guid? RoomId,
    string EventType,
    string EntityType,
    string EntityId,
    UserNotificationSeverity Severity,
    string Title,
    string Message,
    string ActionUrl,
    bool RequiresAction,
    string DeduplicationKey,
    string? ActorUserId = null,
    IReadOnlyDictionary<string, string>? Payload = null);

public interface IUserNotificationPublisher
{
    ValueTask PublishAsync(
        PublishUserNotificationCommand command,
        CancellationToken cancellationToken = default);
}

public interface IUserNotificationRepository
{
    ValueTask<UserNotificationPage> ListAsync(
        string tenantId,
        string recipientUserId,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default);

    ValueTask<UserNotificationPage> ListAsync(
        string tenantId,
        string recipientUserId,
        int limit,
        string? cursor,
        UserNotificationView view,
        CancellationToken cancellationToken = default);

    ValueTask<int> GetUnreadCountAsync(
        string tenantId,
        string recipientUserId,
        CancellationToken cancellationToken = default);

    ValueTask<bool> MarkReadAsync(
        string tenantId,
        string recipientUserId,
        Guid notificationId,
        CancellationToken cancellationToken = default);

    ValueTask<int> MarkAllReadAsync(
        string tenantId,
        string recipientUserId,
        CancellationToken cancellationToken = default);

    ValueTask<int> DismissReadAsync(
        string tenantId,
        string recipientUserId,
        CancellationToken cancellationToken = default);

    ValueTask<bool> DismissAsync(
        string tenantId,
        string recipientUserId,
        Guid notificationId,
        CancellationToken cancellationToken = default);

    ValueTask<int> ResolveEntityAsync(
        string tenantId,
        string entityType,
        string entityId,
        CancellationToken cancellationToken = default);

    ValueTask<int> PurgeExpiredAsync(
        DateTimeOffset dismissedBefore,
        DateTimeOffset resolvedBefore,
        int limit,
        CancellationToken cancellationToken = default);

}

public sealed class NullUserNotificationRepository : IUserNotificationRepository
{
    public ValueTask<UserNotificationPage> ListAsync(string tenantId, string recipientUserId, int limit, string? cursor, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new UserNotificationPage([], 0, 0, 0, null));
    public ValueTask<UserNotificationPage> ListAsync(string tenantId, string recipientUserId, int limit, string? cursor, UserNotificationView view, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new UserNotificationPage([], 0, 0, 0, null));
    public ValueTask<int> GetUnreadCountAsync(string tenantId, string recipientUserId, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    public ValueTask<bool> MarkReadAsync(string tenantId, string recipientUserId, Guid notificationId, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    public ValueTask<int> MarkAllReadAsync(string tenantId, string recipientUserId, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    public ValueTask<int> DismissReadAsync(string tenantId, string recipientUserId, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    public ValueTask<bool> DismissAsync(string tenantId, string recipientUserId, Guid notificationId, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    public ValueTask<int> ResolveEntityAsync(string tenantId, string entityType, string entityId, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    public ValueTask<int> PurgeExpiredAsync(DateTimeOffset dismissedBefore, DateTimeOffset resolvedBefore, int limit, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
}


public sealed class NullUserNotificationPublisher : IUserNotificationPublisher
{
    public ValueTask PublishAsync(PublishUserNotificationCommand command, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;
}
