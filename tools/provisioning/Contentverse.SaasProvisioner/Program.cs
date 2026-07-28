using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Licensing;
using Npgsql;

var options = ProvisioningOptions.Parse(args);
if (options.ShowHelp)
{
    ProvisioningOptions.WriteHelp();
    return 0;
}
if (options.Errors.Count > 0)
{
    foreach (var error in options.Errors) Console.Error.WriteLine(error);
    Console.Error.WriteLine();
    ProvisioningOptions.WriteHelp();
    return 2;
}

var command = options.ToCommand();
try
{
    SaasProvisioningRules.Validate(command);
    if (options.ValidateOnly)
    {
        Console.WriteLine("SaaS provisioning request is valid. No database changes were made.");
        return 0;
    }

    await using var dataSource = NpgsqlDataSource.Create(options.ConnectionString!);
    var provisioner = new PostgreSqlSaasTenantProvisioner(dataSource);
    var result = await provisioner.ProvisionAsync(command, DateTimeOffset.UtcNow);
    Console.WriteLine(JsonSerializer.Serialize(
        result,
        new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        }));
    Console.WriteLine(result.WasCreated
        ? "SaaS tenant provisioned."
        : "The identical provisioning operation was already complete; no changes were made.");
    return 0;
}
catch (SaasProvisioningConflictException exception)
{
    Console.Error.WriteLine($"{exception.ReasonCode}: {exception.Message}");
    return 3;
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine($"ValidationFailed: {exception.Message}");
    return 2;
}
catch (PostgresException exception)
{
    Console.Error.WriteLine(
        $"Database provisioning failed ({exception.SqlState}): {exception.MessageText}");
    return 4;
}

internal sealed record ProvisioningOptions(
    string? ConnectionString,
    string TenantId,
    string TenantName,
    string PlanCode,
    string PlanName,
    int PurchasedSeats,
    IReadOnlySet<string> FeatureCodes,
    string OwnerEmail,
    string OwnerDisplayName,
    SaasContentRole? OwnerContentRole,
    string IdentityProviderId,
    string KeycloakAuthority,
    string KeycloakClientId,
    bool CreateStarterRoom,
    bool ValidateOnly,
    bool ShowHelp,
    IReadOnlyList<string> Errors)
{
    public ProvisionSaasTenantCommand ToCommand() =>
        new(
            TenantId,
            TenantName,
            PlanCode,
            PlanName,
            PurchasedSeats,
            FeatureCodes,
            OwnerEmail,
            OwnerDisplayName,
            OwnerContentRole,
            IdentityProviderId,
            KeycloakAuthority,
            KeycloakClientId,
            CreateStarterRoom);

    public static ProvisioningOptions Parse(string[] args)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument is "--help" or "-h" or "--validate-only" or "--no-starter-room")
            {
                switches.Add(argument);
                continue;
            }
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                errors.Add($"Unexpected argument: {argument}");
                continue;
            }
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                errors.Add($"A value is required for {argument}.");
                continue;
            }
            if (!values.TryGetValue(argument, out var entries))
            {
                entries = [];
                values[argument] = entries;
            }
            entries.Add(args[++index]);
        }

        var showHelp = switches.Contains("--help") || switches.Contains("-h");
        var connection = Last("--connection")
            ?? Environment.GetEnvironmentVariable("CONTENTVERSE_DB_CONNECTION");
        var tenantId = Required("--tenant-id");
        var tenantName = Required("--tenant-name");
        var ownerEmail = Required("--owner-email");
        var ownerName = Required("--owner-name");
        var keycloakAuthority = Last("--keycloak-authority")
            ?? Environment.GetEnvironmentVariable("CONTENTVERSE_KEYCLOAK_AUTHORITY")
            ?? string.Empty;
        var keycloakClientId = Last("--keycloak-client-id")
            ?? Environment.GetEnvironmentVariable("CONTENTVERSE_KEYCLOAK_CLIENT_ID")
            ?? string.Empty;
        var planCode = Last("--plan-code") ?? "contentverse-saas-business";
        var planName = Last("--plan-name") ?? "Contentverse Business";
        var providerId = Last("--provider-id") ?? "keycloak";
        var seatsText = Last("--seats");
        var seats = int.TryParse(seatsText, out var parsedSeats) ? parsedSeats : 0;
        if (!showHelp && seats <= 0) errors.Add("--seats must be a positive integer.");
        if (!showHelp && string.IsNullOrWhiteSpace(connection))
        {
            errors.Add("Use --connection or set CONTENTVERSE_DB_CONNECTION.");
        }
        if (!showHelp && string.IsNullOrWhiteSpace(keycloakAuthority))
        {
            errors.Add("Use --keycloak-authority or set CONTENTVERSE_KEYCLOAK_AUTHORITY.");
        }
        if (!showHelp && string.IsNullOrWhiteSpace(keycloakClientId))
        {
            errors.Add("Use --keycloak-client-id or set CONTENTVERSE_KEYCLOAK_CLIENT_ID.");
        }

        var features = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in All("--feature").Concat(All("--features")))
        {
            foreach (var feature in entry.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                features.Add(feature);
            }
        }
        if (features.Count == 0) features.Add("repository.documents");

        SaasContentRole? ownerRole = null;
        var ownerRoleText = Last("--owner-content-role");
        if (!string.IsNullOrWhiteSpace(ownerRoleText)
            && !ownerRoleText.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<SaasContentRole>(ownerRoleText, true, out var parsedRole))
            {
                ownerRole = parsedRole;
            }
            else
            {
                errors.Add("--owner-content-role must be None, Member, or Viewer.");
            }
        }

        return new ProvisioningOptions(
            connection,
            tenantId,
            tenantName,
            planCode,
            planName,
            seats,
            features,
            ownerEmail,
            ownerName,
            ownerRole,
            providerId,
            keycloakAuthority,
            keycloakClientId,
            !switches.Contains("--no-starter-room"),
            switches.Contains("--validate-only"),
            showHelp,
            errors);

        string Required(string key)
        {
            var result = Last(key);
            if (!showHelp && string.IsNullOrWhiteSpace(result)) errors.Add($"{key} is required.");
            return result ?? string.Empty;
        }

        string? Last(string key) =>
            values.TryGetValue(key, out var entries) ? entries[^1] : null;

        IEnumerable<string> All(string key) =>
            values.TryGetValue(key, out var entries) ? entries : [];
    }

    public static void WriteHelp()
    {
        Console.WriteLine(
            """
            Contentverse SaaS tenant provisioner

            Required:
              --tenant-id <code>             Unique lowercase tenant ID
              --tenant-name <name>           Customer-facing tenant name
              --owner-email <email>          Verified Keycloak email for the initial administrator
              --owner-name <name>            Initial administrator display name
              --seats <count>                Purchased content-user capacity
              --keycloak-authority <url>     Keycloak realm authority
              --keycloak-client-id <id>      Contentverse Keycloak client ID

            Database:
              --connection <postgresql>       Or set CONTENTVERSE_DB_CONNECTION

            Optional:
              --plan-code <code>             Default: contentverse-saas-business
              --plan-name <name>             Default: Contentverse Business
              --feature <code>               Repeatable; defaults to repository.documents
              --features <a,b,c>             Comma-separated feature codes
              --owner-content-role <role>    None (default), Member, or Viewer
              --provider-id <code>           Default: keycloak
              --no-starter-room              Do not create Main Room
              --validate-only                Validate arguments without connecting to PostgreSQL
              --help                         Show this help

            Provisioning is create-only and idempotent. Repeating the identical command is safe.
            A different request for an already provisioned tenant is rejected.
            """);
    }
}
