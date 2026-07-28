using Contentverse.Contracts.Queues;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.UserPreferences;
using Contentverse.Modules.Viewer;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public static class PostgreSqlRegistration
{
    public static IServiceCollection AddContentverseDocumentJobQueue(this IServiceCollection services, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("PostgreSQL connection string is not configured.");
        services.AddSingleton(NpgsqlDataSource.Create(connectionString));
        services.AddScoped<IDocumentJobQueue, PostgreSqlDocumentJobQueue>();
        services.AddScoped<IAuditTrail, PostgreSqlAuditTrail>();
        services.AddScoped<IAuditTrailReader, PostgreSqlAuditTrail>();
        return services;
    }

    public static IServiceCollection AddContentversePostgreSql(
        this IServiceCollection services,
        string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("PostgreSQL connection string is not configured.");
        }

        services.AddSingleton(NpgsqlDataSource.Create(connectionString));
        services.AddScoped<ITenantRepository, PostgreSqlTenantRepository>();
        services.AddScoped<IIdentityProviderRepository, PostgreSqlIdentityProviderRepository>();
        services.AddScoped<ICanonicalIdentityAccessRepository, PostgreSqlCanonicalIdentityAccessRepository>();
        services.AddScoped<ITenantEntitlementRepository, PostgreSqlTenantEntitlementRepository>();
        services.AddScoped<ILicenseSeatRepository, PostgreSqlLicenseSeatRepository>();
        services.AddScoped<IAccessAdministrationRepository, PostgreSqlAccessAdministrationRepository>();
        services.AddScoped<ISaasAdministrationRepository, PostgreSqlSaasAdministrationRepository>();
        services.AddScoped<ISaasBillingRepository, PostgreSqlSaasBillingRepository>();
        services.AddScoped<ISaasOrganizationRepository, PostgreSqlSaasOrganizationRepository>();
        services.AddScoped<ISaasTenantProvisioner, PostgreSqlSaasTenantProvisioner>();
        services.AddScoped<ILicenseAuthorizationDecisionRepository, PostgreSqlLicenseAuthorizationDecisionRepository>();
        services.AddScoped<ILicenseSeatService, LicenseSeatService>();
        services.AddScoped<IAuditTrail, PostgreSqlAuditTrail>();
        services.AddScoped<IAuditTrailReader, PostgreSqlAuditTrail>();
        services.AddScoped<IDocumentRepository, PostgreSqlDocumentRepository>();
        services.AddScoped<IViewerRoutingDecisionRepository, PostgreSqlViewerRoutingDecisionRepository>();
        services.AddScoped<IDocumentJobQueue, PostgreSqlDocumentJobQueue>();
        services.AddScoped<ILicenseVerifier, PostgreSqlLicenseVerifier>();
        services.AddScoped<ILicenseImportService, PostgreSqlLicenseImportService>();
        services.AddScoped<IRoomRepository, PostgreSqlRoomRepository>();
        services.AddScoped<IDeploymentRepository, PostgreSqlDeploymentRepository>();
        services.AddScoped<ISecretReferenceRepository, PostgreSqlSecretReferenceRepository>();
        services.AddSingleton<IEmailNotificationQueue, PostgreSqlEmailNotificationQueue>();
        services.AddSingleton<ISecretValueResolver, PostgreSqlSecretValueResolver>();
        services.AddSingleton<PostgreSqlConfigurationChangeSubscription>();
        services.AddSingleton<IConfigurationRepository, PostgreSqlConfigurationRepository>();
        services.AddSingleton<IUserPreferenceRepository, PostgreSqlUserPreferenceRepository>();
        services.AddSingleton<IUserPreferenceResolver>(provider =>
            new CachingUserPreferenceResolver(
                provider.GetRequiredService<IUserPreferenceRepository>(),
                TimeSpan.FromSeconds(30)));
        services.AddScoped<IEmailProfileRepository, PostgreSqlEmailProfileRepository>();
        services.AddSingleton<IConfigurationResolver>(provider =>
            new CachingConfigurationResolver(
                provider.GetRequiredService<IConfigurationRepository>(),
                TimeSpan.FromSeconds(30)));

        return services;
    }
}
