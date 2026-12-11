namespace Contentverse.Modules.Licensing;

public enum VendorServiceStatus
{
    Healthy,
    Degraded,
    Down,
    Unknown,
    Stopped
}

public sealed record VendorServiceDefinition(
    string ServiceKey,
    string DisplayName,
    string Category);

public sealed record VendorServiceHealth(
    string ServiceKey,
    string DisplayName,
    string Category,
    VendorServiceStatus Status,
    int ActiveInstances,
    int KnownInstances,
    IReadOnlyList<string> Versions,
    DateTimeOffset? LastHeartbeatAt,
    DateTimeOffset? OldestActiveStartedAt,
    string Detail);

public sealed record VendorQueueHealth(
    string QueueKey,
    string DisplayName,
    VendorServiceStatus Status,
    long PendingCount,
    long ProcessingCount,
    long FailedCount,
    DateTimeOffset? OldestPendingAt);

public sealed record VendorDependencyHealth(
    string DependencyKey,
    string DisplayName,
    VendorServiceStatus Status,
    long? ResponseMilliseconds,
    string Detail,
    DateTimeOffset CheckedAt);

public sealed record VendorServiceHealthSnapshot(
    VendorServiceStatus OverallStatus,
    int HealthyServices,
    int DegradedServices,
    int DownServices,
    int UnknownServices,
    IReadOnlyList<VendorServiceHealth> Services,
    IReadOnlyList<VendorQueueHealth> Queues,
    IReadOnlyList<VendorDependencyHealth> Dependencies,
    DateTimeOffset GeneratedAt);

public interface IVendorServiceHealthRepository
{
    ValueTask<(IReadOnlyList<VendorServiceHealth> Services, IReadOnlyList<VendorQueueHealth> Queues, long DatabaseResponseMilliseconds)> GetAsync(
        IReadOnlyList<VendorServiceDefinition> expectedServices,
        DateTimeOffset at,
        TimeSpan heartbeatTolerance,
        CancellationToken cancellationToken = default);
}
