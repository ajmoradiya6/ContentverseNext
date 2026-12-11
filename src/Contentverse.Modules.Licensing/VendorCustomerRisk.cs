namespace Contentverse.Modules.Licensing;

public enum VendorCustomerRiskLevel { Healthy, Attention, Critical }
public enum VendorCustomerRiskCategory { Subscription, Engagement, Adoption, Capacity, Operations }

public sealed record VendorCustomerRiskReason(
    string Code,
    VendorCustomerRiskCategory Category,
    int Points,
    string Message);

public sealed record VendorCustomerRiskSummary(
    string TenantId,
    string DisplayName,
    string? PlanCode,
    string? PlanName,
    string SubscriptionStatus,
    int RiskScore,
    VendorCustomerRiskLevel RiskLevel,
    IReadOnlyList<VendorCustomerRiskReason> Reasons,
    int PurchasedSeats,
    int AssignedSeats,
    int ActiveUsers30Days,
    int EntitledFeatures,
    int ActiveFeatures30Days,
    decimal AdoptionPercent,
    decimal ActivityTrendPercent,
    int OperationalIssueCount,
    int IncidentCount30Days,
    DateTimeOffset LastActivityAt,
    DateTimeOffset? CurrentPeriodEndsAt);

public sealed record VendorCustomerRiskTotals(
    int TotalCustomers,
    int HealthyCustomers,
    int AttentionCustomers,
    int CriticalCustomers,
    int InactiveCustomers,
    int LowAdoptionCustomers,
    int CapacityPressureCustomers,
    int TrialsExpiringCustomers,
    decimal AverageRiskScore);

public sealed record VendorCustomerRiskTrendPoint(
    DateOnly Day,
    int HealthyCustomers,
    int AttentionCustomers,
    int CriticalCustomers,
    decimal AverageRiskScore);

public sealed record VendorCustomerRiskPlan(string PlanCode, string DisplayName);

public sealed record VendorCustomerRiskPage(
    VendorCustomerRiskTotals Totals,
    IReadOnlyList<VendorCustomerRiskSummary> Items,
    IReadOnlyList<VendorCustomerRiskTrendPoint> Trend,
    IReadOnlyList<VendorCustomerRiskPlan> Plans,
    int Total,
    int Page,
    int PageSize,
    DateTimeOffset GeneratedAt);

public interface IVendorCustomerRiskRepository
{
    ValueTask<VendorCustomerRiskPage> SearchAsync(
        string? query,
        VendorCustomerRiskLevel? level,
        string? subscriptionStatus,
        string? planCode,
        VendorCustomerRiskCategory? category,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
