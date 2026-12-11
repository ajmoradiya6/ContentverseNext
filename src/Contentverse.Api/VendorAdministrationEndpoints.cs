using System.Security.Claims;
using System.Text.Json;
using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

internal static partial class VendorAdministrationEndpoints
{
    public static void MapVendorAdministrationEndpoints(
        this WebApplication app,
        IConfiguration configuration)
    {
        if (!configuration.GetValue("VendorAdministration:Enabled", false)) return;

        var group = app.MapGroup("/vendor")
            .RequireAuthorizationIfKeycloak(configuration);

        MapCaptureAiProviderEndpoints(group, configuration);
        MapCredentialEncryptionEndpoints(group, configuration);

        group.MapGet("/me", async (
            HttpContext context,
            IVendorUserRepository users,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            return access is null
                ? Results.Json(new { error = "VendorAccessRequired", message = "Vendor control-center access is required." }, statusCode: 403)
                : Results.Ok(access);
        });

        group.MapGet("/dashboard", async (
            HttpContext context,
            IVendorAdministrationRepository repository,
            IVendorUserRepository users,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null) return Forbidden();
            var value = await repository.GetDashboardAsync(clock.UtcNow, cancellationToken);
            await AuditAsync(repository, access, "VendorDashboardViewed", null, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/customers", async (
            string? query,
            string? status,
            string? health,
            int? page,
            int? pageSize,
            HttpContext context,
            IVendorAdministrationRepository repository,
            IVendorUserRepository users,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null) return Forbidden();
            VendorCustomerHealth? healthFilter = null;
            if (!string.IsNullOrWhiteSpace(health))
            {
                if (!Enum.TryParse<VendorCustomerHealth>(health, true, out var parsedHealth))
                    return Results.BadRequest(new { error = "VendorHealthFilterInvalid", message = "Health must be Healthy, Attention, or Critical." });
                healthFilter = parsedHealth;
            }
            var value = await repository.SearchCustomersAsync(
                query, status, healthFilter, page ?? 1, pageSize ?? 25, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/customers/{tenantId}", async (
            string tenantId,
            HttpContext context,
            IVendorAdministrationRepository repository,
            IVendorUserRepository users,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null) return Forbidden();
            var value = await repository.FindCustomerAsync(tenantId, clock.UtcNow, cancellationToken);
            if (value is null) return Results.NotFound(new { error = "VendorCustomerNotFound" });
            await AuditAsync(repository, access, "VendorCustomerViewed", tenantId, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/platform-health", async (
            HttpContext context,
            IVendorAdministrationRepository repository,
            IVendorUserRepository users,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            return Results.Ok(await repository.GetPlatformHealthAsync(clock.UtcNow, cancellationToken));
        });

        group.MapGet("/feature-usage", async (
            HttpContext context, IVendorUserRepository users, IVendorFeatureUsageRepository featureUsage,
            IVendorAdministrationRepository audit, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.dashboard.view")) return Forbidden();
            var value = await featureUsage.GetDashboardAsync(clock.UtcNow, cancellationToken);
            await AuditAsync(audit, access, "VendorFeatureUsageViewed", null, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/feature-usage/{featureCode}", async (
            string featureCode, string? query, string? status, int? page, int? pageSize,
            HttpContext context, IVendorUserRepository users, IVendorFeatureUsageRepository featureUsage,
            IVendorAdministrationRepository audit, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.customers.view")) return Forbidden();
            if (!TryOptionalEnum<VendorFeatureCustomerUsageStatus>(status, out var statusFilter))
                return Results.BadRequest(new { error = "VendorFeatureUsageStatusInvalid", message = "Status must be Active, Unused, or Declining." });
            var value = await featureUsage.GetFeatureAsync(featureCode, query, statusFilter,
                page ?? 1, pageSize ?? 25, clock.UtcNow, cancellationToken);
            if (value is null) return Results.NotFound(new { error = "VendorFeatureNotFound" });
            await AuditAsync(audit, access, $"VendorFeatureUsageViewed:{featureCode}", null, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/customer-risk", async (
            string? query, string? level, string? status, string? plan, string? category, int? page, int? pageSize,
            HttpContext context, IVendorUserRepository users, IVendorCustomerRiskRepository risks,
            IVendorAdministrationRepository audit, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.dashboard.view")) return Forbidden();
            if (!TryOptionalEnum<VendorCustomerRiskLevel>(level, out var levelFilter))
                return Results.BadRequest(new { error = "VendorCustomerRiskLevelInvalid", message = "Level must be Healthy, Attention, or Critical." });
            if (!TryOptionalEnum<VendorCustomerRiskCategory>(category, out var categoryFilter))
                return Results.BadRequest(new { error = "VendorCustomerRiskCategoryInvalid", message = "Category must be Subscription, Engagement, Adoption, Capacity, or Operations." });
            var value = await risks.SearchAsync(query, levelFilter, status, plan, categoryFilter,
                page ?? 1, pageSize ?? 25, clock.UtcNow, cancellationToken);
            await AuditAsync(audit, access, "VendorCustomerRiskViewed", null, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/revenue", async (
            string? currency, string? query, string? state, string? plan, int? page, int? pageSize,
            HttpContext context, IVendorUserRepository users, IVendorRevenueAnalyticsRepository revenue,
            IVendorAdministrationRepository audit, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.dashboard.view")) return Forbidden();
            if (!TryOptionalEnum<VendorRevenueCustomerState>(state, out var stateFilter))
                return Results.BadRequest(new { error = "VendorRevenueStateInvalid", message = "State must be Active, Trialing, PastDue, Cancelling, Suspended, Cancelled, or Unpriced." });
            var value = await revenue.SearchAsync(currency, query, stateFilter, plan,
                page ?? 1, pageSize ?? 25, clock.UtcNow, cancellationToken);
            await AuditAsync(audit, access, "VendorRevenueViewed", null, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/capacity", async (
            string? query, string? opportunity, string? urgency, string? confidence, string? plan,
            int? page, int? pageSize, HttpContext context, IVendorUserRepository users,
            IVendorCapacityForecastRepository capacity, IVendorAdministrationRepository audit,
            ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.dashboard.view")) return Forbidden();
            if (!TryOptionalEnum<VendorExpansionOpportunityType>(opportunity, out var opportunityFilter))
                return Results.BadRequest(new { error = "VendorCapacityOpportunityInvalid" });
            if (!TryOptionalEnum<VendorCapacityUrgency>(urgency, out var urgencyFilter))
                return Results.BadRequest(new { error = "VendorCapacityUrgencyInvalid" });
            if (!TryOptionalEnum<VendorForecastConfidence>(confidence, out var confidenceFilter))
                return Results.BadRequest(new { error = "VendorCapacityConfidenceInvalid" });
            var value = await capacity.SearchAsync(query, opportunityFilter, urgencyFilter, confidenceFilter,
                plan, page ?? 1, pageSize ?? 25, clock.UtcNow, cancellationToken);
            await AuditAsync(audit, access, "VendorCapacityForecastViewed", null, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/alerts", async (HttpContext context, IVendorUserRepository users,
            IVendorAlertRepository alerts, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.dashboard.view")) return Forbidden();
            return Results.Ok(await alerts.GetDashboardAsync(clock.UtcNow, cancellationToken));
        });
        group.MapGet("/diagnostics", async (string? query, string? service, string? instance,
            string? environment, string? level, string? tenantId, string? traceId,
            DateTimeOffset? from, DateTimeOffset? to, int? limit, HttpContext context,
            IVendorUserRepository users, IVendorDiagnosticsService diagnostics,
            IVendorAdministrationRepository audit, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            if (!TryOptionalEnum<VendorDiagnosticLevel>(level, out var minimumLevel))
                return Results.BadRequest(new { error = "VendorDiagnosticLevelInvalid" });
            var end = to ?? clock.UtcNow;
            var start = from ?? end.AddMinutes(-15);
            var value = await diagnostics.QueryAsync(new(query, service, instance, environment,
                minimumLevel, tenantId, traceId, start, end, limit ?? 250), cancellationToken);
            await AuditAsync(audit, access, "VendorDiagnosticsViewed", tenantId, context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });
        group.MapPost("/alert-rules", async (SaveVendorAlertRule request, HttpContext context,
            IVendorUserRepository users, IVendorAlertRepository alerts, IVendorAdministrationRepository audit,
            ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            try { var value=await alerts.SaveRuleAsync(null,request,access.Subject,clock.UtcNow,cancellationToken); await AuditAsync(audit,access,$"VendorAlertRuleCreated:{value.RuleId}",null,context,clock.UtcNow,cancellationToken); return Results.Created($"/vendor/alert-rules/{value.RuleId}",value); }
            catch(ArgumentException exception){return Results.BadRequest(new{error="VendorAlertRuleInvalid",message=exception.Message});}
        });
        group.MapPut("/alert-rules/{ruleId:guid}", async (Guid ruleId, SaveVendorAlertRule request,
            HttpContext context, IVendorUserRepository users, IVendorAlertRepository alerts,
            IVendorAdministrationRepository audit, ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            try { var value=await alerts.SaveRuleAsync(ruleId,request,access.Subject,clock.UtcNow,cancellationToken); await AuditAsync(audit,access,$"VendorAlertRuleUpdated:{value.RuleId}",null,context,clock.UtcNow,cancellationToken); return Results.Ok(value); }
            catch(ArgumentException exception){return Results.BadRequest(new{error="VendorAlertRuleInvalid",message=exception.Message});}
            catch(InvalidOperationException exception){return Results.Conflict(new{error="VendorAlertRuleConflict",message=exception.Message});}
        });

        group.MapGet("/services", async (
            HttpContext context,
            IVendorUserRepository users,
            IVendorServiceHealthSnapshotProvider health,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            return Results.Ok(await health.GetAsync(cancellationToken));
        });

        group.MapGet("/incidents", async (
            string? query, string? status, string? severity, int? page, int? pageSize,
            HttpContext context, IVendorUserRepository users, IVendorIncidentRepository incidents,
            ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            if (!TryOptionalEnum<VendorIncidentStatus>(status, out var statusFilter))
                return Results.BadRequest(new { error = "VendorIncidentStatusInvalid", message = "Status must be Open or Resolved." });
            if (!TryOptionalEnum<VendorIncidentSeverity>(severity, out var severityFilter))
                return Results.BadRequest(new { error = "VendorIncidentSeverityInvalid", message = "Severity must be Information, Warning, High, or Critical." });
            return Results.Ok(await incidents.SearchAsync(query, statusFilter, severityFilter,
                page ?? 1, pageSize ?? 25, clock.UtcNow, cancellationToken));
        });

        group.MapGet("/incidents/{incidentId:guid}", async (
            Guid incidentId, HttpContext context, IVendorUserRepository users, IVendorIncidentRepository incidents,
            ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            var value = await incidents.FindAsync(incidentId, cancellationToken);
            return value is null ? Results.NotFound(new { error = "VendorIncidentNotFound" }) : Results.Ok(value);
        });

        group.MapGet("/incidents/{incidentId:guid}/diagnostics", async (
            Guid incidentId, HttpContext context, IVendorUserRepository users, IVendorIncidentRepository incidents,
            IVendorDiagnosticsService diagnostics, IVendorAdministrationRepository audit,
            ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            var incident = await incidents.FindAsync(incidentId, cancellationToken);
            if (incident is null) return Results.NotFound(new { error = "VendorIncidentNotFound" });
            var value = await diagnostics.QueryIncidentAsync(incident, cancellationToken);
            await AuditAsync(audit, access, $"VendorIncidentDiagnosticsViewed:{incidentId}", null,
                context, clock.UtcNow, cancellationToken);
            return Results.Ok(value);
        });

        group.MapGet("/maintenance-windows", async (
            HttpContext context, IVendorUserRepository users, IVendorIncidentRepository incidents,
            ISystemClock clock, CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.operations.view")) return Forbidden();
            return Results.Ok(await incidents.ListMaintenanceAsync(clock.UtcNow, cancellationToken));
        });

        group.MapPost("/maintenance-windows", async (
            CreateVendorMaintenanceWindow request, HttpContext context, IVendorUserRepository users,
            IVendorIncidentRepository incidents, IVendorAdministrationRepository audit, ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            try
            {
                var value = await incidents.CreateMaintenanceAsync(request, access.Subject, clock.UtcNow, cancellationToken);
                await AuditAsync(audit, access, $"VendorMaintenanceScheduled:{value.MaintenanceWindowId}", null, context, clock.UtcNow, cancellationToken);
                return Results.Created($"/vendor/maintenance-windows/{value.MaintenanceWindowId:D}", value);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "VendorMaintenanceInvalid", message = exception.Message });
            }
        });

        group.MapPost("/maintenance-windows/{maintenanceWindowId:guid}/cancel", async (
            Guid maintenanceWindowId, HttpContext context, IVendorUserRepository users,
            IVendorIncidentRepository incidents, IVendorAdministrationRepository audit, ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            var cancelled = await incidents.CancelMaintenanceAsync(maintenanceWindowId, access.Subject, clock.UtcNow, cancellationToken);
            if (!cancelled) return Results.NotFound(new { error = "VendorMaintenanceNotFound" });
            await AuditAsync(audit, access, $"VendorMaintenanceCancelled:{maintenanceWindowId}", null, context, clock.UtcNow, cancellationToken);
            return Results.NoContent();
        });

        group.MapGet("/users", async (
            HttpContext context,
            IVendorUserRepository users,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            return Results.Ok(await users.ListAsync(cancellationToken));
        });

        group.MapPost("/users", async (
            CreateVendorUser request,
            HttpContext context,
            IVendorUserRepository users,
            IVendorAdministrationRepository audit,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            try
            {
                var created = await users.CreateAsync(request, access.Subject, clock.UtcNow, cancellationToken);
                await AuditAsync(audit, access, $"VendorUserCreated:{created.VendorUserId}", null, context, clock.UtcNow, cancellationToken);
                return Results.Created($"/vendor/users/{created.VendorUserId}", created);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "VendorUserInvalid", message = exception.Message });
            }
            catch (Exception exception) when (exception is InvalidOperationException or Npgsql.PostgresException)
            {
                return Results.Conflict(new { error = "VendorUserConflict", message = "A vendor user with this email already exists." });
            }
        });

        group.MapPut("/users/{vendorUserId:guid}", async (
            Guid vendorUserId,
            UpdateVendorUser request,
            HttpContext context,
            IVendorUserRepository users,
            IVendorAdministrationRepository audit,
            ISystemClock clock,
            CancellationToken cancellationToken) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, cancellationToken);
            if (access is null || !access.Permissions.Contains("vendor.users.manage")) return Forbidden();
            try
            {
                var updated = await users.UpdateAsync(vendorUserId, request, access.Subject, clock.UtcNow, cancellationToken);
                await AuditAsync(audit, access, $"VendorUserUpdated:{updated.VendorUserId}", null, context, clock.UtcNow, cancellationToken);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound(new { error = "VendorUserNotFound", message = "Vendor user was not found." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = "VendorUserConflict", message = exception.Message });
            }
        });
    }

