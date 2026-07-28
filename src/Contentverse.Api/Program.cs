using System.Text.Json.Serialization;
using Contentverse.Api.Infrastructure;
using Contentverse.Api;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.FeatureFlags;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.UserPreferences;
using Contentverse.Infrastructure.Storage;
using Contentverse.Modules.Viewer;

var builder = WebApplication.CreateBuilder(args);
if (string.Equals(
        builder.Environment.EnvironmentName,
        "KeycloakLocal",
        StringComparison.OrdinalIgnoreCase))
{
    builder.Configuration.AddUserSecrets<Program>(optional: true);
}

var deploymentProfile = DeploymentProfile.Parse(
    builder.Configuration["Deployment:Mode"]);
var usesPostgreSql = string.Equals(
    builder.Configuration["Persistence:Provider"],
    "PostgreSql",
    StringComparison.OrdinalIgnoreCase);

builder.Services.AddSingleton<ISystemClock, SystemClock>();
builder.Services.AddSingleton(deploymentProfile);
builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.AddScoped<ITenantContextAccessor, RequestTenantContextAccessor>();
builder.Services.AddKeycloakAuthentication(builder.Configuration);

if (usesPostgreSql)
{
    var connectionString = builder.Configuration.GetConnectionString("Contentverse")
        ?? builder.Configuration["PostgreSql:ConnectionString"]
        ?? throw new InvalidOperationException("PostgreSQL connection string is not configured.");

    builder.Services.AddContentversePostgreSql(connectionString);
    builder.Services.AddScoped<IViewerRoutingService, ViewerRoutingService>();
    if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
    {
        builder.Services.AddContentverseObjectStorage(builder.Configuration);
    }
    builder.Services.AddHostedService<PostgreSqlConfigurationChangeListener>();
}
else
{
    builder.Services.AddSingleton<IAuditTrail, NullAuditTrail>();
    builder.Services.AddSingleton<ILicenseImportService, UnconfiguredLicenseImportService>();
    builder.Services.AddSingleton<ILicenseVerifier>(_ =>
    {
        var licenseMode = builder.Configuration["License:Mode"];

        if (string.Equals(licenseMode, "UnsignedJson", StringComparison.OrdinalIgnoreCase))
        {
            var configuredPath = builder.Configuration["License:UnsignedJson:Path"]
                ?? throw new InvalidOperationException("License:UnsignedJson:Path is required.");

            var licensePath = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configuredPath));

            return new UnsignedJsonLicenseVerifier(licensePath);
        }

        return new UnconfiguredLicenseVerifier();
    });
}

builder.Services.AddScoped<IFeatureFlagEvaluator, LocalFeatureFlagEvaluator>();
builder.Services.AddContentverseIdentity(builder.Configuration);
builder.Services.AddSingleton<StripeBillingGateway>();

var app = builder.Build();
app.Logger.LogInformation(
    "Contentverse deployment profile is {DeploymentMode}.",
    deploymentProfile.Mode);

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (DeploymentModeMismatchException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "DeploymentModeMismatch",
            message = exception.Message,
            configuredMode = exception.ConfiguredMode,
            actualMode = exception.ActualMode,
            source = exception.MismatchSource
        });
    }
    catch (IdentityEmailVerificationRequiredException exception)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "VerifiedEmailRequired",
            message = exception.Message
        });
    }
    catch (SaasAdministrationConflictException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new
        {
            error = exception.ReasonCode,
            message = exception.Message
        });
    }
    catch (SaasProvisioningConflictException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new
        {
            error = exception.ReasonCode,
            message = exception.Message
        });
    }
    catch (InvalidOperationException exception)
        when (exception.Message.Contains("tenant", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "TenantContextMissing",
            message = exception.Message
        });
    }
    catch (ConfigurationConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (UserPreferenceConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (IdentityProviderUnavailableException exception)
    {
        app.Logger.LogWarning(
            "Identity provider {ProviderId} is unavailable for requested tenant {TenantId}.",
            exception.ProviderId,
            exception.TenantId);
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "IdentityProviderUnavailable",
            message = exception.Message
        });
    }
    catch (IdentityProviderConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (AccessAdministrationConcurrencyException exception)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        await context.Response.WriteAsJsonAsync(new { error = "ConcurrencyConflict", message = exception.Message });
    }
    catch (ArgumentException exception)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = "ValidationFailed", message = exception.Message });
    }
});

app.MapGet("/health/live", () => Results.Ok(new { status = "Live" }));

if (string.Equals(builder.Configuration["Identity:Mode"], "Keycloak", StringComparison.OrdinalIgnoreCase))
{
    app.UseAuthentication();
    app.UseAuthorization();
}

if (usesPostgreSql)
{
    app.UseMiddleware<DeploymentProfileValidationMiddleware>();
}

