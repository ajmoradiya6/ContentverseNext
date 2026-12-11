namespace Contentverse.Contracts.Services;

public sealed record ServiceHeartbeat(
    string ServiceKey,
    string InstanceId,
    string DisplayName,
    string Category,
    string Version,
    string Environment,
    string MachineName,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset At);

public interface IServiceHeartbeatWriter
{
    ValueTask WriteAsync(
        ServiceHeartbeat heartbeat,
        CancellationToken cancellationToken = default);
}
