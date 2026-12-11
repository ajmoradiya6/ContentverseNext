using System.Collections.Frozen;

namespace Contentverse.Modules.Repository;

public enum RepositoryAccessLocationType
{
    Room,
    Folder,
    Document
}

public enum RepositoryFolderAccessMode
{
    Inherit,
    Restricted
}

public sealed record RepositoryPermissionLocation(Guid RoomId, Guid? FolderId)
{
    public RepositoryAccessLocationType LocationType =>
        FolderId.HasValue ? RepositoryAccessLocationType.Folder : RepositoryAccessLocationType.Room;

    public static RepositoryPermissionLocation ForRoom(Guid roomId) =>
        Create(roomId, null);

    public static RepositoryPermissionLocation ForFolder(Guid roomId, Guid folderId) =>
        Create(roomId, folderId);

    private static RepositoryPermissionLocation Create(Guid roomId, Guid? folderId)
    {
        if (roomId == Guid.Empty) throw new ArgumentException("A room is required.", nameof(roomId));
        if (folderId == Guid.Empty) throw new ArgumentException("A folder is required.", nameof(folderId));
        return new(roomId, folderId);
    }
}

/// <summary>
/// Stable product rules for repository authorization. Room and folder locations may own access
/// assignments. Documents always inherit the effective location of their containing folder, or
/// the room root when they are filed directly in a room.
/// </summary>
public static class RepositoryPermissionModel
{
    private static readonly FrozenSet<string> AssignablePermissions = new[]
    {
        RepositoryPermissionCodes.Browse,
        RepositoryPermissionCodes.Read,
        RepositoryPermissionCodes.Create,
        RepositoryPermissionCodes.CreateFolder,
        RepositoryPermissionCodes.Modify,
        RepositoryPermissionCodes.CheckOut,
        RepositoryPermissionCodes.Annotate,
        RepositoryPermissionCodes.Delete,
        RepositoryPermissionCodes.Download,
        RepositoryPermissionCodes.Print,
        RepositoryPermissionCodes.Share,
        RepositoryPermissionCodes.ParticipateInWorkflow,
        RepositoryPermissionCodes.ManageAccess
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlySet<string> LocationPermissionCodes => AssignablePermissions;

    public static bool SupportsDirectAccess(RepositoryAccessLocationType locationType) =>
        locationType is RepositoryAccessLocationType.Room or RepositoryAccessLocationType.Folder;

    public static RepositoryPermissionLocation ResolveDocumentLocation(Guid roomId, Guid? folderId) =>
        folderId.HasValue
            ? RepositoryPermissionLocation.ForFolder(roomId, folderId.Value)
            : RepositoryPermissionLocation.ForRoom(roomId);

    public static RepositoryFolderAccessMode ResolveAccessMode(
        RepositoryPermissionLocation location, bool hasLocalOverride) =>
        location.LocationType == RepositoryAccessLocationType.Room || hasLocalOverride
            ? RepositoryFolderAccessMode.Restricted
            : RepositoryFolderAccessMode.Inherit;

    public static void ValidateAccessChange(
        RepositoryPermissionLocation location,
        RepositoryFolderAccessMode accessMode,
        int assignmentCount)
    {
        if (!SupportsDirectAccess(location.LocationType))
            throw new ArgumentException("Only rooms and folders can own access settings.");
        if (assignmentCount < 0)
            throw new ArgumentOutOfRangeException(nameof(assignmentCount));
        if (location.LocationType == RepositoryAccessLocationType.Room
            && accessMode == RepositoryFolderAccessMode.Inherit)
            throw new ArgumentException("A room cannot inherit access. Configure room access directly.");
        if (accessMode == RepositoryFolderAccessMode.Inherit && assignmentCount != 0)
            throw new ArgumentException("An inherited folder cannot contain direct assignments.");
        if (accessMode == RepositoryFolderAccessMode.Restricted && assignmentCount == 0)
            throw new ArgumentException("Restricted access requires at least one group or user assignment.");
    }

    public static void ValidateRestrictedAccessSafety(
        bool hasBrowseGrant,
        bool hasAccessManagerGrant)
    {
        if (!hasBrowseGrant)
            throw new ArgumentException(
                "Restricted access must allow at least one group or user to browse this location.");
        if (!hasAccessManagerGrant)
            throw new ArgumentException(
                "Restricted access must keep at least one group or user with Manage repository access permission.");
    }
}
