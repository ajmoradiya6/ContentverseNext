using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Marketplace;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace Contentverse.Api;

internal static class MarketplaceEndpoints
{
    public static void MapMarketplaceEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/marketplace")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/packs", async (
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installations = await repository.ListInstallationsAsync(tenant.Current.TenantId, ct);
            var current = installations.Where(value => value.Status != MarketplaceInstallationStatus.Archived)
                .ToDictionary(value => value.PackCode, StringComparer.OrdinalIgnoreCase);
            return Results.Ok(catalog.List().Select(pack => Summary(pack, current.GetValueOrDefault(pack.PackCode))));
        });

        group.MapGet("/packs/{packCode}", async (
            string packCode,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var pack = catalog.Find(packCode);
            if (pack is null) return Results.NotFound();
            var installation = await repository.FindCurrentInstallationAsync(
                tenant.Current.TenantId, pack.PackCode, ct);
            return Results.Ok(new { pack, installation });
        });

        group.MapGet("/packs/{packCode}/setup-preview", async (
            string packCode,
            string? version,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var pack = catalog.Find(packCode, version);
            return pack is null
                ? Results.NotFound()
                : Results.Ok(MarketplaceSetupPlanBuilder.Preview(pack));
        });

        group.MapGet("/packs/{packCode}/compatible-connections", async (
            string packCode, string? version,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IIntegrationConnectionRepository connections,
            [FromServices] IInsuranceConnectorCertificationRepository adapters,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var pack = catalog.Find(packCode, version);
            if (pack is null) return Results.NotFound();
            var tenantConnections = await connections.ListAsync(tenant.Current.TenantId, ct);
            var assessments = (await adapters.AssessComplianceAsync(
                    tenant.Current.TenantId, ct))
                .GroupBy(value => value.ConnectionId)
                .ToDictionary(value => value.Key, value => value.First());
            var sensitiveFields = pack.DocumentTypes.SelectMany(value => value.Fields)
                .Where(value => value.IsSensitive).Select(value => value.FieldKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Results.Ok(pack.ConnectionSlots.SelectMany(slot => tenantConnections.Select(connection =>
            {
                var issues = ConnectionIssues(slot, connection, sensitiveFields,
                    assessments.GetValueOrDefault(connection.ConnectionId));
                return new MarketplaceConnectionCompatibility(slot.SlotKey,
                    connection.ConnectionId, connection.DisplayName, connection.ProviderCode,
                    issues.Count == 0, issues,
                    connection.ProviderCode.Equals(ReferenceInsuranceSandboxSettings.ProviderCode,
                        StringComparison.OrdinalIgnoreCase));
            })));
        });

        group.MapGet("/installations", async (
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListInstallationsAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/resources/generation-templates", async (
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IFormRepository forms,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var templates = await forms.ListTemplatesAsync(tenant.Current.TenantId, ct);
            return Results.Ok(templates.Where(value => value.HasPdfTemplate).Select(value => new
            {
                resourceId = value.TemplateId,
                value.Name,
                value.Description,
                kind = MarketplaceResourceKind.GenerationTemplate
            }));
        });

        group.MapGet("/installations/{installationId:guid}", async (
            Guid installationId,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await repository.FindInstallationAsync(
                tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            var pack = catalog.Find(installation.PackCode, installation.InstalledVersion);
            if (pack is null)
                return Results.Json(new { error = "MarketplacePackVersionUnavailable",
                    message = "The exact installed Marketplace pack version is unavailable." }, statusCode: 409);
            var workflows = await repository.ListCreatedWorkflowsAsync(
                tenant.Current.TenantId, installationId, ct);
            var documentTypes = await repository.ListCreatedDocumentTypesAsync(
                tenant.Current.TenantId, installationId, ct);
            var notificationTemplates = await repository.ListCreatedNotificationTemplatesAsync(
                tenant.Current.TenantId, installationId, ct);
            var latestPack = catalog.Find(installation.PackCode);
            return Results.Ok(new { installation, pack, latestPack, workflows, documentTypes, notificationTemplates,
                updateAvailable = latestPack is not null
                    && !string.Equals(latestPack.Version, installation.InstalledVersion, StringComparison.Ordinal) });
        });

        group.MapGet("/installations/{installationId:guid}/setup-plan", async (
            Guid installationId,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await repository.FindInstallationAsync(
                tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            var pack = catalog.Find(installation.PackCode, installation.InstalledVersion);
            if (pack is null) return Results.NotFound();
            var workflows = await repository.ListCreatedWorkflowsAsync(
                tenant.Current.TenantId, installationId, ct);
            var documentTypes = await repository.ListCreatedDocumentTypesAsync(
                tenant.Current.TenantId, installationId, ct);
            var notifications = await repository.ListCreatedNotificationTemplatesAsync(
                tenant.Current.TenantId, installationId, ct);
            return Results.Ok(MarketplaceSetupPlanBuilder.Build(pack, installation,
                documentTypes.Count, notifications.Count, workflows.Count));
        });

        group.MapGet("/installations/{installationId:guid}/update-preview", async (
            Guid installationId,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await repository.FindInstallationAsync(
                tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            var installedPack = catalog.Find(installation.PackCode, installation.InstalledVersion)
                ?? throw new MarketplaceValidationException("MarketplacePackVersionUnavailable",
                    "The installed Marketplace pack version is unavailable for comparison.");
            var targetPack = catalog.Find(installation.PackCode)
                ?? throw new MarketplaceValidationException("MarketplacePackUnavailable",
                    "The Marketplace pack is unavailable.");
            var workflows = await repository.ListCreatedWorkflowsAsync(
                tenant.Current.TenantId, installationId, ct);
            var documentTypes = await repository.ListCreatedDocumentTypesAsync(
                tenant.Current.TenantId, installationId, ct);
            var notificationTemplates = await repository.ListCreatedNotificationTemplatesAsync(
                tenant.Current.TenantId, installationId, ct);
            return Results.Ok(UpdatePreview(installation, installedPack, targetPack,
                workflows.Count, documentTypes.Count, notificationTemplates.Count));
        });

        group.MapPost("/packs/{packCode}/install", async (
            string packCode,
            [FromBody] InstallMarketplacePackRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            [FromServices] IDocumentTypeRepository documentTypes,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var pack = catalog.Find(packCode, request.Version);
            if (pack is null) return Results.NotFound();
            MarketplacePackValidator.EnsureValid(pack);
            if (!string.Equals(pack.ManifestSha256, request.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "MarketplaceManifestConfirmationMismatch",
                    message = "Refresh the Marketplace pack and confirm its current manifest identity before installing." });
            var current = await repository.FindCurrentInstallationAsync(
                tenant.Current.TenantId, pack.PackCode, ct);
            if (current is not null) return Results.Ok(current);
            var existingDocumentTypes = await documentTypes.ListAsync(tenant.Current.TenantId, ct);
            var conflict = pack.DocumentTypes.FirstOrDefault(template => existingDocumentTypes.Any(value =>
                string.Equals(value.TypeCode, DocumentTypeDefinitionValidator.NormalizeCode(template.TypeCode),
                    StringComparison.OrdinalIgnoreCase)));
            if (conflict is not null)
                throw new MarketplaceValidationException("MarketplaceDocumentTypeCodeConflict",
                    $"Document Type code '{conflict.TypeCode}' is already in use. Rename or archive the conflicting definition before installing this pack.");
            var installed = await repository.InstallAsync(new(
                tenant.Current.TenantId, pack.PackCode, pack.Version, pack.ManifestSha256,
                admin.User.UserId), ct);
            var createdDocumentTypes = new List<DocumentTypeDefinition>();
            try
            {
                foreach (var template in pack.DocumentTypes)
                {
                    var saved = await documentTypes.SaveDraftAsync(ToDocumentTypeCommand(
                        tenant.Current.TenantId, template, admin.User.UserId), ct);
                    createdDocumentTypes.Add(saved);
                    await repository.RecordCreatedDocumentTypeAsync(new(
                        tenant.Current.TenantId, saved.DocumentTypeId, installed.InstallationId,
                        pack.PackCode, pack.Version, template.TemplateKey, pack.ManifestSha256, false),
                        admin.User.UserId, ct);
                }
                await repository.ProvisionNotificationTemplatesAsync(new(
                    tenant.Current.TenantId, installed.InstallationId, pack.PackCode, pack.Version,
                    pack.ManifestSha256, pack.NotificationTemplates, admin.User.UserId), ct);
            }
            catch
            {
                foreach (var created in createdDocumentTypes.AsEnumerable().Reverse())
                {
                    try
                    {
                        await documentTypes.ArchiveAsync(tenant.Current.TenantId, created.DocumentTypeId,
                            created.RowVersion, admin.User.UserId, CancellationToken.None);
                    }
                    catch { /* Preserve the provisioning failure; archived pack provenance remains auditable. */ }
                }
                try
                {
                    var latest = await repository.FindInstallationAsync(
                        tenant.Current.TenantId, installed.InstallationId, CancellationToken.None);
                    if (latest is not null)
                        await repository.ArchiveAsync(tenant.Current.TenantId, latest.InstallationId,
                            latest.RowVersion, admin.User.UserId, CancellationToken.None);
                }
                catch { /* Preserve the original provisioning failure. */ }
                throw;
            }
            return Results.Created($"/admin/marketplace/installations/{installed.InstallationId}", installed);
        });

        group.MapPut("/installations/{installationId:guid}/configuration", async (
            Guid installationId,
            [FromBody] ConfigureMarketplacePackRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            [FromServices] IIntegrationConnectionRepository connections,
            [FromServices] IInsuranceConnectorCertificationRepository adapters,
            [FromServices] IFormRepository forms,
            [FromServices] ISaasAdministrationRepository administration,
            [FromServices] IRepositoryPermissionRepository repositoryPermissions,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await repository.FindInstallationAsync(tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            var pack = catalog.Find(installation.PackCode, installation.InstalledVersion)
                ?? throw new MarketplaceValidationException("MarketplacePackVersionUnavailable",
                    "The exact installed Marketplace pack version is unavailable.");
            await repository.ProvisionNotificationTemplatesAsync(new(
                tenant.Current.TenantId, installation.InstallationId, pack.PackCode, pack.Version,
                pack.ManifestSha256, pack.NotificationTemplates, admin.User.UserId), ct);
            var validation = await ValidateConfigurationAsync(
                tenant.Current.TenantId, pack, request.ConnectionBindings ?? new Dictionary<string, Guid>(),
                request.RoleBindings ?? new Dictionary<string, string>(),
                request.ResourceBindings ?? new Dictionary<string, Guid>(), connections, adapters, forms,
                administration, repositoryPermissions, false, ct);
            if (validation.Errors.Count > 0)
                return Results.BadRequest(new { error = "MarketplaceConfigurationInvalid", errors = validation.Errors });
            var saved = await repository.ConfigureAsync(new(
                tenant.Current.TenantId, installationId, request.RowVersion,
                request.ConnectionBindings ?? new Dictionary<string, Guid>(),
                request.RoleBindings ?? new Dictionary<string, string>(),
                request.ResourceBindings ?? new Dictionary<string, Guid>(), validation.Ready,
                admin.User.UserId), ct);
            return Results.Ok(new { installation = saved, isReady = validation.Ready, issues = validation.Issues });
        });

        group.MapPost("/installations/{installationId:guid}/update", async (
            Guid installationId,
            [FromBody] UpdateMarketplacePackRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository repository,
            [FromServices] IIntegrationConnectionRepository connections,
            [FromServices] IInsuranceConnectorCertificationRepository adapters,
            [FromServices] IFormRepository forms,
            [FromServices] IDocumentTypeRepository documentTypes,
            [FromServices] ISaasAdministrationRepository administration,
            [FromServices] IRepositoryPermissionRepository repositoryPermissions,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await repository.FindInstallationAsync(
                tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            var installedPack = catalog.Find(installation.PackCode, installation.InstalledVersion)
                ?? throw new MarketplaceValidationException("MarketplacePackVersionUnavailable",
                    "The installed Marketplace pack version is unavailable for comparison.");
            var targetPack = catalog.Find(installation.PackCode, request.TargetVersion);
            if (targetPack is null) return Results.NotFound();
            MarketplacePackValidator.EnsureValid(targetPack);
            if (!string.Equals(targetPack.ManifestSha256, request.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new MarketplaceValidationException("MarketplaceManifestConfirmationMismatch",
                    "Refresh the update review and confirm its current manifest identity.");
            if (!IsNewerVersion(targetPack.Version, installedPack.Version))
                throw new MarketplaceValidationException("MarketplaceUpdateNotNewer",
                    "Marketplace packs can only move forward to a newer immutable version.");

            var validation = await ValidateConfigurationAsync(tenant.Current.TenantId, targetPack,
                installation.ConnectionBindings, installation.RoleBindings,
                installation.ResourceBindings, connections, adapters, forms,
                administration, repositoryPermissions, true, ct);
            if (validation.Errors.Count > 0)
                return Results.BadRequest(new { error = "MarketplaceConfigurationInvalid",
                    errors = validation.Errors });

            var preview = UpdatePreview(installation, installedPack, targetPack,
                (await repository.ListCreatedWorkflowsAsync(tenant.Current.TenantId, installationId, ct)).Count,
                (await repository.ListCreatedDocumentTypesAsync(tenant.Current.TenantId, installationId, ct)).Count,
                (await repository.ListCreatedNotificationTemplatesAsync(tenant.Current.TenantId, installationId, ct)).Count);
            var addedDocumentTypes = targetPack.DocumentTypes.Where(value =>
                preview.AddedDocumentTypeTemplates.Contains(value.TemplateKey, StringComparer.OrdinalIgnoreCase)).ToArray();
            var existingDefinitions = await documentTypes.ListAsync(tenant.Current.TenantId, ct);
            var conflict = addedDocumentTypes.FirstOrDefault(template => existingDefinitions.Any(value =>
                string.Equals(value.TypeCode, DocumentTypeDefinitionValidator.NormalizeCode(template.TypeCode),
                    StringComparison.OrdinalIgnoreCase)));
            if (conflict is not null)
                throw new MarketplaceValidationException("MarketplaceDocumentTypeCodeConflict",
                    $"Document Type code '{conflict.TypeCode}' is already in use. Resolve it before applying this update.");

            var updated = await repository.UpdateAsync(new(
                tenant.Current.TenantId, installationId, request.RowVersion, targetPack.Version,
                targetPack.ManifestSha256, validation.Ready, admin.User.UserId), ct);
            var createdDocumentTypes = new List<DocumentTypeDefinition>();
            try
            {
                foreach (var template in addedDocumentTypes)
                {
                    var saved = await documentTypes.SaveDraftAsync(ToDocumentTypeCommand(
                        tenant.Current.TenantId, template, admin.User.UserId), ct);
                    createdDocumentTypes.Add(saved);
                    await repository.RecordCreatedDocumentTypeAsync(new(
                        tenant.Current.TenantId, saved.DocumentTypeId, installationId,
                        targetPack.PackCode, targetPack.Version, template.TemplateKey,
                        targetPack.ManifestSha256, false), admin.User.UserId, ct);
                }
                await repository.ProvisionNotificationTemplatesAsync(new(
                    tenant.Current.TenantId, installationId, targetPack.PackCode, targetPack.Version,
                    targetPack.ManifestSha256, targetPack.NotificationTemplates, admin.User.UserId), ct);
            }
            catch
            {
                foreach (var created in createdDocumentTypes.AsEnumerable().Reverse())
                {
                    try
                    {
                        await documentTypes.ArchiveAsync(tenant.Current.TenantId, created.DocumentTypeId,
                            created.RowVersion, admin.User.UserId, CancellationToken.None);
                    }
                    catch { /* Keep the update failure authoritative. */ }
                }
                try
                {
                    await repository.ConfigureAsync(new(tenant.Current.TenantId, installationId,
                        updated.RowVersion, updated.ConnectionBindings, updated.RoleBindings,
                        updated.ResourceBindings, false,
                        admin.User.UserId), CancellationToken.None);
                }
                catch { /* The installation remains auditable and can be repaired by retry. */ }
                throw;
            }
            return Results.Ok(new { installation = updated, preview,
                configurationIssues = validation.Issues,
                preservedAssets = preview.PreservedWorkflowCount + preview.PreservedDocumentTypeCount
                    + preview.PreservedNotificationTemplateCount });
        });

        group.MapPost("/installations/{installationId:guid}/workflows", async (
            Guid installationId,
            [FromBody] CreateMarketplaceWorkflowRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplacePackCatalog catalog,
            [FromServices] IMarketplaceRepository marketplace,
            [FromServices] IWorkflowRepository workflows,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await marketplace.FindInstallationAsync(tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            if (installation.Status == MarketplaceInstallationStatus.Archived)
                throw new MarketplaceValidationException("MarketplaceInstallationArchived",
                    "Archived Marketplace packs cannot create new Workflows.");
            if (installation.Status == MarketplaceInstallationStatus.SetupRequired)
                throw new MarketplaceValidationException("MarketplaceConfigurationRequired",
                    "Complete the required Marketplace pack configuration before creating Workflows.");
            var pack = catalog.Find(installation.PackCode, installation.InstalledVersion)
                ?? throw new MarketplaceValidationException("MarketplacePackVersionUnavailable",
                    "The exact installed Marketplace pack version is unavailable.");
            var template = pack.WorkflowTemplates.FirstOrDefault(value =>
                string.Equals(value.TemplateKey, request.TemplateKey, StringComparison.OrdinalIgnoreCase));
            if (template is null) return Results.NotFound();
            var graph = InstantiateGraph(template.Graph, installation);
            var saved = await workflows.SaveDraftAsync(new(
                null, tenant.Current.TenantId, request.WorkflowCode, request.Name,
                request.Description ?? template.Description, WorkflowRoomScope.AllRooms, [], graph,
                null, admin.User.UserId), ct);
            try
            {
                await marketplace.RecordCreatedWorkflowAsync(new(
                    tenant.Current.TenantId, saved.WorkflowId, installationId, pack.PackCode,
                    pack.Version, template.TemplateKey, pack.ManifestSha256, false), admin.User.UserId, ct);
            }
            catch
            {
                // A Marketplace-created draft must never remain usable without provenance.
                // Archiving is a compensating safeguard until workflow and Marketplace
                // persistence share a single unit of work.
                await workflows.ArchiveAsync(tenant.Current.TenantId, saved.WorkflowId,
                    saved.RowVersion, admin.User.UserId, ct);
                throw;
            }
            return Results.Created($"/admin/workflows/{saved.WorkflowId}", new { workflow = saved,
                source = new { pack.PackCode, pack.Version, template.TemplateKey } });
        });

        group.MapPost("/installations/{installationId:guid}/archive", async (
            Guid installationId,
            [FromBody] ArchiveMarketplacePackRequest request,
            [FromServices] ITenantContextAccessor tenant,
            [FromServices] IIdentityResolver identity,
            [FromServices] IMarketplaceRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var installation = await repository.FindInstallationAsync(tenant.Current.TenantId, installationId, ct);
            if (installation is null) return Results.NotFound();
            var saved = await repository.ArchiveAsync(tenant.Current.TenantId, installationId,
                request.RowVersion, admin.User.UserId, ct);
            return Results.Ok(saved);
        });
    }

    private static MarketplacePackSummary Summary(
        MarketplacePackDefinition pack,
        MarketplacePackInstallation? installation) => new(
        pack.PackCode, pack.Version, pack.Name, pack.Description, pack.Publisher, pack.Category,
        pack.MinimumPlatformVersion, pack.ManifestSha256, pack.WorkflowTemplates.Count,
        pack.DocumentTypes.Count, pack.NotificationTemplates.Count,
        pack.ConnectionSlots.Count(value => value.Required),
        installation is not null,
        installation is not null && !string.Equals(installation.InstalledVersion, pack.Version, StringComparison.Ordinal)
            ? MarketplaceInstallationStatus.UpdateAvailable
            : installation?.Status,
        installation?.InstalledVersion);

    private static MarketplacePackUpdatePreview UpdatePreview(
        MarketplacePackInstallation installation,
        MarketplacePackDefinition installed,
        MarketplacePackDefinition target,
        int preservedWorkflowCount,
        int preservedDocumentTypeCount,
        int preservedNotificationTemplateCount)
    {
        var workflowDiff = DiffTemplates(installed.WorkflowTemplates, target.WorkflowTemplates,
            value => value.TemplateKey);
        var documentTypeDiff = DiffTemplates(installed.DocumentTypes, target.DocumentTypes,
            value => value.TemplateKey);
        var notificationTemplateDiff = DiffTemplates(installed.NotificationTemplates, target.NotificationTemplates,
            value => value.TemplateKey);
        var requiresConfiguration = target.ConnectionSlots.Any(value => value.Required
                && !installation.ConnectionBindings.ContainsKey(value.SlotKey))
            || target.RoleSlots.Any(value => value.Required
                && !installation.RoleBindings.ContainsKey(value.SlotKey))
            || target.AssignmentSlots.Any(value => value.Required
                && (!installation.RoleBindings.TryGetValue(value.SlotKey, out var assignment)
                    || !IsStableAssignment(assignment)))
            || target.ResourceSlots.Any(value => value.Required
                && !installation.ResourceBindings.ContainsKey(value.SlotKey))
            || target.ConnectionSlots.Any(targetSlot =>
            {
                var installedRequirements = installed.ConnectionSlots.FirstOrDefault(value =>
                        string.Equals(value.SlotKey, targetSlot.SlotKey, StringComparison.OrdinalIgnoreCase))
                    ?.RequiredOutputMappings.Select(OutputRequirementKey)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
                return targetSlot.RequiredOutputMappings.Any(requirement =>
                    !installedRequirements.Contains(OutputRequirementKey(requirement)));
            });
        return new(installation.InstallationId, installation.PackCode, installed.Version, target.Version,
            target.ManifestSha256, !string.Equals(installed.Version, target.Version, StringComparison.Ordinal),
            workflowDiff.Added, workflowDiff.Changed, workflowDiff.Removed,
            documentTypeDiff.Added, documentTypeDiff.Changed, documentTypeDiff.Removed,
            notificationTemplateDiff.Added, notificationTemplateDiff.Changed, notificationTemplateDiff.Removed,
            preservedWorkflowCount, preservedDocumentTypeCount, preservedNotificationTemplateCount,
            requiresConfiguration);
    }

    private static (IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
        DiffTemplates<T>(IReadOnlyList<T> installed, IReadOnlyList<T> target, Func<T, string> key)
    {
        var before = installed.ToDictionary(key, TemplateSha256, StringComparer.OrdinalIgnoreCase);
        var after = target.ToDictionary(key, TemplateSha256, StringComparer.OrdinalIgnoreCase);
        var added = after.Keys.Except(before.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        var removed = before.Keys.Except(after.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        var changed = before.Keys.Intersect(after.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(value => !string.Equals(before[value], after[value], StringComparison.Ordinal))
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        return (added, changed, removed);
    }

    private static string TemplateSha256<T>(T value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();

    private static string OutputRequirementKey(MarketplaceConnectionOutputRequirement value)
    {
        var binding = value.RequiredBinding;
        return binding is null
            ? $"{value.OperationKey}\n{value.TargetFieldKey}"
            : $"{value.OperationKey}\n{value.TargetFieldKey}\n{binding.BindingKind}\n" +
              $"{binding.SourcePath}\n{binding.ValuePath}\n{binding.ReductionOperator}\n{binding.EmptyValueJson}";
    }

    private static bool IsNewerVersion(string candidate, string current) =>
        Version.TryParse(candidate, out var candidateVersion)
        && Version.TryParse(current, out var currentVersion)
        && candidateVersion > currentVersion;

    internal static WorkflowGraphDefinition InstantiateGraph(
        WorkflowGraphDefinition source,
        MarketplacePackInstallation installation)
    {
        var ids = source.Nodes.ToDictionary(node => node.NodeId, _ => Guid.NewGuid());
        var nodes = source.Nodes.Select(node =>
        {
            var configuration = new Dictionary<string, string>(node.Configuration, StringComparer.Ordinal);
            if (configuration.GetValueOrDefault("connectionSlotKey") is { Length: > 0 } slot
                && installation.ConnectionBindings.TryGetValue(slot, out var connectionId))
                configuration[node.NodeType == WorkflowNodeType.RequestSignature
                    ? "providerConnectionId" : "connectionId"] = connectionId.ToString();
            if (configuration.GetValueOrDefault("roleSlotKey") is { Length: > 0 } roleSlot
                && installation.RoleBindings.TryGetValue(roleSlot, out var role))
            {
                if (role.StartsWith("user:", StringComparison.OrdinalIgnoreCase)
                    || role.StartsWith("group:", StringComparison.OrdinalIgnoreCase))
                    ApplyStableAssignment(configuration, role);
                else
                    configuration["assigneeRole"] = role;
            }
            if (configuration.GetValueOrDefault("assignmentSlotKey") is { Length: > 0 } assignmentSlot
                && installation.RoleBindings.TryGetValue(assignmentSlot, out var assignment))
                ApplyStableAssignment(configuration, assignment);
            if (configuration.GetValueOrDefault("resourceSlotKey") is { Length: > 0 } resourceSlot
                && installation.ResourceBindings.TryGetValue(resourceSlot, out var resourceId))
                configuration["templateId"] = resourceId.ToString();
            RemapNodeReference(configuration, "repeatTargetNodeId", ids);
            RemapNodeReference(configuration, "requestChangesTargetNodeId", ids);
            return node with { NodeId = ids[node.NodeId], Configuration = configuration };
        }).ToArray();
        var edges = source.Edges.Select(edge => edge with
        {
            EdgeId = Guid.NewGuid(),
            SourceNodeId = ids[edge.SourceNodeId],
            TargetNodeId = ids[edge.TargetNodeId]
        }).ToArray();
        var authoring = source.Authoring is null
            ? null
            : source.Authoring with
            {
                Blocks = source.Authoring.Blocks.Select(block => block with
                {
                    BlockInstanceId = Guid.NewGuid(),
                    NodeIds = block.NodeIds.Select(id => ids[id]).ToArray(),
                    EntryNodeId = ids[block.EntryNodeId],
                    ExitNodeIds = block.ExitNodeIds.Select(id => ids[id]).ToArray(),
                    Configuration = new Dictionary<string, string>(block.Configuration, StringComparer.Ordinal)
                }).ToArray(),
                GuidedAnswers = source.Authoring.GuidedAnswers.ToArray(),
                GeneratedFingerprints = new Dictionary<string, string>(
                    source.Authoring.GeneratedFingerprints, StringComparer.OrdinalIgnoreCase)
            };
        return new(nodes, edges) { Authoring = authoring };
    }

    private static void RemapNodeReference(
        IDictionary<string, string> configuration,
        string key,
        IReadOnlyDictionary<Guid, Guid> ids)
    {
        if (configuration.TryGetValue(key, out var value)
            && Guid.TryParse(value, out var sourceId)
            && ids.TryGetValue(sourceId, out var tenantId))
            configuration[key] = tenantId.ToString();
    }

    private static void ApplyStableAssignment(IDictionary<string, string> configuration, string assignment)
    {
        var parts = assignment.Split(':', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var id)) return;
        if (string.Equals(parts[0], "user", StringComparison.OrdinalIgnoreCase))
        {
            configuration["assignmentMode"] = "Users";
            configuration["participantUserIds"] = id.ToString();
            configuration.Remove("participantGroupId");
        }
        else if (string.Equals(parts[0], "group", StringComparison.OrdinalIgnoreCase))
        {
            configuration["assignmentMode"] = "Group";
            configuration["participantGroupId"] = id.ToString();
            configuration.Remove("participantUserIds");
        }
    }

    private static SaveDocumentTypeDraftCommand ToDocumentTypeCommand(
        string tenantId,
        MarketplaceDocumentTypeTemplate template,
        string actorUserId) => new(
        null,
        tenantId,
        template.TypeCode,
        template.Name,
        template.Description,
        template.IconKey,
        DocumentTypeRoomScope.AllRooms,
        null,
        template.AllowMultipleFiles,
        null,
        null,
        [],
        template.Fields.Select((field, index) => new SaveDocumentMetadataFieldCommand(
            null,
            field.FieldKey,
            field.Label,
            field.FieldType,
            index,
            field.IsRequired,
            field.IsSearchable,
            field.IsSensitive,
            DocumentFieldUniquenessScope.None,
            null,
            field.Options,
            field.HelpText,
            false)).ToArray(),
        null,
        actorUserId);

    private static async ValueTask<MarketplaceConfigurationValidation> ValidateConfigurationAsync(
        string tenantId,
        MarketplacePackDefinition pack,
        IReadOnlyDictionary<string, Guid> connectionBindings,
        IReadOnlyDictionary<string, string> roleBindings,
        IReadOnlyDictionary<string, Guid> resourceBindings,
        IIntegrationConnectionRepository connections,
        IInsuranceConnectorCertificationRepository adapters,
        IFormRepository forms,
        ISaasAdministrationRepository administration,
        IRepositoryPermissionRepository repositoryPermissions,
        bool allowLegacyAssignmentTransition,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var issues = new List<string>();
        var knownConnections = pack.ConnectionSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownRoles = pack.RoleSlots.Select(value => value.SlotKey)
            .Concat(pack.AssignmentSlots.Select(value => value.SlotKey))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownResources = pack.ResourceSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sensitiveFields = pack.DocumentTypes.SelectMany(value => value.Fields)
            .Where(value => value.IsSensitive).Select(value => value.FieldKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assessments = (await adapters.AssessComplianceAsync(tenantId, cancellationToken))
            .GroupBy(value => value.ConnectionId)
            .ToDictionary(value => value.Key, value => value.First());
        foreach (var key in connectionBindings.Keys.Where(key => !knownConnections.Contains(key)))
            errors.Add($"Connection slot '{key}' is not declared by this pack version.");
        foreach (var key in roleBindings.Keys.Where(key => !knownRoles.Contains(key)))
            errors.Add($"Role slot '{key}' is not declared by this pack version.");
        foreach (var key in resourceBindings.Keys.Where(key => !knownResources.Contains(key)))
            errors.Add($"Resource slot '{key}' is not declared by this pack version.");
        foreach (var binding in roleBindings)
            if (string.IsNullOrWhiteSpace(binding.Value) || binding.Value.Trim().Length > 200)
                errors.Add($"Role binding '{binding.Key}' must contain a bounded role or group identifier.");
        var assignmentSlotKeys = pack.AssignmentSlots.Select(value => value.SlotKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var members = await administration.ListMembersAsync(tenantId, cancellationToken);
        var activeUserIds = members.Where(value => value.Status == SaasMembershipStatus.Active)
            .Select(value => value.UserId).ToHashSet();
        var activeGroupIds = (await repositoryPermissions.ListGroupsAsync(tenantId, cancellationToken))
            .Where(value => value.IsActive).Select(value => value.GroupId).ToHashSet();
        foreach (var binding in roleBindings.Where(value => assignmentSlotKeys.Contains(value.Key)
                     || value.Value.StartsWith("user:", StringComparison.OrdinalIgnoreCase)
                     || value.Value.StartsWith("group:", StringComparison.OrdinalIgnoreCase)))
        {
            var parts = binding.Value.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0] is not ("user" or "group") || !Guid.TryParse(parts[1], out var id))
            {
                var message = $"Choose a real tenant user or group for {binding.Key}; its legacy role binding is preserved only for existing Workflows.";
                if (allowLegacyAssignmentTransition) issues.Add(message);
                else errors.Add(message);
            }
            else if (parts[0] == "user" && !activeUserIds.Contains(id))
                errors.Add($"Assignment '{binding.Key}' must reference an active user in this tenant.");
            else if (parts[0] == "group" && !activeGroupIds.Contains(id))
                errors.Add($"Assignment '{binding.Key}' must reference an active group in this tenant.");
        }

        foreach (var slot in pack.ConnectionSlots)
        {
            if (!connectionBindings.TryGetValue(slot.SlotKey, out var connectionId))
            {
                if (slot.Required) issues.Add($"Configure the required {slot.Name} connection.");
                continue;
            }
            var connection = await connections.FindAsync(tenantId, connectionId, cancellationToken);
            if (connection is null)
            {
                errors.Add($"Connection slot '{slot.SlotKey}' must reference a connection owned by this tenant.");
                continue;
            }
            issues.AddRange(ConnectionIssues(slot, connection, sensitiveFields,
                assessments.GetValueOrDefault(connection.ConnectionId)));
        }
        foreach (var role in pack.RoleSlots.Where(value => value.Required))
            if (!roleBindings.TryGetValue(role.SlotKey, out var value) || string.IsNullOrWhiteSpace(value))
                issues.Add($"Assign the required {role.Name} role.");
        foreach (var assignment in pack.AssignmentSlots.Where(value => value.Required))
            if (!roleBindings.TryGetValue(assignment.SlotKey, out var value) || string.IsNullOrWhiteSpace(value))
                issues.Add($"Choose who performs {assignment.Name}.");
        var generationTemplates = (await forms.ListTemplatesAsync(tenantId, cancellationToken))
            .Where(value => value.HasPdfTemplate).Select(value => value.TemplateId).ToHashSet();
        foreach (var resource in pack.ResourceSlots)
        {
            if (!resourceBindings.TryGetValue(resource.SlotKey, out var resourceId))
            {
                if (resource.Required) issues.Add($"Configure the required {resource.Name} resource.");
                continue;
            }
            if (resource.ResourceKind == MarketplaceResourceKind.GenerationTemplate
                && !generationTemplates.Contains(resourceId))
                errors.Add($"Resource slot '{resource.SlotKey}' must reference a governed PDF generation template owned by this tenant.");
        }
        return new(errors.Count == 0 && issues.Count == 0, errors, issues);
    }

    private static bool IsStableAssignment(string value)
    {
        var parts = value.Split(':', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0] is "user" or "group" && Guid.TryParse(parts[1], out _);
    }

    private sealed record MarketplaceConfigurationValidation(
        bool Ready,
        IReadOnlyList<string> Errors,
        IReadOnlyList<string> Issues);

    private static IReadOnlyList<string> ConnectionIssues(
        MarketplaceConnectionSlot slot,
        IntegrationConnection connection,
        IReadOnlySet<string> sensitiveFields,
        InsuranceConnectorComplianceAssessment? assessment)
    {
        var issues = new List<string>();
        if (connection.Status != IntegrationConnectionStatus.Active)
            issues.Add("Connection is not active.");
        var insuranceOperations = slot.RequiredOperations
            .Where(value => value.StartsWith("insurance.", StringComparison.Ordinal)).ToArray();
        if (insuranceOperations.Length > 0)
        {
            if (assessment is null || !assessment.RuntimeEligible)
                issues.Add("A current active insurance connector certification is required.");
            if (insuranceOperations.Contains(
                    InsuranceConnectorContract.SubmitApprovedPaymentInstruction,
                    StringComparer.Ordinal)
                && (assessment is null || !assessment.FinancialActionsEligible))
                issues.Add("Certified synthetic or customer-approved financial actions are required.");
        }
        foreach (var operation in slot.RequiredOperations)
        {
            if (WorkflowIntegrationOperationSettings.Find(connection.Settings, operation,
                    connection.AuthenticationMode, out _).Count > 0)
            {
                issues.Add($"Operation '{operation}' is not allowlisted.");
                continue;
            }
            var mappedBindings = WorkflowIntegrationOperationSettings.ResponseDocumentFieldBindings(
                connection.Settings, operation);
            var operationRequirements = slot.RequiredOutputMappings.Where(value =>
                string.Equals(value.OperationKey, operation, StringComparison.Ordinal)).ToArray();
            if (operationRequirements.Any(value => sensitiveFields.Contains(value.TargetFieldKey))
                && !WorkflowIntegrationOperationSettings.AllowsSensitiveDocumentFieldMappings(
                    connection.Settings, operation))
                issues.Add($"Operation '{operation}' does not explicitly allow its governed sensitive-field mappings.");
            foreach (var requirement in operationRequirements)
            {
                var candidates = mappedBindings.Where(value => string.Equals(
                    value.TargetFieldKey, requirement.TargetFieldKey,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
                if (candidates.Length == 0)
                {
                    issues.Add($"Operation '{operation}' does not map '{requirement.TargetFieldKey}'.");
                    continue;
                }
                if (requirement.RequiredBinding is not null
                    && !candidates.Any(value => MatchesRequiredBinding(
                        value, requirement.RequiredBinding)))
                    issues.Add($"Operation '{operation}' has an incompatible mapping for " +
                        $"'{requirement.TargetFieldKey}'; required binding: " +
                        DescribeRequiredBinding(requirement.RequiredBinding));
            }
        }
        return issues;
    }

    private static bool MatchesRequiredBinding(
        WorkflowIntegrationResponseFieldBinding configured,
        MarketplaceOutputBindingRequirement required) =>
        configured.BindingKind == (required.BindingKind == MarketplaceOutputBindingKind.Direct
            ? WorkflowIntegrationResponseBindingKind.Direct
            : WorkflowIntegrationResponseBindingKind.Reduction)
        && string.Equals(configured.SourcePath, required.SourcePath, StringComparison.Ordinal)
        && string.Equals(configured.ValuePath, required.ValuePath, StringComparison.Ordinal)
        && string.Equals(configured.ReductionOperator, required.ReductionOperator, StringComparison.Ordinal)
        && string.Equals(configured.EmptyValueJson, required.EmptyValueJson, StringComparison.Ordinal);

    private static string DescribeRequiredBinding(MarketplaceOutputBindingRequirement value) =>
        value.BindingKind == MarketplaceOutputBindingKind.Direct
            ? $"direct response path '{value.SourcePath}'."
            : $"{value.ReductionOperator} reduction over '{value.SourcePath}'" +
              (value.ValuePath is null ? string.Empty : $" using value path '{value.ValuePath}'") +
              (value.EmptyValueJson is null ? "." : $" with empty value {value.EmptyValueJson}.");

    private sealed record InstallMarketplacePackRequest(string Version, string ManifestSha256);
    private sealed record ConfigureMarketplacePackRequest(
        long RowVersion,
        IReadOnlyDictionary<string, Guid>? ConnectionBindings,
        IReadOnlyDictionary<string, string>? RoleBindings,
        IReadOnlyDictionary<string, Guid>? ResourceBindings);
    private sealed record UpdateMarketplacePackRequest(
        long RowVersion,
        string TargetVersion,
        string ManifestSha256);
    private sealed record CreateMarketplaceWorkflowRequest(
        string TemplateKey,
        string WorkflowCode,
        string Name,
        string? Description);
    private sealed record ArchiveMarketplacePackRequest(long RowVersion);
}
