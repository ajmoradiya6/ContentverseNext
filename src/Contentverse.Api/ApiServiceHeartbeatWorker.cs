using System.Reflection;
using Contentverse.Contracts.Services;

namespace Contentverse.Api;

internal sealed class ApiServiceHeartbeatWorker(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    ILogger<ApiServiceHeartbeatWorker> logger) : BackgroundService
{
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;
    private readonly string instanceId = $"{Environment.MachineName}:{Environment.ProcessId}";
    private readonly string version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await WriteAsync("Healthy", stoppingToken);
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await WriteAsync("Stopped", cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    private async Task WriteAsync(string status, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IServiceHeartbeatWriter>().WriteAsync(new(
                "api", instanceId, "Contentverse API", "Core", version,
                environment.EnvironmentName, Environment.MachineName, status,
                startedAt, DateTimeOffset.UtcNow), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { logger.LogWarning("API service heartbeat failed with {ErrorType}; it will retry.", exception.GetType().Name); }
    }
}
