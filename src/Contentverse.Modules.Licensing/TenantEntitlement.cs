namespace Contentverse.Modules.Licensing;

public sealed record TenantEntitlement(
    string TenantId,
    string FeatureCode,
    string Source,
    DateTimeOffset StartsAt,
    DateTimeOffset? ExpiresAt);