    private static IResult Forbidden() => Results.Json(
        new { error = "VendorAccessRequired", message = "Vendor control-center access is required." },
        statusCode: StatusCodes.Status403Forbidden);

    private static async ValueTask AuditAsync(
        IVendorAdministrationRepository repository,
        VendorAccess access,
        string action,
        string? tenantId,
        HttpContext context,
        DateTimeOffset at,
        CancellationToken cancellationToken) =>
        await repository.RecordAccessAsync(
            access.Subject,
            access.DisplayName,
            action,
            tenantId,
            context.TraceIdentifier,
            at,
            cancellationToken);

    private static async ValueTask<VendorAccess?> ResolveAccessAsync(
        ClaimsPrincipal principal,
        IConfiguration configuration,
        IVendorUserRepository repository,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (principal.Identity?.IsAuthenticated is not true) return null;
        var allowedGroups = configuration.GetSection("VendorAdministration:AllowedGroups")
            .GetChildren().Select(item => item.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowedRoles = configuration.GetSection("VendorAdministration:AllowedRoles")
            .GetChildren().Select(item => item.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = principal.FindAll("groups").SelectMany(claim => Values(claim.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roles = principal.FindAll(ClaimTypes.Role).Concat(principal.FindAll("roles"))
            .SelectMany(claim => Values(claim.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AddJsonRoles(principal.FindFirst("realm_access")?.Value, roles);
        AddResourceRoles(principal.FindFirst("resource_access")?.Value, roles);
        var identity = Identity(principal, configuration);
        if (identity is null) return null;
        var user = await repository.ResolveAsync(identity, at, cancellationToken);
        if (user is null && (groups.Overlaps(allowedGroups) || roles.Overlaps(allowedRoles)))
            user = await repository.BootstrapAsync(identity, BootstrapRole(groups, roles), at, cancellationToken);
        if (user is null || user.Status is not VendorUserStatus.Active) return null;
        var permissions = Permissions(user.Role);
        return new(
            user.VendorUserId,
            identity.Subject,
            identity.DisplayName,
            user.Role,
            permissions,
            groups.OrderBy(value => value).ToArray(),
            roles.OrderBy(value => value).ToArray());
    }

    private static VendorIdentity? Identity(ClaimsPrincipal principal, IConfiguration configuration)
    {
        var subject = principal.FindFirst("sub")?.Value;
        var email = principal.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email)) return null;
        return new(
            configuration["Identity:Keycloak:ProviderId"] ?? "keycloak",
            subject,
            email,
            bool.TryParse(principal.FindFirst("email_verified")?.Value, out var verified) && verified,
            principal.FindFirst("name")?.Value
                ?? principal.FindFirst("preferred_username")?.Value
                ?? principal.Identity?.Name
                ?? email);
    }

    private static VendorUserRole BootstrapRole(ISet<string> groups, ISet<string> roles)
    {
        if (roles.Contains("vendor.viewer")) return VendorUserRole.Viewer;
        if (roles.Contains("vendor.support") || groups.Any(value => value.EndsWith("/VendorSupport", StringComparison.OrdinalIgnoreCase)))
            return VendorUserRole.Support;
        return VendorUserRole.Administrator;
    }

    private static IReadOnlyList<string> Permissions(VendorUserRole role) => role switch
    {
        VendorUserRole.Administrator => [
            "vendor.dashboard.view", "vendor.customers.view", "vendor.operations.view", "vendor.users.manage", "vendor.ai.manage"],
        VendorUserRole.Support => [
            "vendor.dashboard.view", "vendor.customers.view", "vendor.operations.view"],
        _ => ["vendor.dashboard.view", "vendor.customers.view"]
    };

    private static bool TryOptionalEnum<T>(string? value, out T? parsed) where T : struct, Enum
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!Enum.TryParse<T>(value, true, out var result) || !Enum.IsDefined(result)) return false;
        parsed = result;
        return true;
    }

    private static IEnumerable<string> Values(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        if (value.TrimStart().StartsWith('['))
        {
            JsonDocument? document = null;
            try { document = JsonDocument.Parse(value); } catch (JsonException) { }
            if (document is not null)
            {
                using (document)
                {
                    foreach (var item in document.RootElement.EnumerateArray())
                        if (item.ValueKind is JsonValueKind.String && item.GetString() is { } text) yield return text;
                }
                yield break;
            }
        }
        yield return value;
    }

    private static void AddJsonRoles(string? json, ISet<string> roles)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("roles", out var values)) return;
            foreach (var value in values.EnumerateArray())
                if (value.GetString() is { } role) roles.Add(role);
        }
        catch (JsonException) { }
    }

    private static void AddResourceRoles(string? json, ISet<string> roles)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var client in document.RootElement.EnumerateObject())
            {
                if (!client.Value.TryGetProperty("roles", out var values)) continue;
                foreach (var value in values.EnumerateArray())
                    if (value.GetString() is { } role) roles.Add(role);
            }
        }
        catch (JsonException) { }
    }

    private sealed record VendorAccess(
        Guid VendorUserId,
        string Subject,
        string DisplayName,
        VendorUserRole Role,
        IReadOnlyList<string> Permissions,
        IReadOnlyList<string> Groups,
        IReadOnlyList<string> Roles);
}
