namespace Contentverse.Modules.Capture;

public enum CaptureHealthAlertKind { Activated, Updated, Reminder, Resolved }

public sealed record CaptureHealthAlertEvent(
    string TenantId,
    CaptureHealthAlertKind Kind,
    long Generation,
    long CleanupFailureCount,
    long StaleProcessingCount,
    long OverdueOpenCount,
    long WatchErrorCount,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset OccurredAt,
    IReadOnlyList<string> Recipients);

public interface ICaptureHealthAlertRepository
{
    ValueTask<IReadOnlyList<CaptureHealthAlertEvent>> EvaluateAsync(
        DateTimeOffset evaluatedAt,
        TimeSpan reminderInterval,
        int limit,
        CancellationToken cancellationToken = default);
}
