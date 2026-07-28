namespace Contentverse.Modules.Licensing;

public interface ILicenseSeatRepository
{
    ValueTask<LicenseSeatPool?> FindActivePoolAsync(
        string tenantId,
        string poolCode,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<bool> HasActiveNamedAssignmentAsync(
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        CancellationToken cancellationToken = default);

    ValueTask<ConcurrentSeatAcquisition> TryAcquireConcurrentSeatAsync(
        LicenseSeatPool pool,
        Guid userId,
        string sessionId,
        string? nodeId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<DateTimeOffset?> HeartbeatConcurrentSeatAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<bool> ReleaseConcurrentSeatAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        DateTimeOffset at,
        string reason,
        CancellationToken cancellationToken = default);
}
