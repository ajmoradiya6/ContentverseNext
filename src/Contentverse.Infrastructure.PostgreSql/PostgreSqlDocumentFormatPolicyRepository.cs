using System.Text.Json;
using Contentverse.Modules.Viewer;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentFormatPolicyRepository(NpgsqlDataSource dataSource)
    : IDocumentFormatPolicyRepository
{
    public async ValueTask<DocumentFormatPolicy?> ResolveAsync(
        string tenantId,
        Guid? roomId,
        string formatCode,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant_id, room_id, format_code, upload_enabled, max_size_bytes,
                   action_overrides::text, row_version
            FROM document_format_policies
            WHERE tenant_id = @tenant_id
              AND format_code = @format_code
              AND (room_id = @room_id OR room_id IS NULL)
            ORDER BY room_id IS NOT NULL
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("format_code", formatCode);
        command.Parameters.AddWithValue("room_id", NpgsqlDbType.Uuid, (object?)roomId ?? DBNull.Value);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        DocumentFormatPolicy? tenantPolicy = null;
        DocumentFormatPolicy? roomPolicy = null;
        while (await reader.ReadAsync(cancellationToken))
        {
            var overrides = JsonSerializer.Deserialize<Dictionary<string, bool>>(reader.GetString(5))
                ?? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var policy = new DocumentFormatPolicy(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                new Dictionary<string, bool>(overrides, StringComparer.OrdinalIgnoreCase),
                reader.GetInt64(6));
            if (policy.RoomId is null) tenantPolicy = policy;
            else roomPolicy = policy;
        }

        if (roomPolicy is null) return tenantPolicy;
        if (tenantPolicy is null) return roomPolicy;

        var mergedOverrides = new Dictionary<string, bool>(
            tenantPolicy.ActionOverrides,
            StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roomPolicy.ActionOverrides) mergedOverrides[pair.Key] = pair.Value;

        return roomPolicy with
        {
            UploadEnabled = roomPolicy.UploadEnabled ?? tenantPolicy.UploadEnabled,
            MaxSizeBytes = roomPolicy.MaxSizeBytes ?? tenantPolicy.MaxSizeBytes,
            ActionOverrides = mergedOverrides
        };
    }
}
