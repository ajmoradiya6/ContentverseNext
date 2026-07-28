namespace Contentverse.Modules.Licensing;

public sealed record SeatAccessRequest(
    string TenantId,
    string PoolCode,
    Guid UserId,
    string SessionId,
    string Operation,
    string? FeatureCode = null,
    string? PermissionCode = null,
    Guid? AccessProfileId = null,
    string? NodeId = null);
