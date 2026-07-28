namespace Contentverse.Modules.Licensing;

public sealed record LicenseImportResult(
    string LicenseId,
    string TenantId,
    int ImportedFeatureCount,
    int ImportedLimitCount,
    int ImportedPlanCount,
    int ImportedSeatPoolCount,
    LicenseTrustLevel TrustLevel,
    DateTimeOffset ImportedAt);
