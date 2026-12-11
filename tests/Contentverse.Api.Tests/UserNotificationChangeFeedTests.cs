using Contentverse.Api;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class UserNotificationChangeFeedTests
{
    [Fact]
    public async Task Change_signals_are_delivered_only_to_the_matching_tenant()
    {
        var feed = new UserNotificationChangeFeed();
        await using var firstTenant = feed.Subscribe("tenant-a");
        await using var secondTenant = feed.Subscribe("tenant-b");

        feed.Publish("tenant-a");

        using var receivedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        Assert.True(await firstTenant.WaitAsync(receivedTimeout.Token));
        using var isolatedTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await secondTenant.WaitAsync(isolatedTimeout.Token));
    }

    [Fact]
    public async Task Subscription_capacity_is_bounded_and_disposal_releases_capacity()
    {
        var feed = new UserNotificationChangeFeed(2, 1);
        var first = feed.Subscribe("tenant-a");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => feed.Subscribe("tenant-a")));

        var second = feed.Subscribe("tenant-b");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => feed.Subscribe("tenant-c")));

        await first.DisposeAsync();
        await using var replacement = feed.Subscribe("tenant-c");
        await second.DisposeAsync();
    }
}
