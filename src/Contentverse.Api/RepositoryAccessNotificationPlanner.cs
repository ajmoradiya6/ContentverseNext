using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Api;

internal static class RepositoryAccessNotificationPlanner
{
    public static IReadOnlyList<PublishUserNotificationCommand> Plan(
        string tenantId,
        RepositoryAccessResolution? before,
        RepositoryAccessResolution after,
        Guid? actorUserId,
        string actorIdentifier,
        Guid changeId)
    {
        var previous = DirectUsers(before);
        var current = DirectUsers(after);
        var actionUrl = after.FolderId is Guid folderId
            ? $"/documents?roomId={after.RoomId}&folder={folderId}"
            : $"/documents?roomId={after.RoomId}";
        var entityType = after.FolderId is null ? "Room" : "RepositoryFolder";
        var entityId = (after.FolderId ?? after.RoomId).ToString();
        var result = new List<PublishUserNotificationCommand>();

        foreach (var subjectId in previous.Keys.Union(current.Keys).Order())
        {
            if (subjectId == actorUserId) continue;
            previous.TryGetValue(subjectId, out var oldAssignment);
            current.TryGetValue(subjectId, out var newAssignment);
            if (SameAccess(oldAssignment, newAssignment)) continue;

            var (eventType, severity, title, message, target) = Describe(
                after.ResourceName, oldAssignment, newAssignment, actionUrl);
            result.Add(new(
                tenantId, subjectId.ToString(), after.RoomId, eventType, entityType, entityId,
                severity, title, message, target, false,
                $"RepositoryAccessChanged:{changeId}:{subjectId}", actorIdentifier,
                new Dictionary<string, string>
                {
                    ["resourceName"] = after.ResourceName,
                    ["previousAccess"] = AccessLabel(oldAssignment),
                    ["currentAccess"] = AccessLabel(newAssignment)
                }));
        }
        return result;
    }

    private static Dictionary<Guid, RepositoryAccessAssignmentRecord> DirectUsers(RepositoryAccessResolution? value) =>
        value?.Assignments
            .Where(assignment => assignment.SubjectType.Equals("User", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(assignment => assignment.SubjectId)
        ?? new Dictionary<Guid, RepositoryAccessAssignmentRecord>();

    private static bool SameAccess(
        RepositoryAccessAssignmentRecord? previous,
        RepositoryAccessAssignmentRecord? current) =>
        previous?.Effect == current?.Effect && previous?.RepositoryRoleId == current?.RepositoryRoleId;

    private static (string EventType, UserNotificationSeverity Severity, string Title, string Message, string ActionUrl) Describe(
        string resourceName,
        RepositoryAccessAssignmentRecord? previous,
        RepositoryAccessAssignmentRecord? current,
        string actionUrl)
    {
        if (current?.Effect == "NoAccess")
            return ("repository.access-restricted", UserNotificationSeverity.Attention,
                $"Access restricted for {resourceName}",
                "A direct No Access rule now applies to this location. Contact an administrator if this is unexpected.",
                "/documents");
        if (current is not null && previous is null)
            return ("repository.access-granted", UserNotificationSeverity.Info,
                $"Access granted to {resourceName}",
                $"You now have {current.RoleName ?? "repository"} access to this location.", actionUrl);
        if (current is not null)
            return ("repository.access-updated", UserNotificationSeverity.Info,
                $"Access updated for {resourceName}",
                $"Your direct access is now {current.RoleName ?? "repository access"}.", actionUrl);
        return ("repository.access-updated", UserNotificationSeverity.Attention,
            $"Access changed for {resourceName}",
            "Your direct access rule was removed. Access may now be inherited from a parent location or group.",
            "/documents");
    }

    private static string AccessLabel(RepositoryAccessAssignmentRecord? value) => value is null
        ? "None"
        : value.Effect == "NoAccess" ? "No access" : value.RoleName ?? value.RoleCode ?? "Allowed";
}
