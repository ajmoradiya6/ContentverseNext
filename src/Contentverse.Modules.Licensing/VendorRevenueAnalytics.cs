namespace Contentverse.Modules.Licensing;

public enum VendorRevenueCustomerState { Active, Trialing, PastDue, Cancelling, Suspended, Cancelled, Unpriced }

public sealed record VendorRevenueCurrencySummary(
    string Currency,
    int CustomerCount,
    long ProjectedMrrMinor,
    long ProjectedArrMinor);

public sealed record VendorRevenueTotals(
    string Currency,
    long ProjectedMrrMinor,
    long ProjectedArrMinor,
    long RevenueAtRiskMrrMinor,
    int ActiveSubscriptions,
    int TrialingSubscriptions,
    int PastDueSubscriptions,
    int CancellingSubscriptions,
    int UnpricedSubscriptions,
    int PurchasedSeats);

public sealed record VendorRevenuePlanSummary(
    string PlanCode,
    string DisplayName,
    int CustomerCount,
    int PurchasedSeats,
    long ProjectedMrrMinor,
    decimal RevenueSharePercent);

public sealed record VendorRevenueTrendPoint(
    DateOnly Day,
    long ProjectedMrrMinor,
    long RevenueAtRiskMrrMinor,
    int ActiveSubscriptions,
    int TrialingSubscriptions);

public sealed record VendorRevenueCustomer(
    string TenantId,
    string DisplayName,
    string PlanCode,
    string PlanName,
    string SubscriptionStatus,
    VendorRevenueCustomerState State,
    int PurchasedSeats,
    int AssignedSeats,
    string? Currency,
    long? UnitAmountMinor,
    string? BillingInterval,
    long? ProjectedMrrMinor,
    DateTimeOffset CurrentPeriodStartsAt,
    DateTimeOffset? CurrentPeriodEndsAt,
    bool CancelAtPeriodEnd,
    string? ExternalCustomerId,
    string? ExternalSubscriptionId);

public sealed record VendorRevenuePage(
    VendorRevenueTotals Totals,
    IReadOnlyList<VendorRevenueCurrencySummary> Currencies,
    IReadOnlyList<VendorRevenuePlanSummary> Plans,
    IReadOnlyList<VendorRevenueTrendPoint> Trend,
    IReadOnlyList<VendorRevenueCustomer> Customers,
    int Total,
    int Page,
    int PageSize,
    DateTimeOffset GeneratedAt);

public interface IVendorRevenueAnalyticsRepository
{
    ValueTask<VendorRevenuePage> SearchAsync(
        string? currency,
        string? query,
        VendorRevenueCustomerState? state,
        string? planCode,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
