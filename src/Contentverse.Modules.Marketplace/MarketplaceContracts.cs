namespace Contentverse.Modules.Marketplace;

public interface IMarketplacePackCatalog
{
    IReadOnlyList<MarketplacePackDefinition> List();
    MarketplacePackDefinition? Find(string packCode, string? version = null);
}

public interface IMarketplaceRepository
{
    ValueTask<IReadOnlyList<MarketplacePackInstallation>> ListInstallationsAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<MarketplacePackInstallation?> FindInstallationAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default);

    ValueTask<MarketplacePackInstallation?> FindCurrentInstallationAsync(
        string tenantId,
        string packCode,
        CancellationToken cancellationToken = default);

    ValueTask<MarketplacePackInstallation> InstallAsync(
        InstallMarketplacePackCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<MarketplacePackInstallation> ConfigureAsync(
        ConfigureMarketplacePackCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<MarketplacePackInstallation> UpdateAsync(
        UpdateMarketplacePackCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<MarketplacePackInstallation> ArchiveAsync(
        string tenantId,
        Guid installationId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default);

    ValueTask RecordCreatedWorkflowAsync(
        MarketplaceInstalledWorkflow workflow,
        string actorUserId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<MarketplaceInstalledWorkflow>> ListCreatedWorkflowsAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default);

    ValueTask RecordCreatedDocumentTypeAsync(
        MarketplaceInstalledDocumentType documentType,
        string actorUserId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<MarketplaceInstalledDocumentType>> ListCreatedDocumentTypesAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<MarketplaceInstalledNotificationTemplate>> ProvisionNotificationTemplatesAsync(
        ProvisionMarketplaceNotificationTemplatesCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<MarketplaceInstalledNotificationTemplate>> ListCreatedNotificationTemplatesAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default);
}
