using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;
using Xunit;

namespace Contentverse.Modules.Licensing.Tests;

public sealed class LicenseSeatServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid UserId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid PoolId = Guid.Parse("20000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task Named_pool_allows_only_an_assigned_user_and_records_the_decision()
    {
        var repository = new FakeSeatRepository
        {
            Pool = Pool(LicenseSeatType.Named),
            HasNamedAssignment = true
        };
        var recorder = new FakeDecisionRepository();
        var service = CreateService(repository, recorder);

        var decision = await service.AuthorizeOrAcquireAsync(Request());

        Assert.True(decision.Allowed);
        Assert.Equal("NamedSeatAssigned", decision.ReasonCode);
        Assert.Equal(PoolId, decision.SeatPoolId);
        Assert.Null(decision.LeaseId);
        Assert.Same(decision, recorder.SavedDecision);
    }

    [Fact]
    public async Task Named_pool_denies_a_user_without_an_assignment()
    {
        var repository = new FakeSeatRepository
        {
            Pool = Pool(LicenseSeatType.Named),
            HasNamedAssignment = false
        };
        var recorder = new FakeDecisionRepository();
        var service = CreateService(repository, recorder);

        var decision = await service.AuthorizeOrAcquireAsync(Request());

        Assert.False(decision.Allowed);
        Assert.Equal("NamedSeatNotAssigned", decision.ReasonCode);
        Assert.Equal(PoolId, decision.SeatPoolId);
        Assert.Same(decision, recorder.SavedDecision);
    }

    [Fact]
    public async Task Missing_or_inactive_pool_fails_closed()
    {
        var repository = new FakeSeatRepository();
        var recorder = new FakeDecisionRepository();
        var service = CreateService(repository, recorder);

        var decision = await service.AuthorizeOrAcquireAsync(Request());

        Assert.False(decision.Allowed);
        Assert.Equal("SeatPoolUnavailable", decision.ReasonCode);
        Assert.Null(decision.SeatPoolId);
        Assert.Same(decision, recorder.SavedDecision);
    }

    [Fact]
    public async Task Concurrent_pool_returns_the_repository_lease()
    {
        var leaseId = Guid.Parse("30000000-0000-0000-0000-000000000001");
        var expiresAt = Now.AddMinutes(5);
        var repository = new FakeSeatRepository
        {
            Pool = Pool(LicenseSeatType.Concurrent),
            Acquisition = new ConcurrentSeatAcquisition(
                true,
                "ConcurrentSeatAcquired",
                leaseId,
                expiresAt)
        };
        var recorder = new FakeDecisionRepository();
        var service = CreateService(repository, recorder);

        var decision = await service.AuthorizeOrAcquireAsync(Request());

        Assert.True(decision.Allowed);
        Assert.Equal(leaseId, decision.LeaseId);
        Assert.Equal(expiresAt, decision.LeaseExpiresAt);
        Assert.Equal("ConcurrentSeatAcquired", decision.ReasonCode);
        Assert.Same(decision, recorder.SavedDecision);
    }

    [Fact]
    public async Task Concurrent_capacity_denial_is_audited()
    {
        var repository = new FakeSeatRepository
        {
            Pool = Pool(LicenseSeatType.Concurrent),
            Acquisition = new ConcurrentSeatAcquisition(
                false,
                "ConcurrentSeatLimitReached",
                null,
                null)
        };
        var recorder = new FakeDecisionRepository();
        var service = CreateService(repository, recorder);

        var decision = await service.AuthorizeOrAcquireAsync(Request());

        Assert.False(decision.Allowed);
        Assert.Equal("ConcurrentSeatLimitReached", decision.ReasonCode);
        Assert.Same(decision, recorder.SavedDecision);
    }

    [Fact]
    public async Task Concurrent_lease_is_released_when_the_required_audit_write_fails()
    {
        var leaseId = Guid.NewGuid();
        var repository = new FakeSeatRepository
        {
            Pool = Pool(LicenseSeatType.Concurrent),
            Acquisition = new ConcurrentSeatAcquisition(
                true,
                "ConcurrentSeatAcquired",
                leaseId,
                Now.AddMinutes(5))
        };
        var service = CreateService(repository, new FakeDecisionRepository { Failure = new InvalidOperationException("audit unavailable") });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.AuthorizeOrAcquireAsync(Request()));

        Assert.True(repository.Released);
        Assert.Equal("AuthorizationAuditFailed", repository.ReleaseReason);
    }

    [Fact]
    public async Task Heartbeat_uses_the_current_clock_and_returns_the_new_expiry()
    {
        var leaseId = Guid.NewGuid();
        var expectedExpiry = Now.AddMinutes(5);
        var repository = new FakeSeatRepository { HeartbeatExpiry = expectedExpiry };
        var service = CreateService(repository, new FakeDecisionRepository());

        var expiry = await service.HeartbeatAsync("tenant-a", leaseId, UserId, "session-a");

        Assert.Equal(expectedExpiry, expiry);
        Assert.Equal(Now, repository.LastOperationAt);
    }

    [Fact]
    public async Task Release_requires_a_reason()
    {
        var service = CreateService(new FakeSeatRepository(), new FakeDecisionRepository());

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await service.ReleaseAsync("tenant-a", Guid.NewGuid(), UserId, "session-a", " "));
    }

    private static LicenseSeatService CreateService(
        FakeSeatRepository repository,
        FakeDecisionRepository recorder) =>
        new(repository, recorder, new FixedClock(Now));

    private static SeatAccessRequest Request() =>
        new(
            "tenant-a",
            "enterprise-concurrent",
            UserId,
            "session-a",
            "documents.view",
            "repository.documents",
            "documents.view");

    private static LicenseSeatPool Pool(LicenseSeatType type) =>
        new(
            PoolId,
            "tenant-a",
            "enterprise-concurrent",
            "enterprise",
            type,
            5,
            TimeSpan.FromMinutes(5),
            "SignedLicense",
            Now.AddDays(-1),
            Now.AddDays(30));

    private sealed class FixedClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeDecisionRepository : ILicenseAuthorizationDecisionRepository
    {
        public SeatAccessDecision? SavedDecision { get; private set; }
        public Exception? Failure { get; init; }

        public ValueTask SaveAsync(
            SeatAccessRequest request,
            SeatAccessDecision decision,
            CancellationToken cancellationToken = default)
        {
            if (Failure is not null) throw Failure;
            SavedDecision = decision;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeSeatRepository : ILicenseSeatRepository
    {
        public LicenseSeatPool? Pool { get; init; }
        public bool HasNamedAssignment { get; init; }
        public ConcurrentSeatAcquisition Acquisition { get; init; } =
            new(false, "ConcurrentSeatLimitReached", null, null);
        public DateTimeOffset? HeartbeatExpiry { get; init; }
        public DateTimeOffset? LastOperationAt { get; private set; }
        public bool Released { get; private set; }
        public string? ReleaseReason { get; private set; }

        public ValueTask<LicenseSeatPool?> FindActivePoolAsync(
            string tenantId,
            string poolCode,
            DateTimeOffset at,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Pool);

        public ValueTask<bool> HasActiveNamedAssignmentAsync(
            string tenantId,
            Guid seatPoolId,
            Guid userId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(HasNamedAssignment);

        public ValueTask<ConcurrentSeatAcquisition> TryAcquireConcurrentSeatAsync(
            LicenseSeatPool pool,
            Guid userId,
            string sessionId,
            string? nodeId,
            DateTimeOffset at,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Acquisition);

        public ValueTask<DateTimeOffset?> HeartbeatConcurrentSeatAsync(
            string tenantId,
            Guid leaseId,
            Guid userId,
            string sessionId,
            DateTimeOffset at,
            CancellationToken cancellationToken = default)
        {
            LastOperationAt = at;
            return ValueTask.FromResult(HeartbeatExpiry);
        }

        public ValueTask<bool> ReleaseConcurrentSeatAsync(
            string tenantId,
            Guid leaseId,
            Guid userId,
            string sessionId,
            DateTimeOffset at,
            string reason,
            CancellationToken cancellationToken = default)
        {
            LastOperationAt = at;
            Released = true;
            ReleaseReason = reason;
            return ValueTask.FromResult(true);
        }
    }
}
