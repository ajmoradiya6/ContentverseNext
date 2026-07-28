using System.Security.Cryptography;
using System.Text;
using Npgsql;

var options = MigrationOptions.Parse(args);

if (string.IsNullOrWhiteSpace(options.ConnectionString))
{
    Console.Error.WriteLine("PostgreSQL connection string is required.");
    Console.Error.WriteLine("Use --connection \"Host=...\" or CONTENTVERSE_DB_CONNECTION.");
    return 2;
}

var migrationsPath = Path.GetFullPath(options.MigrationsPath);

if (!Directory.Exists(migrationsPath))
{
    Console.Error.WriteLine($"Migration folder not found: {migrationsPath}");
    return 2;
}

var migrationFiles = Directory
    .EnumerateFiles(migrationsPath, "*.sql", SearchOption.TopDirectoryOnly)
    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
    .ToArray();

if (migrationFiles.Length == 0)
{
    Console.WriteLine($"No migration files found in {migrationsPath}");
    return 0;
}

await using var dataSource = NpgsqlDataSource.Create(options.ConnectionString);
await using var connection = await dataSource.OpenConnectionAsync();

await EnsureMigrationTableAsync(connection);
var appliedMigrations = await LoadAppliedMigrationsAsync(connection);

foreach (var migrationFile in migrationFiles)
{
    var migrationId = Path.GetFileNameWithoutExtension(migrationFile);
    var sql = await File.ReadAllTextAsync(migrationFile, Encoding.UTF8);
    var checksum = ComputeSha256(sql);

    if (appliedMigrations.TryGetValue(migrationId, out var appliedChecksum))
    {
        if (!string.Equals(appliedChecksum, checksum, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Migration checksum mismatch: {migrationId}");
            Console.Error.WriteLine("A previously applied migration file was changed. Create a new migration instead.");
            return 3;
        }

        Console.WriteLine($"Already applied: {migrationId}");
        continue;
    }

    Console.WriteLine($"Applying: {migrationId}");
    await using var transaction = await connection.BeginTransactionAsync();

    try
    {
        await using (var migrationCommand = new NpgsqlCommand(sql, connection, transaction))
        {
            migrationCommand.CommandTimeout = options.CommandTimeoutSeconds;
            await migrationCommand.ExecuteNonQueryAsync();
        }

        await using (var recordCommand = new NpgsqlCommand(
            """
            INSERT INTO schema_migrations (migration_id, checksum, applied_at)
            VALUES (@migration_id, @checksum, now())
            """,
            connection,
            transaction))
        {
            recordCommand.Parameters.AddWithValue("migration_id", migrationId);
            recordCommand.Parameters.AddWithValue("checksum", checksum);
            await recordCommand.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
        Console.WriteLine($"Applied: {migrationId}");
    }
    catch
    {
        await transaction.RollbackAsync();
        throw;
    }
}

Console.WriteLine("Database migrations complete.");
return 0;

static async Task EnsureMigrationTableAsync(NpgsqlConnection connection)
{
    const string sql = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            migration_id text PRIMARY KEY,
            checksum text NOT NULL,
            applied_at timestamptz NOT NULL
        )
        """;

    await using var command = new NpgsqlCommand(sql, connection);
    await command.ExecuteNonQueryAsync();
}

static async Task<Dictionary<string, string>> LoadAppliedMigrationsAsync(NpgsqlConnection connection)
{
    const string sql = "SELECT migration_id, checksum FROM schema_migrations";
    var migrations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    await using var command = new NpgsqlCommand(sql, connection);
    await using var reader = await command.ExecuteReaderAsync();

    while (await reader.ReadAsync())
    {
        migrations[reader.GetString(0)] = reader.GetString(1);
    }

    return migrations;
}

static string ComputeSha256(string value)
{
    var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
    return Convert.ToHexString(bytes).ToLowerInvariant();
}

internal sealed record MigrationOptions(
    string? ConnectionString,
    string MigrationsPath,
    int CommandTimeoutSeconds)
{
    public static MigrationOptions Parse(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_DB_CONNECTION");
        var migrationsPath = FindDefaultMigrationsPath();
        var commandTimeoutSeconds = 120;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--connection" when index + 1 < args.Length:
                    connectionString = args[++index];
                    break;
                case "--migrations" when index + 1 < args.Length:
                    migrationsPath = args[++index];
                    break;
                case "--timeout" when index + 1 < args.Length && int.TryParse(args[index + 1], out var timeout):
                    commandTimeoutSeconds = timeout;
                    index++;
                    break;
            }
        }

        return new MigrationOptions(connectionString, migrationsPath, commandTimeoutSeconds);
    }

    private static string FindDefaultMigrationsPath()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "database", "migrations");

            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "database", "migrations");
    }
}
