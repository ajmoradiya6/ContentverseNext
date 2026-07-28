using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Npgsql;

namespace Contentverse.LegacyConfigurationImporter;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        ImportOptions options;
        try
        {
            options = ImportOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine(ImportOptions.Usage);
            return 2;
        }

        IReadOnlyDictionary<string, string> properties;
        try
        {
            properties = JavaPropertiesParser.Parse(await File.ReadAllLinesAsync(options.FilePath));
        }
        catch (Exception exception) when (exception is IOException or FormatException)
        {
            Console.Error.WriteLine($"Unable to read legacy properties: {exception.Message}");
            return 2;
        }

        var mapped = properties
            .OrderBy(property => property.Key, StringComparer.OrdinalIgnoreCase)
            .Select(property => LegacyConfigurationMapper.Map(property.Key, property.Value, options.Scope))
            .ToArray();
        var entries = mapped.Select(result => ImportEntry.FromMapping(result)).ToList();

        if (options.Apply)
        {
            await ApplyAsync(options, mapped, entries);
        }

        var report = new ImportReport(
            Path.GetFileName(options.FilePath), options.TenantId, options.Scope,
            options.DeploymentId, options.RoomId, options.Apply ? "Apply" : "DryRun",
            entries, DateTimeOffset.UtcNow);
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        jsonOptions.Converters.Add(new JsonStringEnumConverter());
        var json = JsonSerializer.Serialize(report, jsonOptions);
        Console.WriteLine(json);
        if (options.ReportPath is not null)
        {
            await File.WriteAllTextAsync(options.ReportPath, json);
        }

        return entries.Any(entry => entry.Outcome is "Failed" or "Invalid") ? 1 : 0;
    }

    private static async Task ApplyAsync(
        ImportOptions options,
        IReadOnlyList<LegacyMappingResult> mapped,
        IList<ImportEntry> entries)
    {
        await using var dataSource = NpgsqlDataSource.Create(options.ConnectionString!);
        var repository = new PostgreSqlConfigurationRepository(dataSource);
        var applied = 0;
        var failed = 0;

        for (var index = 0; index < mapped.Count; index++)
        {
            var mapping = mapped[index];
            if (mapping.Status != MappingStatus.Mapped || mapping.SettingKey is null || mapping.Value is null)
            {
                continue;
            }

            try
            {
                var current = await ReadCurrentAsync(dataSource, options, mapping.SettingKey);
                if (current is not null && JsonEquivalent(current.ValueJson, mapping.Value.Value.GetRawText()))
                {
                    entries[index] = entries[index] with { Outcome = "Unchanged", Message = "Exact scope value already matches." };
                    continue;
                }

                var saved = await repository.SaveAsync(new SaveConfigurationValueCommand(
                    mapping.SettingKey, options.TenantId, options.Scope, options.DeploymentId,
                    options.RoomId, mapping.Value.Value, SecretReference: null,
                    ExpectedVersion: current?.Version ?? 0, options.Actor));
                entries[index] = entries[index] with
                {
                    Outcome = "Applied",
                    Version = saved.Version,
                    Message = "Imported successfully."
                };
                applied++;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NpgsqlException)
            {
                entries[index] = entries[index] with { Outcome = "Failed", Message = exception.Message };
                failed++;
            }
        }

        var audit = new PostgreSqlAuditTrail(dataSource);
        await audit.AppendAsync(new AuditEvent(
            Guid.NewGuid(), options.TenantId, options.Actor, AuditAction.LegacyConfigurationImported,
            "LegacyConfiguration", Path.GetFileName(options.FilePath), failed == 0,
            failed == 0 ? null : "One or more settings failed validation or persistence.",
            new Dictionary<string, string>
            {
                ["scope"] = options.Scope.ToString(),
                ["appliedCount"] = applied.ToString(),
                ["failedCount"] = failed.ToString(),
                ["sourceSettingCount"] = mapped.Count.ToString()
            }, DateTimeOffset.UtcNow));
    }

    private static async ValueTask<CurrentValue?> ReadCurrentAsync(
        NpgsqlDataSource dataSource,
        ImportOptions options,
        string settingKey)
    {
        const string sql = """
            SELECT value_json::text, version
            FROM configuration_values
            WHERE tenant_id = @tenant_id AND setting_key = @setting_key AND scope_type = @scope
              AND deployment_id IS NOT DISTINCT FROM @deployment_id
              AND room_id IS NOT DISTINCT FROM @room_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", options.TenantId);
        command.Parameters.AddWithValue("setting_key", settingKey);
        command.Parameters.AddWithValue("scope", options.Scope.ToString());
        command.Parameters.AddWithValue("deployment_id", (object?)options.DeploymentId ?? DBNull.Value);
        command.Parameters.AddWithValue("room_id", (object?)options.RoomId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? new CurrentValue(reader.GetString(0), reader.GetInt64(1)) : null;
    }

    private static bool JsonEquivalent(string left, string right) =>
        JsonNode.DeepEquals(JsonNode.Parse(left), JsonNode.Parse(right));

    private sealed record CurrentValue(string ValueJson, long Version);
}

public sealed record ImportEntry(
    string LegacyKey,
    string? SettingKey,
    string Outcome,
    JsonElement? Value,
    long? Version,
    string Message)
{
    public static ImportEntry FromMapping(LegacyMappingResult result) => new(
        result.LegacyKey, result.SettingKey,
        result.Status switch
        {
            MappingStatus.Mapped => "Ready",
            MappingStatus.SecretReferenceRequired => "SecretReferenceRequired",
            MappingStatus.ScopeNotAllowed => "ScopeNotAllowed",
            MappingStatus.Invalid => "Invalid",
            _ => "Skipped"
        },
        result.Status == MappingStatus.Mapped ? result.Value : null,
        null,
        result.Message);
}

public sealed record ImportReport(
    string SourceFile,
    string TenantId,
    ConfigurationScope Scope,
    string? DeploymentId,
    Guid? RoomId,
    string Mode,
    IReadOnlyList<ImportEntry> Entries,
    DateTimeOffset CompletedAt);

public sealed record ImportOptions(
    string FilePath,
    string TenantId,
    ConfigurationScope Scope,
    string? DeploymentId,
    Guid? RoomId,
    string Actor,
    bool Apply,
    string? ConnectionString,
    string? ReportPath)
{
    public const string Usage = "Usage: --file <CVWeb.properties> --tenant <id> --scope <Tenant|Deployment|Room> --actor <id> [--deployment <id>] [--room <uuid>] [--apply --connection <postgres>] [--report <path>]";

    public static ImportOptions Parse(string[] args)
    {
        string? file = null, tenant = null, scopeText = null, deployment = null, roomText = null;
        string? actor = null, connection = Environment.GetEnvironmentVariable("CONTENTVERSE_DB_CONNECTION"), report = null;
        var apply = false;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--file" when index + 1 < args.Length: file = args[++index]; break;
                case "--tenant" when index + 1 < args.Length: tenant = args[++index]; break;
                case "--scope" when index + 1 < args.Length: scopeText = args[++index]; break;
                case "--deployment" when index + 1 < args.Length: deployment = args[++index]; break;
                case "--room" when index + 1 < args.Length: roomText = args[++index]; break;
                case "--actor" when index + 1 < args.Length: actor = args[++index]; break;
                case "--connection" when index + 1 < args.Length: connection = args[++index]; break;
                case "--report" when index + 1 < args.Length: report = args[++index]; break;
                case "--apply": apply = true; break;
                default: throw new ArgumentException($"Unknown or incomplete option '{args[index]}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) throw new ArgumentException("A readable --file is required.");
        if (string.IsNullOrWhiteSpace(tenant)) throw new ArgumentException("--tenant is required.");
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("--actor is required.");
        if (!Enum.TryParse<ConfigurationScope>(scopeText, true, out var scope)) throw new ArgumentException("--scope must be Tenant, Deployment, or Room.");
        Guid? roomId = null;
        if (roomText is not null && (!Guid.TryParse(roomText, out var parsedRoom) || parsedRoom == Guid.Empty))
            throw new ArgumentException("--room must be a non-empty UUID.");
        else if (roomText is not null) roomId = Guid.Parse(roomText);
        if (scope == ConfigurationScope.Deployment && string.IsNullOrWhiteSpace(deployment)) throw new ArgumentException("Deployment scope requires --deployment.");
        if (scope == ConfigurationScope.Room && roomId is null) throw new ArgumentException("Room scope requires --room.");
        if (scope != ConfigurationScope.Deployment && deployment is not null) throw new ArgumentException("--deployment is only valid at Deployment scope.");
        if (scope != ConfigurationScope.Room && roomId is not null) throw new ArgumentException("--room is only valid at Room scope.");
        if (apply && string.IsNullOrWhiteSpace(connection)) throw new ArgumentException("--apply requires --connection or CONTENTVERSE_DB_CONNECTION.");

        return new(Path.GetFullPath(file), tenant.Trim(), scope, deployment?.Trim(), roomId,
            actor.Trim(), apply, connection, report is null ? null : Path.GetFullPath(report));
    }
}
