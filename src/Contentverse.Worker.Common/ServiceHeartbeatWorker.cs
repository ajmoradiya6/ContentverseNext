using System.Reflection;
using Contentverse.Contracts.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Contentverse.Worker.Common;

public sealed record ServiceHeartbeatOptions(
    string ServiceKey,
    string DisplayName,
    string Category,
    string InstanceId,
    string Version,
    string Environment,
    string MachineName,
    DateTimeOffset StartedAt,
    TimeSpan Interval);

public sealed class ServiceHeartbeatWorker(
    ServiceHeartbeatOptions options,
    IServiceScopeFactory scopeFactory,
    ILogger<ServiceHeartbeatWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await WriteAsync("Healthy", stoppingToken);
            try { await Task.Delay(options.Interval, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try { await WriteAsync("Stopped", cancellationToken); }
        catch (Exception exception) { logger.LogWarning("Could not record the stopped heartbeat for {ServiceKey}; {ErrorType}.", options.ServiceKey, exception.GetType().Name); }
        await base.StopAsync(cancellationToken);
    }

    private async Task WriteAsync(string status, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var writer = scope.ServiceProvider.GetRequiredService<IServiceHeartbeatWriter>();
            await writer.WriteAsync(new(
                options.ServiceKey, options.InstanceId, options.DisplayName, options.Category,
                options.Version, options.Environment, options.MachineName, status,
                options.StartedAt, DateTimeOffset.UtcNow), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("Service heartbeat failed for {ServiceKey} with {ErrorType}; it will retry.",
                options.ServiceKey, exception.GetType().Name);
        }
    }
}

public static class ServiceHeartbeatRegistration
{
    public static IServiceCollection AddContentverseServiceHeartbeat(
        this IServiceCollection services,
        IHostEnvironment environment,
        string serviceKey,
        string displayName,
        string category)
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
        services.AddSingleton(new ServiceHeartbeatOptions(
            serviceKey, displayName, category,
            $"{Environment.MachineName}:{Environment.ProcessId}", version,
            environment.EnvironmentName, Environment.MachineName, DateTimeOffset.UtcNow,
            TimeSpan.FromSeconds(15)));
        services.AddHostedService<ServiceHeartbeatWorker>();
        return services;
    }
}
