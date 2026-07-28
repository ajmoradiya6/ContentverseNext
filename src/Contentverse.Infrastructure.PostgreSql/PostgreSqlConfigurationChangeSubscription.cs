using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.UserPreferences;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlConfigurationChangeSubscription(
    NpgsqlDataSource dataSource,
    IConfigurationResolver configurationResolver,
    IUserPreferenceResolver userPreferenceResolver)
{
    public async Task ListenAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        connection.Notification += (_, args) => Invalidate(args.Payload);
        await using (var listen = new NpgsqlCommand("LISTEN contentverse_configuration_changed", connection))
            await listen.ExecuteNonQueryAsync(cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
            await connection.WaitAsync(cancellationToken);
    }

    private void Invalidate(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("tenantId", out var tenant) && !string.IsNullOrWhiteSpace(tenant.GetString()))
            {
                configurationResolver.InvalidateTenant(tenant.GetString()!);
                userPreferenceResolver.InvalidateTenant(tenant.GetString()!);
            }
        }
        catch (JsonException)
        {
            // Invalid payloads cannot safely identify a tenant, so the short cache TTL remains the fallback.
        }
    }
}
