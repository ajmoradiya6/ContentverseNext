namespace Contentverse.Modules.Licensing;

public sealed record SeatAccessDecision(
    Guid DecisionId,
    bool Allowed,
    string ReasonCode,
    Guid? SeatPoolId,
    Guid? LeaseId,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset DecidedAt)
{
    public static SeatAccessDecision Allow(
        string reasonCode,
        Guid seatPoolId,
        DateTimeOffset decidedAt,
        Guid? leaseId = null,
        DateTimeOffset? leaseExpiresAt = null) =>
        new(Guid.NewGuid(), true, reasonCode, seatPoolId, leaseId, leaseExpiresAt, decidedAt);

    public static SeatAccessDecision Deny(
        string reasonCode,
        DateTimeOffset decidedAt,
        Guid? seatPoolId = null) =>
        new(Guid.NewGuid(), false, reasonCode, seatPoolId, null, null, decidedAt);
}
