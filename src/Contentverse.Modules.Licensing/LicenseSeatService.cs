using Contentverse.Platform.Time;

namespace Contentverse.Modules.Licensing;

public sealed class LicenseSeatService(
    ILicenseSeatRepository seats,
    ILicenseAuthorizationDecisionRepository decisions,
    ISystemClock clock) : ILicenseSeatService
{
    public async ValueTask<SeatAccessDecision> AuthorizeOrAcquireAsync(
        SeatAccessRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        var now = clock.UtcNow;
        var pool = await seats.FindActivePoolAsync(
            request.TenantId,
            request.PoolCode,
            now,
            cancellationToken);

        SeatAccessDecision decision;
        if (pool is null)
        {
            decision = SeatAccessDecision.Deny("SeatPoolUnavailable", now);
        }
        else if (pool.SeatType == LicenseSeatType.Named)
        {
            var assigned = await seats.HasActiveNamedAssignmentAsync(
                request.TenantId,
                pool.SeatPoolId,
                request.UserId,
                cancellationToken);
            decision = assigned
                ? SeatAccessDecision.Allow("NamedSeatAssigned", pool.SeatPoolId, now)
                : SeatAccessDecision.Deny("NamedSeatNotAssigned", now, pool.SeatPoolId);
        }
        else
        {
            var acquisition = await seats.TryAcquireConcurrentSeatAsync(
                pool,
                request.UserId,
                request.SessionId,
                request.NodeId,
                now,
                cancellationToken);
            decision = acquisition.Acquired
                ? SeatAccessDecision.Allow(
                    acquisition.ReasonCode,
                    pool.SeatPoolId,
                    now,
                    acquisition.LeaseId,
                    acquisition.ExpiresAt)
                : SeatAccessDecision.Deny(acquisition.ReasonCode, now, pool.SeatPoolId);
        }

        try
        {
            await decisions.SaveAsync(request, decision, cancellationToken);
        }
        catch when (decision.LeaseId is not null)
        {
            await seats.ReleaseConcurrentSeatAsync(
                request.TenantId,
                decision.LeaseId.Value,
                request.UserId,
                request.SessionId,
                now,
                "AuthorizationAuditFailed",
                CancellationToken.None);
            throw;
        }

        return decision;
    }

    public ValueTask<DateTimeOffset?> HeartbeatAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ValidateLeaseArguments(tenantId, leaseId, userId, sessionId);
        return seats.HeartbeatConcurrentSeatAsync(
            tenantId,
            leaseId,
            userId,
            sessionId,
            clock.UtcNow,
            cancellationToken);
    }

    public ValueTask<bool> ReleaseAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ValidateLeaseArguments(tenantId, leaseId, userId, sessionId);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Release reason is required.", nameof(reason));
        }

        return seats.ReleaseConcurrentSeatAsync(
            tenantId,
            leaseId,
            userId,
            sessionId,
            clock.UtcNow,
            reason.Trim(),
            cancellationToken);
    }

    private static void Validate(SeatAccessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.TenantId)) throw new ArgumentException("Tenant is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.PoolCode)) throw new ArgumentException("Seat pool is required.", nameof(request));
        if (request.UserId == Guid.Empty) throw new ArgumentException("Canonical user is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.SessionId)) throw new ArgumentException("Session is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Operation)) throw new ArgumentException("Operation is required.", nameof(request));
    }

    private static void ValidateLeaseArguments(string tenantId, Guid leaseId, Guid userId, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant is required.", nameof(tenantId));
        if (leaseId == Guid.Empty) throw new ArgumentException("Lease is required.", nameof(leaseId));
        if (userId == Guid.Empty) throw new ArgumentException("Canonical user is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException("Session is required.", nameof(sessionId));
    }
}
