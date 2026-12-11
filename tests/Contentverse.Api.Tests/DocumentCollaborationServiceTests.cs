using Contentverse.Modules.Repository;
using Contentverse.Platform.Time;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class DocumentCollaborationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Viewer_heartbeat_uses_configured_expiration()
    {
        var repository = new FakeRepository();
        var service = CreateService(repository);

        var accepted = await service.HeartbeatViewerAsync("tenant", Guid.NewGuid(), Guid.NewGuid(), "user", "User");

        Assert.True(accepted);
        Assert.Equal(Now, repository.At);
        Assert.Equal(Now.AddSeconds(90), repository.ExpiresAt);
    }

    [Fact]
    public async Task Edit_lease_uses_configured_expiration_and_workflow_context()
    {
        var repository = new FakeRepository();
        var service = CreateService(repository);
        var workflowInstanceId = Guid.NewGuid();
        var workflowWorkItemId = Guid.NewGuid();

        await service.AcquireEditLeaseAsync("tenant", Guid.NewGuid(), Guid.NewGuid(), "user", "User",
            Guid.NewGuid(), workflowInstanceId, workflowWorkItemId);

        Assert.Equal(Now.AddSeconds(120), repository.ExpiresAt);
        Assert.Equal(workflowInstanceId, repository.WorkflowInstanceId);
        Assert.Equal(workflowWorkItemId, repository.WorkflowWorkItemId);
    }

    [Theory]
    [InlineData("Closed", "Closed")]
    [InlineData("unexpected client value", "Released")]
    public async Task Lease_release_normalizes_reason(string supplied, string expected)
    {
        var repository = new FakeRepository();
        var service = CreateService(repository);

        await service.ReleaseEditLeaseAsync("tenant", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "user", supplied);

        Assert.Equal(expected, repository.ReleaseReason);
    }

    [Fact]
    public async Task Second_user_is_blocked_until_active_editor_is_released()
    {
        var repository = new FakeRepository();
        var service = CreateService(repository);
        var documentId = Guid.NewGuid();
        var baseVersionId = Guid.NewGuid();

        var first = await service.AcquireEditLeaseAsync("tenant", documentId, Guid.NewGuid(),
            "user-1", "User One", baseVersionId, null, null);
        var second = await service.AcquireEditLeaseAsync("tenant", documentId, Guid.NewGuid(),
            "user-2", "User Two", baseVersionId, null, null);

        Assert.Equal(EditLeaseAcquisitionOutcome.Acquired, first.Outcome);
        Assert.Equal(EditLeaseAcquisitionOutcome.HeldByAnotherSession, second.Outcome);
        Assert.Equal("user-1", second.Lease.HolderUserId);
    }

    [Fact]
    public async Task Administrative_release_allows_next_eligible_editor_to_acquire()
    {
        var repository = new FakeRepository();
        var service = CreateService(repository);
        var documentId = Guid.NewGuid();
        var baseVersionId = Guid.NewGuid();
        await service.AcquireEditLeaseAsync("tenant", documentId, Guid.NewGuid(),
            "user-1", "User One", baseVersionId, null, null);

        var displaced = await service.ForceReleaseActiveEditLeaseAsync(
            "tenant", documentId, "AdministratorTakeover");
        var next = await service.AcquireEditLeaseAsync("tenant", documentId, Guid.NewGuid(),
            "user-2", "User Two", baseVersionId, null, null);

        Assert.Equal("user-1", displaced?.HolderUserId);
        Assert.Equal("AdministratorTakeover", repository.ReleaseReason);
        Assert.Equal(EditLeaseAcquisitionOutcome.Acquired, next.Outcome);
        Assert.Equal("user-2", next.Lease.HolderUserId);
    }

    [Fact]
    public async Task Recovery_uses_server_clock_and_returns_cleanup_counts()
    {
        var repository = new FakeRepository { RecoveryResult = new(3, 1) };
        var service = CreateService(repository);

        var result = await service.RecoverStaleAsync("tenant", Guid.NewGuid());

        Assert.Equal(Now, repository.At);
        Assert.Equal(3, result.ExpiredViewerSessions);
        Assert.Equal(1, result.ExpiredEditLeases);
    }

    private static DocumentCollaborationService CreateService(FakeRepository repository) =>
        new(repository, new FakeClock(), new(TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(120)));

    private sealed class FakeClock : ISystemClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class FakeRepository : IDocumentCollaborationRepository
    {
        public DateTimeOffset At { get; private set; }
        public DateTimeOffset ExpiresAt { get; private set; }
        public Guid? WorkflowInstanceId { get; private set; }
        public Guid? WorkflowWorkItemId { get; private set; }
        public string? ReleaseReason { get; private set; }
        public DocumentEditLease? ActiveLease { get; private set; }
        public DocumentCollaborationRecoveryResult RecoveryResult { get; init; } = new(0, 0);

        public ValueTask<bool> UpsertViewerSessionAsync(string tenantId, Guid documentId, Guid sessionId,
            string userId, string displayName, DateTimeOffset at, DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default)
        {
            At = at;
            ExpiresAt = expiresAt;
            return ValueTask.FromResult(true);
        }

        public ValueTask<bool> ReleaseViewerSessionAsync(string tenantId, Guid documentId, Guid sessionId,
            string userId, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);

        public ValueTask<DocumentCollaborationStatus> GetStatusAsync(string tenantId, Guid documentId,
            DateTimeOffset at, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new DocumentCollaborationStatus([], null));

        public ValueTask<EditLeaseAcquisition> TryAcquireEditLeaseAsync(string tenantId, Guid documentId,
            Guid sessionId, string userId, string displayName, Guid baseDocumentVersionId,
            Guid? workflowInstanceId, Guid? workflowWorkItemId, DateTimeOffset at, DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default)
        {
            At = at;
            ExpiresAt = expiresAt;
            WorkflowInstanceId = workflowInstanceId;
            WorkflowWorkItemId = workflowWorkItemId;
            if (ActiveLease is not null)
            {
                var outcome = ActiveLease.SessionId == sessionId
                    && string.Equals(ActiveLease.HolderUserId, userId, StringComparison.Ordinal)
                    ? EditLeaseAcquisitionOutcome.Renewed
                    : EditLeaseAcquisitionOutcome.HeldByAnotherSession;
                return ValueTask.FromResult(new EditLeaseAcquisition(outcome, ActiveLease));
            }
            var lease = new DocumentEditLease(Guid.NewGuid(), documentId, sessionId, userId, displayName,
                baseDocumentVersionId, workflowInstanceId, workflowWorkItemId, at, at, expiresAt);
            ActiveLease = lease;
            return ValueTask.FromResult(new EditLeaseAcquisition(EditLeaseAcquisitionOutcome.Acquired, lease));
        }

        public ValueTask<DocumentEditLease?> HeartbeatEditLeaseAsync(string tenantId, Guid documentId,
            Guid leaseId, Guid sessionId, string userId, DateTimeOffset at, DateTimeOffset expiresAt,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<DocumentEditLease?>(null);

        public ValueTask<DocumentEditLease?> FindOwnedActiveEditLeaseAsync(string tenantId, Guid documentId,
            Guid leaseId, Guid sessionId, string userId, DateTimeOffset at,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<DocumentEditLease?>(null);

        public ValueTask<bool> ReleaseEditLeaseAsync(string tenantId, Guid documentId, Guid leaseId,
            Guid sessionId, string userId, string reason, DateTimeOffset at,
            CancellationToken cancellationToken = default)
        {
            ReleaseReason = reason;
            if (ActiveLease?.LeaseId == leaseId && ActiveLease.SessionId == sessionId
                && string.Equals(ActiveLease.HolderUserId, userId, StringComparison.Ordinal))
                ActiveLease = null;
            return ValueTask.FromResult(true);
        }

        public ValueTask<DocumentEditLease?> ForceReleaseActiveEditLeaseAsync(
            string tenantId, Guid documentId, string reason, DateTimeOffset at,
            CancellationToken cancellationToken = default)
        {
            At = at;
            ReleaseReason = reason;
            var released = ActiveLease;
            ActiveLease = null;
            return ValueTask.FromResult(released);
        }

        public ValueTask<DocumentCollaborationRecoveryResult> RecoverStaleAsync(
            string tenantId, Guid documentId, DateTimeOffset at,
            CancellationToken cancellationToken = default)
        {
            At = at;
            return ValueTask.FromResult(RecoveryResult);
        }
    }
}
