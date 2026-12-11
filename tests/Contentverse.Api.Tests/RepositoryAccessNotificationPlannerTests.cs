using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryAccessNotificationPlannerTests
{
    [Fact]
    public void Only_changed_direct_users_are_notified()
    {
        var actor = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var unchanged = Guid.NewGuid();
        var group = Guid.NewGuid();
        var readerRole = Guid.NewGuid();
        var before = Resolution([
            Assignment("User", actor, readerRole, "Reader", "Allow"),
            Assignment("User", unchanged, readerRole, "Reader", "Allow"),
            Assignment("Group", group, readerRole, "Reader", "Allow")
        ]);
        var after = Resolution([
            Assignment("User", actor, null, null, "NoAccess"),
            Assignment("User", recipient, readerRole, "Reader", "Allow"),
            Assignment("User", unchanged, readerRole, "Reader", "Allow")
        ]);

        var notification = Assert.Single(RepositoryAccessNotificationPlanner.Plan(
            "tenant-a", before, after, actor, "administrator", Guid.NewGuid()));

        Assert.Equal(recipient.ToString(), notification.RecipientUserId);
        Assert.Equal("repository.access-granted", notification.EventType);
        Assert.Equal(UserNotificationSeverity.Info, notification.Severity);
        Assert.Equal("/documents?roomId=00000000-0000-0000-0000-000000000001&folder=00000000-0000-0000-0000-000000000002", notification.ActionUrl);
        Assert.False(notification.RequiresAction);
    }

    [Fact]
    public void Restrictions_and_removed_rules_use_security_safe_targets()
    {
        var restricted = Guid.NewGuid();
        var removed = Guid.NewGuid();
        var readerRole = Guid.NewGuid();
        var before = Resolution([
            Assignment("User", restricted, readerRole, "Reader", "Allow"),
            Assignment("User", removed, readerRole, "Reader", "Allow")
        ]);
        var after = Resolution([
            Assignment("User", restricted, null, null, "NoAccess")
        ]);

        var notifications = RepositoryAccessNotificationPlanner.Plan(
            "tenant-a", before, after, null, "administrator", Guid.NewGuid());

        Assert.Equal(2, notifications.Count);
        Assert.All(notifications, notification => Assert.Equal("/documents", notification.ActionUrl));
        Assert.Contains(notifications, notification =>
            notification.RecipientUserId == restricted.ToString()
            && notification.EventType == "repository.access-restricted"
            && notification.Severity == UserNotificationSeverity.Attention);
        Assert.Contains(notifications, notification =>
            notification.RecipientUserId == removed.ToString()
            && notification.EventType == "repository.access-updated");
    }

    private static RepositoryAccessResolution Resolution(IReadOnlyList<RepositoryAccessAssignmentRecord> assignments) => new(
        Guid.Parse("00000000-0000-0000-0000-000000000001"),
        Guid.Parse("00000000-0000-0000-0000-000000000002"),
        "Finance / Invoices", true, "Folder",
        Guid.Parse("00000000-0000-0000-0000-000000000002"),
        "Invoices", 1, true, assignments);

    private static RepositoryAccessAssignmentRecord Assignment(
        string subjectType, Guid subjectId, Guid? roleId, string? roleName, string effect) => new(
        Guid.NewGuid(), subjectType, subjectId, subjectType == "User" ? "User" : "Group",
        roleId, roleName?.ToLowerInvariant(), roleName, effect);
}