app.MapGet("/platform/status", async (
    ITenantContextAccessor tenantContextAccessor,
    IIdentityResolver identityResolver,
    IFeatureFlagEvaluator featureFlags,
    ISystemClock clock,
    CancellationToken cancellationToken) =>
{
    var tenant = tenantContextAccessor.Current;
    var identity = await identityResolver.ResolveCurrentUserAsync(tenant, cancellationToken);

    return Results.Ok(new
    {
        status = "Ready",
        checkedAt = clock.UtcNow,
        tenant,
        identity
    });
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapGet("/identity/me", async (
    ITenantContextAccessor tenantContextAccessor,
    IIdentityResolver identityResolver,
    CancellationToken cancellationToken) =>
{
    var identity = await identityResolver.ResolveCurrentUserAsync(
        tenantContextAccessor.Current,
        cancellationToken);

    return identity.IsAuthenticated
        ? Results.Ok(identity.User)
        : Results.Unauthorized();
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapGet("/features/{featureName}/status", async (
    string featureName,
    ITenantContextAccessor tenantContextAccessor,
    IFeatureFlagEvaluator featureFlags,
    IIdentityResolver identityResolver,
    IAuditTrail auditTrail,
    CancellationToken cancellationToken) =>
{
    var tenant = tenantContextAccessor.Current;
    var identity = await identityResolver.ResolveCurrentUserAsync(tenant, cancellationToken);
    var decision = await featureFlags.IsEnabledAsync(featureName, cancellationToken);

    await auditTrail.AppendAsync(
        new AuditEvent(
            Guid.NewGuid(),
            tenant.TenantId,
            identity.User?.UserId,
            AuditAction.FeatureChecked,
            EntityType: "Feature",
            EntityId: featureName,
            decision.IsEnabled,
            decision.IsEnabled ? null : decision.Reason,
            new Dictionary<string, string>
            {
                ["licenseTrustLevel"] = decision.LicenseTrustLevel.ToString()
            },
            DateTimeOffset.UtcNow),
        cancellationToken);

    return decision.IsEnabled
        ? Results.Ok(decision)
        : Results.Json(decision, statusCode: StatusCodes.Status403Forbidden);
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapPost("/admin/license/import", async (
    UnsignedLicenseDocument license,
    ILicenseImportService licenseImportService,
    IAuditTrail auditTrail,
    IIdentityResolver identityResolver,
    ITenantContextAccessor tenantContextAccessor,
    DeploymentProfile configuredDeployment,
    CancellationToken cancellationToken) =>
{
    var requestTenant = tenantContextAccessor.Current;

    if (!string.Equals(requestTenant.TenantId, license.TenantId, StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest(new
        {
            error = "TenantMismatch",
            message = "Request tenant must match license tenant."
        });
    }

    configuredDeployment.EnsureLicenseCompatible(
        license.DeploymentMode,
        license.LicenseId);

    var identity = await identityResolver.ResolveCurrentUserAsync(requestTenant, cancellationToken);
    var result = await licenseImportService.ImportUnsignedAsync(license, cancellationToken);

    await auditTrail.AppendAsync(
        new AuditEvent(
            Guid.NewGuid(),
            license.TenantId,
            identity.User?.UserId,
            AuditAction.LicenseImported,
            EntityType: "License",
            EntityId: license.LicenseId,
            Succeeded: true,
            FailureReason: null,
            Metadata: new Dictionary<string, string>
            {
                ["trustLevel"] = result.TrustLevel.ToString(),
                ["featureCount"] = result.ImportedFeatureCount.ToString(),
                ["limitCount"] = result.ImportedLimitCount.ToString(),
                ["planCount"] = result.ImportedPlanCount.ToString(),
                ["seatPoolCount"] = result.ImportedSeatPoolCount.ToString()
            },
            DateTimeOffset.UtcNow),
        cancellationToken);

    return Results.Ok(result);
}).RequireAuthorizationIfKeycloak(builder.Configuration);

app.MapConfigurationEndpoints(builder.Configuration);
app.MapNotificationEndpoints(builder.Configuration);
app.MapUserPreferenceEndpoints(builder.Configuration);
app.MapIdentityProviderEndpoints(builder.Configuration);
if (builder.Configuration.GetValue<bool>("Storage:Enabled"))
{
    app.MapDocumentEndpoints(builder.Configuration);
    app.MapViewerRoutingEndpoints(builder.Configuration);
}
if (usesPostgreSql)
{
    app.MapWorkspaceEndpoints(builder.Configuration);
    if (deploymentProfile.Mode is Contentverse.Platform.Deployment.DeploymentMode.Saas)
    {
        app.MapSaasOnboardingEndpoints(builder.Configuration);
        app.MapSaasAdministrationEndpoints(builder.Configuration);
        app.MapSaasBillingEndpoints(builder.Configuration);
    }
    else
    {
        app.MapAccessAdministrationEndpoints(builder.Configuration);
    }
}

app.Run();

internal static class EndpointConventionBuilderExtensions
{
    public static TBuilder RequireAuthorizationIfKeycloak<TBuilder>(
        this TBuilder builder,
        IConfiguration configuration)
        where TBuilder : IEndpointConventionBuilder
    {
        if (string.Equals(configuration["Identity:Mode"], "Keycloak", StringComparison.OrdinalIgnoreCase))
        {
            builder.RequireAuthorization();
        }

        return builder;
    }
}
