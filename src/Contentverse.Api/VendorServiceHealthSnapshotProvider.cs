using System.Diagnostics;
using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

public interface IVendorServiceHealthSnapshotProvider
{
    ValueTask<VendorServiceHealthSnapshot> GetAsync(CancellationToken cancellationToken = default);
}

public sealed class VendorServiceHealthSnapshotProvider(
    IVendorServiceHealthRepository health,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    IHostEnvironment environment,
    ISystemClock clock) : IVendorServiceHealthSnapshotProvider
{
    private static readonly VendorServiceDefinition[] ExpectedServices =
    [
        new("api", "Contentverse API", "Core"),
        new("worker-document", "Document Worker", "Processing"),
        new("worker-pdf", "PDF Worker", "Processing"),
        new("worker-office", "Office Worker", "Processing"),
        new("worker-text-extraction", "Text Extraction Worker", "Processing"),
        new("worker-batch-scanning", "Batch Scanning Worker", "Capture"),
        new("worker-workflow", "Workflow Worker", "Business"),
        new("worker-integration", "Integration Worker", "Business"),
        new("worker-notification", "Notification Worker", "Business")
    ];

    public async ValueTask<VendorServiceHealthSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        var at = clock.UtcNow;
        var database = await health.GetAsync(ExpectedServices, at, TimeSpan.FromSeconds(45), cancellationToken);
        var dependencies = new List<VendorDependencyHealth>
        {
            new("postgresql", "PostgreSQL", VendorServiceStatus.Healthy,
                database.DatabaseResponseMilliseconds, "Connected and operational queries completed.", at),
            await ProbeKeycloakAsync(at, cancellationToken),
            StorageHealth(at)
        };
        var services = database.Services;
        var healthy = services.Count(value => value.Status is VendorServiceStatus.Healthy);
        var down = services.Count(value => value.Status is VendorServiceStatus.Down);
        var unknown = services.Count(value => value.Status is VendorServiceStatus.Unknown or VendorServiceStatus.Stopped);
        var degraded = services.Count - healthy - down - unknown;
        var overall = dependencies.Any(value => value.Status is VendorServiceStatus.Down)
            ? VendorServiceStatus.Down
            : down > 0 || unknown > 0 || database.Queues.Any(value => value.Status is not VendorServiceStatus.Healthy)
                ? VendorServiceStatus.Degraded
                : VendorServiceStatus.Healthy;
        return new(overall, healthy, degraded, down, unknown, services, database.Queues, dependencies, at);
    }

    private async ValueTask<VendorDependencyHealth> ProbeKeycloakAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        var authority = configuration["Identity:Keycloak:Authority"];
        if (string.IsNullOrWhiteSpace(authority))
            return new("keycloak", "Keycloak", VendorServiceStatus.Unknown, null, "Identity authority is not configured.", at);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{authority.TrimEnd('/')}/.well-known/openid-configuration");
            using var response = await httpClientFactory.CreateClient("VendorServiceHealth").SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            stopwatch.Stop();
            return new("keycloak", "Keycloak",
                response.IsSuccessStatusCode ? VendorServiceStatus.Healthy : VendorServiceStatus.Down,
                stopwatch.ElapsedMilliseconds,
                response.IsSuccessStatusCode ? "OpenID configuration is reachable." : $"Identity provider returned HTTP {(int)response.StatusCode}.", at);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            stopwatch.Stop();
            return new("keycloak", "Keycloak", VendorServiceStatus.Down, stopwatch.ElapsedMilliseconds,
                "Identity provider is not reachable.", at);
        }
    }

    private VendorDependencyHealth StorageHealth(DateTimeOffset at)
    {
        if (!configuration.GetValue("Storage:Enabled", false))
            return new("storage", "Object Storage", VendorServiceStatus.Unknown, null, "Object storage is disabled.", at);
        var configured = configuration["Storage:RootPath"] ?? "../../data/objects";
        var path = Path.IsPathRooted(configured) ? configured : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configured));
        return Directory.Exists(path)
            ? new("storage", "Object Storage", VendorServiceStatus.Healthy, null, "Storage root is available.", at)
            : new("storage", "Object Storage", VendorServiceStatus.Down, null, "Storage root is unavailable.", at);
    }
}
