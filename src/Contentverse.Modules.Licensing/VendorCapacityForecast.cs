namespace Contentverse.Modules.Licensing;

public enum VendorForecastConfidence { Low, Medium, High }
public enum VendorCapacityUrgency { Immediate, Within30Days, Within60Days, Within90Days, Monitor }
public enum VendorExpansionOpportunityType { SeatExpansion, GrowthReview, StorageGrowth, Underutilized, Monitor }

public sealed record VendorCapacityReason(string Code, string Message);

public sealed record VendorCapacityCustomerForecast(
    string TenantId,
    string DisplayName,
    string? PlanCode,
    string? PlanName,
    int PurchasedSeats,
    int AssignedSeats,
    decimal SeatUtilizationPercent,
    decimal NetSeatGrowth30Days,
    int? EstimatedSeatCapacityDays,
    long DocumentCount,
    long DocumentsAdded30Days,
    long StorageBytes,
    long StorageAdded30Days,
    int ProjectedAssignedSeats30Days,
    int ProjectedAssignedSeats60Days,
    int ProjectedAssignedSeats90Days,
    long ProjectedDocuments90Days,
    long ProjectedStorageBytes90Days,
    VendorExpansionOpportunityType OpportunityType,
    VendorCapacityUrgency Urgency,
    VendorForecastConfidence Confidence,
    int OpportunityScore,
    IReadOnlyList<VendorCapacityReason> Reasons);

public sealed record VendorCapacityTotals(
    int TotalCustomers,
    int ImmediateOpportunities,
    int OpportunitiesWithin90Days,
    int UnderutilizedCustomers,
    int PurchasedSeats,
    int AssignedSeats,
    long DocumentCount,
    long StorageBytes,
    int ProjectedAssignedSeats30Days,
    int ProjectedAssignedSeats60Days,
    int ProjectedAssignedSeats90Days,
    long ProjectedDocuments30Days,
    long ProjectedDocuments60Days,
    long ProjectedDocuments90Days,
    long ProjectedStorageBytes30Days,
    long ProjectedStorageBytes60Days,
    long ProjectedStorageBytes90Days);

public sealed record VendorCapacityPlan(string PlanCode, string DisplayName);

public sealed record VendorCapacityForecastPage(
    VendorCapacityTotals Totals,
    IReadOnlyList<VendorCapacityCustomerForecast> Customers,
    IReadOnlyList<VendorCapacityPlan> Plans,
    int Total,
    int Page,
    int PageSize,
    DateTimeOffset GeneratedAt);

public interface IVendorCapacityForecastRepository
{
    ValueTask<VendorCapacityForecastPage> SearchAsync(
        string? query,
        VendorExpansionOpportunityType? opportunity,
        VendorCapacityUrgency? urgency,
        VendorForecastConfidence? confidence,
        string? planCode,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
