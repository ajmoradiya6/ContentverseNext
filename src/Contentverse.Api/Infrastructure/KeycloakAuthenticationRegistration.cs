using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Contentverse.Api.Infrastructure;

public static class KeycloakAuthenticationRegistration
{
    public static IServiceCollection AddKeycloakAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var mode = configuration["Identity:Mode"];

        if (!string.Equals(mode, "Keycloak", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Contentverse identity mode must be Keycloak. Configure Identity:Mode as Keycloak.");
        }

        var authority = configuration["Identity:Keycloak:Authority"]
            ?? throw new InvalidOperationException("Identity:Keycloak:Authority is required.");
        var audience = configuration["Identity:Keycloak:Audience"]
            ?? throw new InvalidOperationException("Identity:Keycloak:Audience is required.");
        var requireHttpsMetadata = configuration.GetValue("Identity:Keycloak:RequireHttpsMetadata", true);

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = authority;
                options.Audience = audience;
                options.RequireHttpsMetadata = requireHttpsMetadata;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    NameClaimType = "preferred_username",
                    RoleClaimType = "groups"
                };
            });

        services.AddAuthorization();

        return services;
    }
}
