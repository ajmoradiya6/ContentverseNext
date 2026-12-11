using System.Text.Json;
using Contentverse.Modules.Capture;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCaptureAiProviderRepository(NpgsqlDataSource dataSource) : ICaptureAiProviderRepository
{
    public async ValueTask<CaptureAiProviderSettings?> ReadAsync(CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("SELECT settings_json::text, version FROM vendor_capture_ai_provider WHERE singleton_id = 1");
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? JsonSerializer.Deserialize<CaptureAiProviderSettings>(reader.GetString(0))! with { Version = reader.GetInt32(1) } : null;
    }

    public async ValueTask<CaptureAiProviderSettings> SaveAsync(CaptureAiProviderSettings settings, string actor, CancellationToken ct = default)
    {
        CaptureAiProviderProtocol.Validate(settings);
        const string sql = """
            INSERT INTO vendor_capture_ai_provider(singleton_id,settings_json,version,updated_by)
            SELECT 1,@settings,1,@actor WHERE @version = 0
            ON CONFLICT (singleton_id) DO NOTHING RETURNING version
            """;
        const string updateSql = """
            UPDATE vendor_capture_ai_provider SET settings_json=@settings,version=version+1,updated_by=@actor,updated_at=now()
            WHERE singleton_id=1 AND version=@version RETURNING version
            """;
        await using var command = dataSource.CreateCommand(settings.Version == 0 ? sql : updateSql);
        command.Parameters.AddWithValue("settings", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(settings));
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("version", settings.Version);
        var result = await command.ExecuteScalarAsync(ct);
        if (result is not int version) throw new InvalidOperationException("AI settings changed in another session. Reload before saving.");
        return settings with { Version = version };
    }
}
