namespace Contentverse.Modules.Licensing;

public sealed record LicenseSeatPool(
    Guid SeatPoolId,
    string TenantId,
    string PoolCode,
    string PlanCode,
    LicenseSeatType SeatType,
    int Capacity,
    TimeSpan LeaseDuration,
    string Source,
    DateTimeOffset StartsAt,
    DateTimeOffset? ExpiresAt);
