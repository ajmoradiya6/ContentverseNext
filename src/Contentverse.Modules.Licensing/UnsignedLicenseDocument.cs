using Contentverse.Platform.Deployment;

namespace Contentverse.Modules.Licensing;

public sealed record UnsignedLicenseDocument(
    int LicenseVersion,
    string LicenseId,
    string TenantId,
    string CustomerName,
    DeploymentMode DeploymentMode,
    DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, long> Limits,
    string? Signature,
    IReadOnlyList<UnsignedLicensePlan>? Plans = null,
    IReadOnlyList<UnsignedLicenseSeatPool>? SeatPools = null);

public sealed record UnsignedLicensePlan(
    string PlanCode,
    string DisplayName,
    string? Description,
    IReadOnlyList<string> Features);

public sealed record UnsignedLicenseSeatPool(
    string PoolCode,
    string DisplayName,
    string PlanCode,
    LicenseSeatType SeatType,
    int Capacity,
    int LeaseDurationSeconds = 300);
