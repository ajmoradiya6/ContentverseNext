using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Contentverse.Api;

internal sealed class DocumentCollaborationChangeFeed
{
    private readonly ConcurrentDictionary<Guid, SubscriptionState> subscriptions = new();
    private readonly object subscriptionGate = new();
    private readonly int maximumSubscriptions;
    private readonly int maximumDocumentSubscriptions;

    public DocumentCollaborationChangeFeed() : this(10_000, 500) { }

    internal DocumentCollaborationChangeFeed(int maximumSubscriptions, int maximumDocumentSubscriptions)
    {
        if (maximumSubscriptions < 1 || maximumDocumentSubscriptions < 1
            || maximumDocumentSubscriptions > maximumSubscriptions)
            throw new ArgumentOutOfRangeException(nameof(maximumSubscriptions));
        this.maximumSubscriptions = maximumSubscriptions;
        this.maximumDocumentSubscriptions = maximumDocumentSubscriptions;
    }

    public DocumentCollaborationChangeSubscription Subscribe(string tenantId, Guid documentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (documentId == Guid.Empty) throw new ArgumentException("A document is required.", nameof(documentId));

        lock (subscriptionGate)
        {
            if (subscriptions.Count >= maximumSubscriptions
                || subscriptions.Values.Count(value =>
                    string.Equals(value.TenantId, tenantId, StringComparison.Ordinal)
                    && value.DocumentId == documentId) >= maximumDocumentSubscriptions)
                throw new InvalidOperationException("The document collaboration live-update connection limit has been reached.");

            var id = Guid.NewGuid();
            var state = new SubscriptionState(
                tenantId,
                documentId,
                Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false
                }));
            subscriptions[id] = state;
            return new DocumentCollaborationChangeSubscription(state.Channel.Reader, () =>
            {
                lock (subscriptionGate) subscriptions.TryRemove(id, out _);
            });
        }
    }

    public void Publish(string tenantId, Guid documentId)
    {
        foreach (var subscription in subscriptions.Values)
            if (string.Equals(subscription.TenantId, tenantId, StringComparison.Ordinal)
                && subscription.DocumentId == documentId)
                subscription.Channel.Writer.TryWrite(true);
    }

    private sealed record SubscriptionState(string TenantId, Guid DocumentId, Channel<bool> Channel);
}

internal sealed class DocumentCollaborationChangeSubscription(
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
