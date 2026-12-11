namespace Contentverse.Modules.Licensing;

public enum VendorCustomerHealth
{
    Healthy,
    Attention,
    Critical
}

public sealed record VendorCustomerSummary(
    string TenantId,
    string DisplayName,
    string TenantStatus,
    string? PlanCode,
    string? PlanName,
    string SubscriptionStatus,
    int PurchasedSeats,
    int AssignedSeats,
    int PendingSeats,
    int ActiveUsers30Days,
    int RoomCount,
    long DocumentCount,
    long StorageBytes,
    int OperationalIssueCount,
    VendorCustomerHealth Health,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt);

public sealed record VendorDashboardTotals(
    int TotalCustomers,
    int ActiveCustomers,
    int TrialingCustomers,
    int PastDueCustomers,
    int CriticalCustomers,
    int CustomersRequiringAttention,
    int PurchasedSeats,
    int AssignedSeats,
    int ActiveUsers30Days,
    long DocumentCount,
    long StorageBytes,
    int OperationalIssueCount);

public sealed record VendorDashboard(
    VendorDashboardTotals Totals,
    IReadOnlyList<VendorCustomerSummary> RequiringAttention,
    IReadOnlyList<VendorCustomerSummary> RecentlyActive,
    DateTimeOffset GeneratedAt);

public sealed record VendorCustomerPage(
    IReadOnlyList<VendorCustomerSummary> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record VendorFeatureSummary(
    string FeatureCode,
    string DisplayName,
    bool Entitled,
    long ActivityCount30Days,
    long ActivityCountPrevious30Days,
    decimal TrendPercent,
    DateTimeOffset? LastUsedAt);

public sealed record VendorCustomerAdoptionSummary(
    int EntitledFeatures,
    int ActiveFeatures30Days,
    int UnusedFeatures30Days,
    decimal AdoptionPercent,
    long ActivityCount30Days,
    long ActivityCountPrevious30Days,
    decimal TrendPercent);

public sealed record VendorOperationalBreakdown(
    int FailedDocumentJobs,
    int FailedWorkflows,
    int CaptureExceptions,
    int IntegrationExceptions,
    DateTimeOffset? OldestOutstandingAt);

public sealed record VendorCustomerDetail(
    VendorCustomerSummary Customer,
    IReadOnlyList<VendorFeatureSummary> Features,
    VendorCustomerAdoptionSummary Adoption,
    VendorOperationalBreakdown Operations,
    DateTimeOffset? CurrentPeriodStartsAt,
    DateTimeOffset? CurrentPeriodEndsAt,
    string? ExternalCustomerId,
    string? ExternalSubscriptionId,
    bool CancelAtPeriodEnd);

public sealed record VendorPlatformHealth(
    int HealthyCustomers,
    int AttentionCustomers,
    int CriticalCustomers,
    int FailedDocumentJobs,
    int FailedWorkflows,
    int CaptureExceptions,
    int IntegrationExceptions,
    DateTimeOffset? OldestOutstandingAt,
    IReadOnlyList<VendorCustomerSummary> AffectedCustomers,
    DateTimeOffset GeneratedAt);

public interface IVendorAdministrationRepository
{
    ValueTask<VendorDashboard> GetDashboardAsync(DateTimeOffset at, CancellationToken cancellationToken = default);

    ValueTask<VendorCustomerPage> SearchCustomersAsync(
        string? query,
        string? subscriptionStatus,
        VendorCustomerHealth? health,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorCustomerDetail?> FindCustomerAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorPlatformHealth> GetPlatformHealthAsync(
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask RecordAccessAsync(
        string vendorSubject,
        string vendorDisplayName,
        string action,
        string? tenantId,
        string? correlationId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
