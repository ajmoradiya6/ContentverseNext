namespace Contentverse.Modules.Licensing;

public interface ILicenseSeatService
{
    ValueTask<SeatAccessDecision> AuthorizeOrAcquireAsync(
        SeatAccessRequest request,
        CancellationToken cancellationToken = default);

    ValueTask<DateTimeOffset?> HeartbeatAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        CancellationToken cancellationToken = default);

    ValueTask<bool> ReleaseAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        string reason,
        CancellationToken cancellationToken = default);
}
