using Contentverse.Modules.Licensing;
using Xunit;

namespace Contentverse.Modules.Licensing.Tests;

public sealed class SaasMembershipRulesTests
{
    [Theory]
    [InlineData(SaasContentRole.Member, SaasMembershipStatus.Active, true)]
    [InlineData(SaasContentRole.Viewer, SaasMembershipStatus.Active, true)]
    [InlineData(SaasContentRole.Member, SaasMembershipStatus.Suspended, true)]
    [InlineData(SaasContentRole.Viewer, SaasMembershipStatus.Removed, false)]
    public void Content_access_consumes_one_seat_until_membership_is_removed(
        SaasContentRole contentRole,
        SaasMembershipStatus status,
        bool expected)
    {
        Assert.Equal(expected, SaasMembershipRules.ConsumesSeat(contentRole, status));
    }

    [Theory]
    [InlineData(SaasMembershipStatus.Active)]
    [InlineData(SaasMembershipStatus.Suspended)]
    public void Administrator_without_content_access_does_not_consume_a_seat(
        SaasMembershipStatus status)
    {
        Assert.False(SaasMembershipRules.ConsumesSeat(null, status));
        SaasMembershipRules.ValidateAccess(null, true, SaasRoomAccessScope.None, new HashSet<Guid>());
    }

    [Fact]
    public void User_without_content_or_administrator_access_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            SaasMembershipRules.ValidateAccess(null, false, SaasRoomAccessScope.None, new HashSet<Guid>()));
    }

    [Fact]
    public void Content_access_requires_a_room_scope()
    {
        Assert.Throws<ArgumentException>(() =>
            SaasMembershipRules.ValidateAccess(
                SaasContentRole.Member, false, SaasRoomAccessScope.None, new HashSet<Guid>()));
    }

    [Fact]
    public void Selected_room_access_requires_at_least_one_room()
    {
        Assert.Throws<ArgumentException>(() =>
            SaasMembershipRules.ValidateAccess(
                SaasContentRole.Viewer, false, SaasRoomAccessScope.Selected, new HashSet<Guid>()));
    }

    [Fact]
    public void All_current_and_future_rooms_is_valid_without_explicit_room_ids()
    {
        SaasMembershipRules.ValidateAccess(
            SaasContentRole.Member, false, SaasRoomAccessScope.AllCurrentAndFuture, new HashSet<Guid>());
    }
}
