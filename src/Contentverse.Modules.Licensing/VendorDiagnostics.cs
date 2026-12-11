namespace Contentverse.Modules.Licensing;

public enum VendorDiagnosticLevel { Information, Warning, Error, Critical }

public sealed record VendorDiagnosticQuery(
    string? Search, string? Service, string? Instance, string? Environment,
    VendorDiagnosticLevel? MinimumLevel, string? TenantId, string? TraceId,
    DateTimeOffset From, DateTimeOffset To, int Limit);

public sealed record VendorDiagnosticEntry(
    DateTimeOffset Timestamp, VendorDiagnosticLevel Level, string Service, string? Instance,
    string? Environment, string Message, string Category, string? TenantId,
    string? TraceId, string? CorrelationId);

public sealed record VendorDiagnosticGroup(
    string Fingerprint, string Title, string Category, VendorDiagnosticLevel HighestLevel,
    string Service, int Occurrences, int AffectedCustomerCount, DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt, bool StillOccurring, string SuggestedInvestigation,
    string? LatestTraceId, string? LatestCorrelationId);

public sealed record VendorDiagnosticTrace(
    string TraceId, string? CorrelationId, VendorDiagnosticLevel HighestLevel,
    DateTimeOffset StartedAt, DateTimeOffset EndedAt, long DurationMilliseconds,
    IReadOnlyList<string> Services, int EventCount, bool Failed,
    IReadOnlyList<VendorDiagnosticEntry> Timeline);

public sealed record VendorDiagnosticsSnapshot(
    bool Configured, string Backend, string? UnavailableReason,
    IReadOnlyList<VendorDiagnosticGroup> Groups, IReadOnlyList<VendorDiagnosticEntry> Entries,
    IReadOnlyList<VendorDiagnosticTrace> Traces, IReadOnlyList<string> Services, int WarningCount, int ErrorCount,
    DateTimeOffset From, DateTimeOffset To, DateTimeOffset GeneratedAt);

public sealed record VendorIncidentDiagnosticsContext(
    Guid IncidentId, string SourceType, string SourceKey, DateTimeOffset From,
    DateTimeOffset To, VendorDiagnosticsSnapshot Diagnostics);

public interface IVendorDiagnosticsService
{
    ValueTask<VendorDiagnosticsSnapshot> QueryAsync(VendorDiagnosticQuery query, CancellationToken cancellationToken = default);
    ValueTask<VendorIncidentDiagnosticsContext> QueryIncidentAsync(
        VendorIncidentDetail incident, CancellationToken cancellationToken = default);
}
