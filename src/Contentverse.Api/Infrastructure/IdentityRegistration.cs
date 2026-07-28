using Contentverse.Modules.Identity;

namespace Contentverse.Api.Infrastructure;

public static class IdentityRegistration
{
    public static IServiceCollection AddContentverseIdentity(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var mode = configuration["Identity:Mode"];
        if (!string.Equals(mode, "Keycloak", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Contentverse identity mode must be Keycloak. Configure Identity:Mode as Keycloak.");
        }

        var providerId = configuration["Identity:Keycloak:ProviderId"] ?? "keycloak";
        var roleMappings = ReadRoleMappings(configuration.GetSection("Identity:Keycloak:RoleMappings"));

        services.AddScoped<IIdentityResolver>(serviceProvider =>
        {
            var httpContextAccessor = serviceProvider.GetRequiredService<IHttpContextAccessor>();
            var principal = httpContextAccessor.HttpContext?.User
                ?? throw new InvalidOperationException("HTTP user principal was not available.");

            return WrapCanonicalIdentity(
                serviceProvider,
                new KeycloakIdentityResolver(principal, providerId, roleMappings));
        });

        return services;
    }

    private static IIdentityResolver WrapCanonicalIdentity(
        IServiceProvider serviceProvider,
        IIdentityResolver externalIdentityResolver)
    {
        var accessRepository = serviceProvider.GetService<ICanonicalIdentityAccessRepository>();
        return accessRepository is null
            ? externalIdentityResolver
            : new CanonicalIdentityResolver(externalIdentityResolver, accessRepository);
    }

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> ReadRoleMappings(
        IConfigurationSection section)
    {
        var mappings = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var groupSection in section.GetChildren())
        {
            var roles = groupSection
                .Get<string[]>()
                ?.Where(role => !string.IsNullOrWhiteSpace(role))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (roles is { Count: > 0 })
            {
                mappings[groupSection.Key] = roles;
            }
        }

        return mappings;
    }
}
