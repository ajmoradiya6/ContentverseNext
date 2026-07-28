using System.Text.Json;

namespace Contentverse.Infrastructure.PostgreSql;

internal static class PostgreSqlJson
{
    public static JsonElement? ReadNullable(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
