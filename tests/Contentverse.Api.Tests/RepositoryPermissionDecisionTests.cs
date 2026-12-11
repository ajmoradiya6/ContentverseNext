using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryPermissionDecisionTests
{
    [Theory]
    [InlineData(RepositoryAccessLocationType.Room, true)]
    [InlineData(RepositoryAccessLocationType.Folder, true)]
    [InlineData(RepositoryAccessLocationType.Document, false)]
    public void Only_rooms_and_folders_support_direct_access(
        RepositoryAccessLocationType locationType, bool expected) =>
        Assert.Equal(expected, RepositoryPermissionModel.SupportsDirectAccess(locationType));

    [Fact]
    public void Room_root_document_inherits_room_permissions()
    {
        var roomId = Guid.NewGuid();

        var location = RepositoryPermissionModel.ResolveDocumentLocation(roomId, null);

        Assert.Equal(roomId, location.RoomId);
        Assert.Null(location.FolderId);
        Assert.Equal(RepositoryAccessLocationType.Room, location.LocationType);
    }

    [Fact]
    public void Folder_document_inherits_folder_permissions()
    {
        var roomId = Guid.NewGuid();
        var folderId = Guid.NewGuid();

        var location = RepositoryPermissionModel.ResolveDocumentLocation(roomId, folderId);

        Assert.Equal(roomId, location.RoomId);
        Assert.Equal(folderId, location.FolderId);
        Assert.Equal(RepositoryAccessLocationType.Folder, location.LocationType);
    }

    [Fact]
    public void Room_and_folder_roles_keep_visibility_actions_and_workflow_permissions()
    {
        Assert.Contains(RepositoryPermissionCodes.Browse, RepositoryPermissionModel.LocationPermissionCodes);
        Assert.Contains(RepositoryPermissionCodes.Read, RepositoryPermissionModel.LocationPermissionCodes);
        Assert.Contains(RepositoryPermissionCodes.CreateFolder, RepositoryPermissionModel.LocationPermissionCodes);
        Assert.Contains(RepositoryPermissionCodes.ParticipateInWorkflow, RepositoryPermissionModel.LocationPermissionCodes);
    }

    [Fact]
    public void Room_access_is_always_restricted_and_folder_access_can_inherit()
    {
        var room = RepositoryPermissionLocation.ForRoom(Guid.NewGuid());
        var folder = RepositoryPermissionLocation.ForFolder(room.RoomId, Guid.NewGuid());

        Assert.Equal(RepositoryFolderAccessMode.Restricted,
            RepositoryPermissionModel.ResolveAccessMode(room, false));
        Assert.Equal(RepositoryFolderAccessMode.Inherit,
            RepositoryPermissionModel.ResolveAccessMode(folder, false));
        Assert.Equal(RepositoryFolderAccessMode.Restricted,
            RepositoryPermissionModel.ResolveAccessMode(folder, true));
    }

    [Fact]
    public void Room_cannot_be_saved_as_inherited()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            RepositoryPermissionModel.ValidateAccessChange(
                RepositoryPermissionLocation.ForRoom(Guid.NewGuid()),
                RepositoryFolderAccessMode.Inherit, 0));

        Assert.Contains("room cannot inherit", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Inherited_folder_cannot_have_direct_assignments()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            RepositoryPermissionModel.ValidateAccessChange(
                RepositoryPermissionLocation.ForFolder(Guid.NewGuid(), Guid.NewGuid()),
                RepositoryFolderAccessMode.Inherit, 1));

        Assert.Contains("cannot contain direct assignments", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Restricted_location_requires_an_assignment()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            RepositoryPermissionModel.ValidateAccessChange(
                RepositoryPermissionLocation.ForFolder(Guid.NewGuid(), Guid.NewGuid()),
                RepositoryFolderAccessMode.Restricted, 0));

        Assert.Contains("requires at least one", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Restricted_location_requires_someone_who_can_browse()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            RepositoryPermissionModel.ValidateRestrictedAccessSafety(false, true));

        Assert.Contains("browse", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Restricted_location_requires_someone_who_can_manage_access()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            RepositoryPermissionModel.ValidateRestrictedAccessSafety(true, false));

        Assert.Contains("manage repository access", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Restricted_location_is_safe_with_browse_and_access_management()
    {
        RepositoryPermissionModel.ValidateRestrictedAccessSafety(true, true);
    }

    [Fact]
    public void Product_entitlement_is_an_outer_limit() =>
        Assert.False(RepositoryPermissionDecision.Evaluate(
            false, false, [new("Allow", true)]));

    [Fact]
    public void Location_without_security_scope_is_denied_after_cutover() =>
        Assert.False(RepositoryPermissionDecision.Evaluate(true, false, []));

    [Fact]
    public void Scoped_location_is_deny_by_default() =>
        Assert.False(RepositoryPermissionDecision.Evaluate(true, true, []));

    [Fact]
    public void Matching_role_must_include_requested_permission()
    {
        Assert.True(RepositoryPermissionDecision.Evaluate(
            true, true, [new("Allow", true)]));
        Assert.False(RepositoryPermissionDecision.Evaluate(
            true, true, [new("Allow", false)]));
    }

    [Fact]
    public void No_access_overrides_all_matching_allow_roles() =>
        Assert.False(RepositoryPermissionDecision.Evaluate(
            true, true, [new("Allow", true), new("NoAccess", false)]));

    [Fact]
    public void Authorization_cutover_is_ready_only_when_every_preflight_check_passes()
    {
        var readiness = RepositoryAuthorizationReadiness.Create(
            true, true, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);

        Assert.True(readiness.IsReady);
        Assert.Empty(readiness.Blockers);
    }

    [Fact]
    public void Authorization_cutover_reports_each_actionable_blocker()
    {
        var readiness = RepositoryAuthorizationReadiness.Create(
            false, false, 2, 1, 3, 4, 5, DateTimeOffset.UtcNow);

        Assert.False(readiness.IsReady);
        Assert.Equal(7, readiness.Blockers.Count);
        Assert.Contains(readiness.Blockers, value => value.Contains("0127", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("2 active rooms", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("Browse", StringComparison.Ordinal));
        Assert.Contains(readiness.Blockers, value => value.Contains("5 legacy document grants", StringComparison.Ordinal));
    }
}
