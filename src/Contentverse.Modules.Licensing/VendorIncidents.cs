namespace Contentverse.Modules.Licensing;

public enum VendorIncidentSeverity { Information, Warning, High, Critical }
public enum VendorIncidentStatus { Open, Resolved }
public enum VendorIncidentSourceType { Service, Dependency, Queue }
public enum VendorIncidentEventKind { Opened, SeverityChanged, RecoveryObserved, AutoResolved }
public enum VendorIncidentNotificationKind { Opened, SeverityChanged, Resolved }

public sealed record VendorAffectedCustomer(string TenantId, string DisplayName);

public sealed record VendorIncidentSummary(
    Guid IncidentId,
    VendorIncidentSourceType SourceType,
    string SourceKey,
    string DisplayName,
    string Title,
    string Detail,
    VendorIncidentSeverity Severity,
    VendorIncidentStatus Status,
    int AffectedCustomerCount,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastObservedAt,
    DateTimeOffset? ResolvedAt);

public sealed record VendorIncidentEvent(
    Guid EventId,
    VendorIncidentEventKind Kind,
    VendorIncidentSeverity Severity,
    string Detail,
    DateTimeOffset OccurredAt);

public sealed record VendorIncidentDetail(
    VendorIncidentSummary Incident,
    IReadOnlyList<VendorAffectedCustomer> AffectedCustomers,
    IReadOnlyList<VendorIncidentEvent> Timeline);

public sealed record VendorUptimePoint(
    DateOnly Day,
    decimal AvailabilityPercent,
    int HealthySamples,
    int TotalSamples,
    int IncidentCount);

public sealed record VendorIncidentPage(
    IReadOnlyList<VendorIncidentSummary> Items,
    int Page,
    int PageSize,
    int Total,
    int OpenCount,
    int CriticalCount,
    int HighCount,
    int ResolvedLast30Days,
    IReadOnlyList<VendorUptimePoint> Uptime);

public sealed record VendorMaintenanceWindow(
    Guid MaintenanceWindowId,
    string Name,
    string Reason,
    VendorIncidentSourceType? SourceType,
    string? SourceKey,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CancelledAt,
    string? CancelledBy);

public sealed record CreateVendorMaintenanceWindow(
    string Name,
    string Reason,
    VendorIncidentSourceType? SourceType,
    string? SourceKey,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt);

public sealed record VendorIncidentNotification(
    Guid IncidentId,
    VendorIncidentNotificationKind Kind,
    int Generation,
    VendorIncidentSeverity Severity,
    string Title,
    string Detail,
    DateTimeOffset OccurredAt);

public interface IVendorIncidentRepository
{
    ValueTask<IReadOnlyList<VendorIncidentNotification>> EvaluateAsync(
        VendorServiceHealthSnapshot snapshot,
        DateTimeOffset at,
        TimeSpan recoveryWindow,
        CancellationToken cancellationToken = default);

    ValueTask<VendorIncidentPage> SearchAsync(
        string? query,
        VendorIncidentStatus? status,
        VendorIncidentSeverity? severity,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorIncidentDetail?> FindAsync(
        Guid incidentId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<VendorMaintenanceWindow>> ListMaintenanceAsync(
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<VendorMaintenanceWindow> CreateMaintenanceAsync(
        CreateVendorMaintenanceWindow request,
        string createdBy,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<bool> CancelMaintenanceAsync(
        Guid maintenanceWindowId,
        string cancelledBy,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
