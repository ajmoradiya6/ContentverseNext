using Contentverse.Contracts.Queues;
using Contentverse.Contracts.Services;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Capture;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Marketplace;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.UserPreferences;
using Contentverse.Modules.Viewer;
using Contentverse.Modules.Workflows;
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
        services.AddScoped<IThumbnailOperationsRepository, PostgreSqlThumbnailOperationsRepository>();
        services.AddScoped<ICaptureRepository, PostgreSqlCaptureRepository>();
        services.AddScoped<ICaptureAiJobRepository, PostgreSqlCaptureAiJobRepository>();
        services.AddScoped<ICaptureAiProviderRepository, PostgreSqlCaptureAiProviderRepository>();
        services.AddScoped<ICaptureManifestRepository, PostgreSqlCaptureManifestRepository>();
        services.AddScoped<ICaptureResumableUploadRepository, PostgreSqlCaptureResumableUploadRepository>();
        services.AddScoped<ICloudImportRepository, PostgreSqlCloudImportRepository>();
        services.AddScoped<ICaptureStagingCleanupRepository, PostgreSqlCaptureRepository>();
        services.AddScoped<ICaptureHealthAlertRepository, PostgreSqlCaptureHealthAlertRepository>();
        services.AddScoped<IAuditTrail, PostgreSqlAuditTrail>();
        services.AddScoped<IAuditTrailReader, PostgreSqlAuditTrail>();
        services.AddScoped<IServiceHeartbeatWriter, PostgreSqlServiceHealthRepository>();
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
        services.AddScoped<IDirectorySynchronizationRepository, PostgreSqlDirectorySynchronizationRepository>();
        services.AddScoped<ICanonicalIdentityAccessRepository, PostgreSqlCanonicalIdentityAccessRepository>();
        services.AddScoped<ITenantEntitlementRepository, PostgreSqlTenantEntitlementRepository>();
        services.AddScoped<ILicenseSeatRepository, PostgreSqlLicenseSeatRepository>();
        services.AddScoped<IAccessAdministrationRepository, PostgreSqlAccessAdministrationRepository>();
        services.AddScoped<ISaasAdministrationRepository, PostgreSqlSaasAdministrationRepository>();
        services.AddScoped<ISaasBillingRepository, PostgreSqlSaasBillingRepository>();
        services.AddScoped<ISaasOrganizationRepository, PostgreSqlSaasOrganizationRepository>();
        services.AddScoped<ISaasTenantProvisioner, PostgreSqlSaasTenantProvisioner>();
        services.AddScoped<IVendorAdministrationRepository, PostgreSqlVendorAdministrationRepository>();
        services.AddScoped<IVendorUserRepository, PostgreSqlVendorUserRepository>();
        services.AddScoped<IVendorServiceHealthRepository, PostgreSqlServiceHealthRepository>();
        services.AddScoped<IVendorIncidentRepository, PostgreSqlVendorIncidentRepository>();
        services.AddScoped<IVendorFeatureUsageRepository, PostgreSqlVendorFeatureUsageRepository>();
        services.AddScoped<IVendorCustomerRiskRepository, PostgreSqlVendorCustomerRiskRepository>();
        services.AddScoped<IVendorRevenueAnalyticsRepository, PostgreSqlVendorRevenueAnalyticsRepository>();
        services.AddScoped<IVendorCapacityForecastRepository, PostgreSqlVendorCapacityForecastRepository>();
        services.AddScoped<IVendorAlertRepository, PostgreSqlVendorAlertRepository>();
        services.AddScoped<IServiceHeartbeatWriter, PostgreSqlServiceHealthRepository>();
        services.AddScoped<ILicenseAuthorizationDecisionRepository, PostgreSqlLicenseAuthorizationDecisionRepository>();
        services.AddScoped<ILicenseSeatService, LicenseSeatService>();
        services.AddScoped<IMarketplaceRepository, PostgreSqlMarketplaceRepository>();
        services.AddScoped<IAuditTrail, PostgreSqlAuditTrail>();
        services.AddScoped<IAuditTrailReader, PostgreSqlAuditTrail>();
        services.AddScoped<IDocumentRepository, PostgreSqlDocumentRepository>();
        services.AddScoped<IDocumentCollaborationRepository, PostgreSqlDocumentCollaborationRepository>();
        services.AddScoped<IDocumentAccessPolicy, PostgreSqlDocumentAccessPolicy>();
        services.AddScoped<IContentThumbnailArtifactRepository, PostgreSqlDocumentRepository>();
        services.AddScoped<IAdvancedSearchRepository, PostgreSqlAdvancedSearchRepository>();
        services.AddScoped<IDocumentFullTextRepository, PostgreSqlDocumentFullTextRepository>();
        services.AddScoped<IDocumentSemanticIndexRepository, PostgreSqlDocumentSemanticIndexRepository>();
        services.AddScoped<IRepositoryWorkspaceRepository, PostgreSqlRepositoryWorkspaceRepository>();
        services.AddScoped<IRepositoryPermissionRepository, PostgreSqlRepositoryPermissionRepository>();
        services.AddScoped<IRepositoryAccessGovernanceRepository, PostgreSqlRepositoryAccessGovernanceRepository>();
        services.AddScoped<IRepositoryApprovalDelegationRepository, PostgreSqlRepositoryApprovalDelegationRepository>();
        services.AddScoped<IRepositoryAccessCertificationRepository, PostgreSqlRepositoryAccessCertificationRepository>();
        services.AddScoped<IRepositoryAccessRiskRepository, PostgreSqlRepositoryAccessRiskRepository>();
        services.AddScoped<IAssistantConversationRepository, PostgreSqlAssistantConversationRepository>();
        services.AddScoped<IViewerRoutingDecisionRepository, PostgreSqlViewerRoutingDecisionRepository>();
        services.AddScoped<IDocumentFormatPolicyRepository, PostgreSqlDocumentFormatPolicyRepository>();
        services.AddScoped<IDocumentJobQueue, PostgreSqlDocumentJobQueue>();
        services.AddScoped<IThumbnailOperationsRepository, PostgreSqlThumbnailOperationsRepository>();
        services.AddScoped<ICaptureRepository, PostgreSqlCaptureRepository>();
        services.AddScoped<ICaptureAiJobRepository, PostgreSqlCaptureAiJobRepository>();
        services.AddScoped<ICaptureAiProviderRepository, PostgreSqlCaptureAiProviderRepository>();
        services.AddScoped<ICaptureManifestRepository, PostgreSqlCaptureManifestRepository>();
        services.AddScoped<ICaptureResumableUploadRepository, PostgreSqlCaptureResumableUploadRepository>();
        services.AddScoped<ICloudImportRepository, PostgreSqlCloudImportRepository>();
        services.AddScoped<ICaptureStagingCleanupRepository, PostgreSqlCaptureRepository>();
        services.AddScoped<ICaptureHealthAlertRepository, PostgreSqlCaptureHealthAlertRepository>();
        services.AddScoped<ILicenseVerifier, PostgreSqlLicenseVerifier>();
        services.AddScoped<ILicenseImportService, PostgreSqlLicenseImportService>();
        services.AddScoped<IRoomRepository, PostgreSqlRoomRepository>();
        services.AddScoped<IDocumentTypeRepository, PostgreSqlDocumentTypeRepository>();
        services.AddScoped<IFormRepository, PostgreSqlFormRepository>();
        services.AddScoped<IFormBrandingRepository, PostgreSqlFormBrandingRepository>();
        services.AddScoped<IFormCustomHostRepository, PostgreSqlFormCustomHostRepository>();
        services.AddScoped<IFormOperationsRepository, PostgreSqlFormOperationsRepository>();
        services.AddScoped<IFormInvitationRepository, PostgreSqlFormInvitationRepository>();
        services.AddScoped<IPublicFormRepository, PostgreSqlPublicFormRepository>();
        services.AddScoped<IWorkflowRepository, PostgreSqlWorkflowRepository>();
        services.AddScoped<IWorkflowRuntimeRepository, PostgreSqlWorkflowRuntimeRepository>();
        services.AddScoped<IUnifiedDocumentWorkflowRepository, PostgreSqlUnifiedDocumentWorkflowRepository>();
        services.AddScoped<IWorkflowIntegrationJobQueue, PostgreSqlWorkflowIntegrationJobQueue>();
        services.AddScoped<IWorkflowGenerationJobQueue, PostgreSqlWorkflowGenerationJobQueue>();
        services.AddScoped<IUserSignatureProfileRepository, PostgreSqlUserSignatureProfileRepository>();
        services.AddScoped<IDeploymentRepository, PostgreSqlDeploymentRepository>();
        services.AddScoped<ISecretReferenceRepository, PostgreSqlSecretReferenceRepository>();
        services.AddScoped<IIntegrationConnectionRepository, PostgreSqlIntegrationConnectionRepository>();
        services.AddScoped<IInsuranceConnectorCertificationRepository, PostgreSqlInsuranceConnectorCertificationRepository>();
        services.AddScoped<IInsuranceConnectorConformanceSessionRepository, PostgreSqlInsuranceConnectorConformanceSessionRepository>();
        services.AddScoped<IInsuranceClaimDecisionRepository, PostgreSqlInsuranceClaimDecisionRepository>();
        services.AddScoped<IIntegrationExecutionRepository, PostgreSqlIntegrationExecutionRepository>();
        services.AddScoped<IExternalSignatureRepository, PostgreSqlExternalSignatureRepository>();
        services.AddScoped<ISalesforceDocumentLinkRepository, PostgreSqlSalesforceDocumentLinkRepository>();
        services.AddScoped<IHubSpotDocumentLinkRepository, PostgreSqlHubSpotDocumentLinkRepository>();
        services.AddScoped<IHubSpotWebhookEventRepository, PostgreSqlHubSpotWebhookEventRepository>();
        services.AddScoped<IQuickBooksBillLinkRepository, PostgreSqlQuickBooksBillLinkRepository>();
        services.AddScoped<IBusinessCentralInvoiceLinkRepository, PostgreSqlBusinessCentralInvoiceLinkRepository>();
        services.AddScoped<INetSuiteVendorBillLinkRepository, PostgreSqlNetSuiteVendorBillLinkRepository>();
        services.AddScoped<IXeroBillLinkRepository, PostgreSqlXeroBillLinkRepository>();
        services.AddScoped<ISageIntacctBillLinkRepository, PostgreSqlSageIntacctBillLinkRepository>();
        services.AddScoped<ISapDocumentLinkRepository, PostgreSqlSapDocumentLinkRepository>();
        services.AddSingleton<IEmailNotificationQueue, PostgreSqlEmailNotificationQueue>();
        services.AddSingleton<ISmsNotificationQueue, PostgreSqlSmsNotificationQueue>();
        services.AddScoped<IUserNotificationRepository, PostgreSqlUserNotificationRepository>();
        services.AddScoped<IUserNotificationPublisher, PostgreSqlUserNotificationPublisher>();
        services.AddSingleton<CredentialEncryption>();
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
