using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;
using Npgsql;

namespace Contentverse.LicenseImporter;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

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

        UnsignedLicenseDocument license;
        try
        {
            await using var stream = File.OpenRead(options.LicensePath);
            license = await JsonSerializer.DeserializeAsync<UnsignedLicenseDocument>(stream, JsonOptions)
                ?? throw new InvalidOperationException("License file is empty.");
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Unable to read license: {exception.Message}");
            return 2;
        }

        try
        {
            await using var dataSource = NpgsqlDataSource.Create(options.ConnectionString);
            var clock = new SystemClock();
            var result = await new PostgreSqlLicenseImportService(dataSource, clock)
                .ImportUnsignedAsync(license);

            await new PostgreSqlAuditTrail(dataSource).AppendAsync(new AuditEvent(
                Guid.NewGuid(),
                license.TenantId,
                options.Actor,
                AuditAction.LicenseImported,
                "License",
                license.LicenseId,
                true,
                null,
                new Dictionary<string, string>
                {
                    ["trustLevel"] = result.TrustLevel.ToString(),
                    ["featureCount"] = result.ImportedFeatureCount.ToString(),
                    ["limitCount"] = result.ImportedLimitCount.ToString(),
                    ["planCount"] = result.ImportedPlanCount.ToString(),
                    ["seatPoolCount"] = result.ImportedSeatPoolCount.ToString()
                },
                clock.UtcNow));

            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"License import failed: {exception.Message}");
            return 1;
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed record ImportOptions(string LicensePath, string ConnectionString, string Actor)
    {
        public const string Usage =
            "Usage: Contentverse.LicenseImporter --license <path> [--connection <value>] [--actor <name>]";

        public static ImportOptions Parse(string[] args)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < args.Length; index += 2)
            {
                if (index + 1 >= args.Length || !args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException("Every option requires a value.");
                }
                values[args[index][2..]] = args[index + 1];
            }

            if (!values.TryGetValue("license", out var licensePath) || string.IsNullOrWhiteSpace(licensePath))
            {
                throw new ArgumentException("--license is required.");
            }
            licensePath = Path.GetFullPath(licensePath);
            if (!File.Exists(licensePath))
            {
                throw new ArgumentException($"License file was not found at '{licensePath}'.");
            }

            values.TryGetValue("connection", out var connectionString);
            connectionString ??= Environment.GetEnvironmentVariable("CONTENTVERSE_DB_CONNECTION");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException(
                    "--connection or CONTENTVERSE_DB_CONNECTION is required.");
            }

            var actor = values.GetValueOrDefault("actor", "offline-license-import");
            return new ImportOptions(licensePath, connectionString, actor);
        }
    }
}
