using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Npgsql;

namespace Contentverse.Api;

internal sealed class UserNotificationChangeFeed
{
    private readonly ConcurrentDictionary<Guid, SubscriptionState> subscriptions = new();
    private readonly object subscriptionGate = new();
    private readonly int maximumSubscriptions;
    private readonly int maximumTenantSubscriptions;

    public UserNotificationChangeFeed() : this(10_000, 2_000) { }

    internal UserNotificationChangeFeed(int maximumSubscriptions, int maximumTenantSubscriptions)
    {
        if (maximumSubscriptions < 1 || maximumTenantSubscriptions < 1
            || maximumTenantSubscriptions > maximumSubscriptions)
            throw new ArgumentOutOfRangeException(nameof(maximumSubscriptions));
        this.maximumSubscriptions = maximumSubscriptions;
        this.maximumTenantSubscriptions = maximumTenantSubscriptions;
    }

    public UserNotificationChangeSubscription Subscribe(string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        lock (subscriptionGate)
        {
            if (subscriptions.Count >= maximumSubscriptions
                || subscriptions.Values.Count(value =>
                    string.Equals(value.TenantId, tenantId, StringComparison.Ordinal)) >= maximumTenantSubscriptions)
                throw new InvalidOperationException("The notification live-update connection limit has been reached.");

            var id = Guid.NewGuid();
            var state = new SubscriptionState(
                tenantId,
                Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false
                }));
            subscriptions[id] = state;
            return new UserNotificationChangeSubscription(state.Channel.Reader, () =>
            {
                lock (subscriptionGate) subscriptions.TryRemove(id, out _);
            });
        }
    }

    public void Publish(string tenantId)
    {
        foreach (var subscription in subscriptions.Values)
            if (string.Equals(subscription.TenantId, tenantId, StringComparison.Ordinal))
                subscription.Channel.Writer.TryWrite(true);
    }

    private sealed record SubscriptionState(string TenantId, Channel<bool> Channel);
}

internal sealed class UserNotificationChangeSubscription(
    ChannelReader<bool> reader,
    Action unsubscribe) : IAsyncDisposable
{
    public ValueTask<bool> WaitAsync(CancellationToken cancellationToken) => reader.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        unsubscribe();
        return ValueTask.CompletedTask;
    }
}

internal sealed class PostgreSqlUserNotificationChangeListener(
    NpgsqlDataSource dataSource,
    UserNotificationChangeFeed feed,
    ILogger<PostgreSqlUserNotificationChangeListener> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError("The user notification live-update listener disconnected with {ErrorType}; reconnecting.",
                    exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        connection.Notification += (_, args) => Publish(args.Payload);
        await using (var command = new NpgsqlCommand("LISTEN contentverse_user_notification_changed", connection))
            await command.ExecuteNonQueryAsync(cancellationToken);

        logger.LogInformation("User notification live-update listener is ready.");
        while (!cancellationToken.IsCancellationRequested)
            await connection.WaitAsync(cancellationToken);
    }

    private void Publish(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("tenantId", out var tenant))
            {
                var tenantId = tenant.GetString();
                if (!string.IsNullOrWhiteSpace(tenantId)) feed.Publish(tenantId);
            }
        }
        catch (JsonException exception)
        {
            logger.LogWarning("Ignored an invalid user notification live-update payload with {ErrorType}.",
                exception.GetType().Name);
        }
    }
}
