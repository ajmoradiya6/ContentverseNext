namespace Contentverse.Modules.Licensing;

public enum VendorFeatureCustomerUsageStatus { Active, Unused, Declining }

public sealed record VendorFeatureUsageSummary(
    string FeatureCode,
    string DisplayName,
    string? Description,
    int EntitledCustomers,
    int ActiveCustomers30Days,
    int ActiveCustomersPrevious30Days,
    long ActivityCount30Days,
    long ActivityCountPrevious30Days,
    decimal AdoptionPercent,
    decimal TrendPercent,
    DateTimeOffset? LastUsedAt);

public sealed record VendorFeatureUsageTotals(
    int TotalFeatures,
    int EntitledFeatureAssignments,
    int ActiveFeatureAssignments30Days,
    int UnusedFeatureAssignments30Days,
    decimal OverallAdoptionPercent,
    int ActiveCustomers30Days);

public sealed record VendorFeatureUsageTrendPoint(
    DateOnly Day,
    long ActivityCount,
    int ActiveCustomers);

public sealed record VendorFeatureUsageDashboard(
    VendorFeatureUsageTotals Totals,
    IReadOnlyList<VendorFeatureUsageSummary> Features,
    IReadOnlyList<VendorFeatureUsageTrendPoint> Trend,
    DateTimeOffset GeneratedAt);

public sealed record VendorFeatureCustomerUsage(
    string TenantId,
    string DisplayName,
    string? PlanCode,
    string? PlanName,
    int PurchasedSeats,
    int AssignedSeats,
    int ActiveUsers30Days,
    long ActivityCount30Days,
    long ActivityCountPrevious30Days,
    decimal TrendPercent,
    DateTimeOffset? LastUsedAt,
    VendorFeatureCustomerUsageStatus UsageStatus);

public sealed record VendorFeatureCustomerPage(
    VendorFeatureUsageSummary Feature,
    IReadOnlyList<VendorFeatureCustomerUsage> Customers,
    int Total,
    int Page,
    int PageSize);

public interface IVendorFeatureUsageRepository
{
    ValueTask<VendorFeatureUsageDashboard> GetDashboardAsync(
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorFeatureCustomerPage?> GetFeatureAsync(
        string featureCode,
        string? query,
        VendorFeatureCustomerUsageStatus? status,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
