using System.Security.Claims;
using System.Text.Json;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;

namespace Contentverse.Modules.Identity;

public sealed class KeycloakIdentityResolver(
    ClaimsPrincipal principal,
    string providerId,
    IReadOnlyDictionary<string, IReadOnlySet<string>> roleMappings) : IIdentityResolver
{
    public ValueTask<IdentityResolutionResult> ResolveCurrentUserAsync(
        TenantContext tenant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        if (principal.Identity?.IsAuthenticated != true)
        {
            return ValueTask.FromResult(
                IdentityResolutionResult.Anonymous("Authenticated Keycloak principal was not found."));
        }

        var subject = GetRequiredClaim("sub", ClaimTypes.NameIdentifier);
        var username = GetFirstClaim("preferred_username", ClaimTypes.Name, "name") ?? subject;
        var email = GetRequiredClaim("email", ClaimTypes.Email);
        var emailVerified = bool.TryParse(
            GetFirstClaim("email_verified"),
            out var parsedEmailVerified)
            && parsedEmailVerified;
        if (tenant.DeploymentMode is DeploymentMode.Saas && !emailVerified)
        {
            throw new IdentityEmailVerificationRequiredException();
        }
        var displayName = GetFirstClaim("name") ?? username;
        var groups = ResolveGroups();
        var roles = MapRoles(groups);

        var user = new ApplicationUser(
            UserId: subject,
            TenantId: tenant.TenantId,
            DisplayName: displayName,
            Email: email,
            IsActive: true,
            Roles: roles,
            ExternalGroups: groups,
            ExternalIdentities: new HashSet<ExternalIdentity>
            {
                new(
                    ProviderId: providerId,
                    Subject: subject,
                    UserPrincipalName: username,
                    Email: email)
            })
        {
            EmailVerified = emailVerified
        };

        return ValueTask.FromResult(IdentityResolutionResult.Authenticated(user));
    }

    private string GetRequiredClaim(params string[] claimTypes)
    {
        return GetFirstClaim(claimTypes)
            ?? throw new InvalidOperationException(
                $"Required Keycloak claim '{string.Join("' or '", claimTypes)}' was not provided.");
    }

    private string? GetFirstClaim(params string[] claimTypes)
    {
        foreach (var claimType in claimTypes)
        {
            var value = principal.FindFirst(claimType)?.Value;

            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private IReadOnlySet<string> ResolveGroups()
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var claim in principal.FindAll("groups"))
        {
            groups.Add(claim.Value);
        }

        AddRealmRoles(groups);
        AddResourceRoles(groups);

        return groups;
    }

    private void AddRealmRoles(HashSet<string> groups)
    {
        var realmAccess = principal.FindFirst("realm_access")?.Value;

        if (string.IsNullOrWhiteSpace(realmAccess))
        {
            return;
        }

        using var document = JsonDocument.Parse(realmAccess);

        if (!document.RootElement.TryGetProperty("roles", out var rolesElement))
        {
            return;
        }

        foreach (var role in rolesElement.EnumerateArray())
        {
            groups.Add($"realm:{role.GetString()}");
        }
    }

    private void AddResourceRoles(HashSet<string> groups)
    {
        var resourceAccess = principal.FindFirst("resource_access")?.Value;

        if (string.IsNullOrWhiteSpace(resourceAccess))
        {
            return;
        }

        using var document = JsonDocument.Parse(resourceAccess);

        foreach (var clientProperty in document.RootElement.EnumerateObject())
        {
            if (!clientProperty.Value.TryGetProperty("roles", out var rolesElement))
            {
                continue;
            }

            foreach (var role in rolesElement.EnumerateArray())
            {
                groups.Add($"client:{clientProperty.Name}:{role.GetString()}");
            }
        }
    }

    private IReadOnlySet<string> MapRoles(IReadOnlySet<string> externalGroups)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var externalGroup in externalGroups)
        {
            if (!roleMappings.TryGetValue(externalGroup, out var mappedRoles))
            {
                continue;
            }

            foreach (var role in mappedRoles)
            {
                roles.Add(role);
            }
        }

        return roles;
    }

}

public sealed class IdentityEmailVerificationRequiredException()
    : InvalidOperationException(
        "A verified email address is required to access a SaaS tenant.");
