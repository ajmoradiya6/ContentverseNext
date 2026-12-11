using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Marketplace;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlMarketplaceRepository(NpgsqlDataSource dataSource) : IMarketplaceRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask<IReadOnlyList<MarketplacePackInstallation>> ListInstallationsAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT installation_id, tenant_id, pack_code, installed_version, status,
                   row_version, installed_by, installed_at, updated_by, updated_at,
                   connection_bindings_json, role_bindings_json, resource_bindings_json
            FROM marketplace_pack_installations
            WHERE tenant_id = @tenant
            ORDER BY CASE status WHEN 'Active' THEN 0 WHEN 'Ready' THEN 1
                         WHEN 'SetupRequired' THEN 2 WHEN 'UpdateAvailable' THEN 3 ELSE 4 END,
                     pack_code
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<MarketplacePackInstallation>();
        while (await reader.ReadAsync(cancellationToken)) results.Add(ReadInstallation(reader));
        return results;
    }

    public async ValueTask<MarketplacePackInstallation?> FindInstallationAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT installation_id, tenant_id, pack_code, installed_version, status,
                   row_version, installed_by, installed_at, updated_by, updated_at,
                   connection_bindings_json, role_bindings_json, resource_bindings_json
            FROM marketplace_pack_installations
            WHERE tenant_id = @tenant AND installation_id = @id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", installationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInstallation(reader) : null;
    }

    public async ValueTask<MarketplacePackInstallation?> FindCurrentInstallationAsync(
        string tenantId,
        string packCode,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT installation_id, tenant_id, pack_code, installed_version, status,
                   row_version, installed_by, installed_at, updated_by, updated_at,
                   connection_bindings_json, role_bindings_json, resource_bindings_json
            FROM marketplace_pack_installations
            WHERE tenant_id = @tenant AND pack_code = @pack AND status <> 'Archived'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("pack", packCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInstallation(reader) : null;
    }

    public async ValueTask<MarketplacePackInstallation> InstallAsync(
        InstallMarketplacePackCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var existing = await FindCurrentAsync(connection, transaction, value.TenantId, value.PackCode, true, cancellationToken);
        if (existing is not null)
        {
            if (string.Equals(existing.InstalledVersion, value.Version, StringComparison.Ordinal)) return existing;
            throw new MarketplaceValidationException("MarketplacePackAlreadyInstalled",
                "Archive or update the current pack installation before installing another version.");
        }

        var installationId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO marketplace_pack_installations (
                installation_id, tenant_id, pack_code, installed_version, manifest_sha256,
                status, installed_by, updated_by)
            VALUES (@id, @tenant, @pack, @version, @sha, 'SetupRequired', @user, @user)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", installationId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("pack", value.PackCode);
            insert.Parameters.AddWithValue("version", value.Version);
            insert.Parameters.AddWithValue("sha", value.ManifestSha256);
            insert.Parameters.AddWithValue("user", value.InstalledBy);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertEventAsync(connection, transaction, value.TenantId, installationId,
            "Installed", value.InstalledBy,
            new Dictionary<string, string> { ["packCode"] = value.PackCode, ["version"] = value.Version,
                ["manifestSha256"] = value.ManifestSha256 }, cancellationToken);
        var saved = await FindCurrentAsync(connection, transaction, value.TenantId, value.PackCode, false, cancellationToken)
            ?? throw new InvalidOperationException("The Marketplace installation could not be reloaded.");
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<MarketplacePackInstallation> ConfigureAsync(
        ConfigureMarketplacePackCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await FindByIdAsync(connection, transaction, value.TenantId, value.InstallationId, true, cancellationToken)
            ?? throw new MarketplaceValidationException("MarketplaceInstallationNotFound", "The Marketplace installation was not found.");
        if (current.Status == MarketplaceInstallationStatus.Archived)
            throw new MarketplaceValidationException("MarketplaceInstallationArchived", "An archived Marketplace installation cannot be configured.");
        if (current.RowVersion != value.ExpectedRowVersion)
            throw new MarketplaceConcurrencyException("The Marketplace installation changed after it was loaded. Refresh before saving.");
        var connectionJson = JsonSerializer.Serialize(value.ConnectionBindings, JsonOptions);
        var roleJson = JsonSerializer.Serialize(value.RoleBindings, JsonOptions);
        var resourceJson = JsonSerializer.Serialize(value.ResourceBindings, JsonOptions);
        var status = value.IsReady ? MarketplaceInstallationStatus.Ready : MarketplaceInstallationStatus.SetupRequired;
        await using (var update = new NpgsqlCommand("""
            UPDATE marketplace_pack_installations
            SET connection_bindings_json = @connections, role_bindings_json = @roles,
                resource_bindings_json = @resources,
                status = @status, updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND installation_id = @id AND row_version = @expected
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("connections", NpgsqlDbType.Jsonb, connectionJson);
            update.Parameters.AddWithValue("roles", NpgsqlDbType.Jsonb, roleJson);
            update.Parameters.AddWithValue("resources", NpgsqlDbType.Jsonb, resourceJson);
            update.Parameters.AddWithValue("status", status.ToString());
            update.Parameters.AddWithValue("user", value.ChangedBy);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("id", value.InstallationId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new MarketplaceConcurrencyException("The Marketplace installation changed after it was loaded. Refresh before saving.");
        }
        await InsertEventAsync(connection, transaction, value.TenantId, value.InstallationId,
            "Configured", value.ChangedBy,
            new Dictionary<string, string> { ["status"] = status.ToString(),
                ["connectionBindingCount"] = value.ConnectionBindings.Count.ToString(),
                ["roleBindingCount"] = value.RoleBindings.Count.ToString(),
                ["resourceBindingCount"] = value.ResourceBindings.Count.ToString() }, cancellationToken);
        var saved = await FindByIdAsync(connection, transaction, value.TenantId, value.InstallationId, false, cancellationToken)
            ?? throw new InvalidOperationException("The configured Marketplace installation could not be reloaded.");
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<MarketplacePackInstallation> UpdateAsync(
        UpdateMarketplacePackCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await FindByIdAsync(connection, transaction, value.TenantId, value.InstallationId,
            true, cancellationToken)
            ?? throw new MarketplaceValidationException("MarketplaceInstallationNotFound",
                "The Marketplace installation was not found.");
        if (current.Status == MarketplaceInstallationStatus.Archived)
            throw new MarketplaceValidationException("MarketplaceInstallationArchived",
                "An archived Marketplace installation cannot be updated.");
        if (current.RowVersion != value.ExpectedRowVersion)
            throw new MarketplaceConcurrencyException(
                "The Marketplace installation changed after the update was reviewed. Review it again.");
        if (string.Equals(current.InstalledVersion, value.TargetVersion, StringComparison.Ordinal))
            return current;

        var status = value.IsReady
            ? current.Status == MarketplaceInstallationStatus.Active
                ? MarketplaceInstallationStatus.Active
                : MarketplaceInstallationStatus.Ready
            : MarketplaceInstallationStatus.SetupRequired;
        await using (var update = new NpgsqlCommand("""
            UPDATE marketplace_pack_installations
            SET installed_version = @version, manifest_sha256 = @sha, status = @status,
                updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND installation_id = @id AND row_version = @expected
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("version", value.TargetVersion);
            update.Parameters.AddWithValue("sha", value.TargetManifestSha256);
            update.Parameters.AddWithValue("status", status.ToString());
            update.Parameters.AddWithValue("user", value.ChangedBy);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("id", value.InstallationId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new MarketplaceConcurrencyException(
                    "The Marketplace installation changed after the update was reviewed. Review it again.");
        }
        await InsertEventAsync(connection, transaction, value.TenantId, value.InstallationId,
            "Updated", value.ChangedBy,
            new Dictionary<string, string> { ["fromVersion"] = current.InstalledVersion,
                ["toVersion"] = value.TargetVersion, ["manifestSha256"] = value.TargetManifestSha256,
                ["status"] = status.ToString() }, cancellationToken);
        var saved = await FindByIdAsync(connection, transaction, value.TenantId, value.InstallationId,
            false, cancellationToken)
            ?? throw new InvalidOperationException("The updated Marketplace installation could not be reloaded.");
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<MarketplacePackInstallation> ArchiveAsync(
        string tenantId,
        Guid installationId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await FindByIdAsync(connection, transaction, tenantId, installationId, true, cancellationToken)
            ?? throw new MarketplaceValidationException("MarketplaceInstallationNotFound", "The Marketplace installation was not found.");
        if (current.Status == MarketplaceInstallationStatus.Archived) return current;
        if (current.RowVersion != expectedRowVersion)
            throw new MarketplaceConcurrencyException("The Marketplace installation changed after it was loaded. Refresh before archiving.");
        await using (var update = new NpgsqlCommand("""
            UPDATE marketplace_pack_installations
            SET status = 'Archived', updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND installation_id = @id AND row_version = @expected
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("user", changedBy);
            update.Parameters.AddWithValue("tenant", tenantId);
            update.Parameters.AddWithValue("id", installationId);
            update.Parameters.AddWithValue("expected", expectedRowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new MarketplaceConcurrencyException("The Marketplace installation changed after it was loaded. Refresh before archiving.");
        }
        await InsertEventAsync(connection, transaction, tenantId, installationId, "Archived", changedBy,
            new Dictionary<string, string>(), cancellationToken);
        var saved = await FindByIdAsync(connection, transaction, tenantId, installationId, false, cancellationToken)
            ?? throw new InvalidOperationException("The archived Marketplace installation could not be reloaded.");
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask RecordCreatedWorkflowAsync(
        MarketplaceInstalledWorkflow value,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO marketplace_pack_assets (
                tenant_id, installation_id, pack_code, pack_version, template_key,
                entity_type, entity_id, source_sha256, customized)
            VALUES (@tenant, @installation, @pack, @version, @template,
                    'Workflow', @workflow, @sha, @customized)
            ON CONFLICT (tenant_id, installation_id, entity_type, entity_id) DO NOTHING
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("installation", value.InstallationId);
            insert.Parameters.AddWithValue("pack", value.PackCode);
            insert.Parameters.AddWithValue("version", value.PackVersion);
            insert.Parameters.AddWithValue("template", value.TemplateKey);
            insert.Parameters.AddWithValue("workflow", value.WorkflowId);
            insert.Parameters.AddWithValue("sha", value.SourceSha256);
            insert.Parameters.AddWithValue("customized", value.Customized);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertEventAsync(connection, transaction, value.TenantId, value.InstallationId,
            "WorkflowCreated", actorUserId,
            new Dictionary<string, string> { ["workflowId"] = value.WorkflowId.ToString(),
                ["templateKey"] = value.TemplateKey }, cancellationToken);
        await using (var activate = new NpgsqlCommand("""
            UPDATE marketplace_pack_installations
            SET status = CASE WHEN status = 'Ready' THEN 'Active' ELSE status END,
                updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND installation_id = @installation
              AND status IN ('Ready', 'Active')
            """, connection, transaction))
        {
            activate.Parameters.AddWithValue("user", actorUserId);
            activate.Parameters.AddWithValue("tenant", value.TenantId);
            activate.Parameters.AddWithValue("installation", value.InstallationId);
            if (await activate.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new MarketplaceConcurrencyException(
                    "The Marketplace installation is no longer ready to create Workflows.");
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<MarketplaceInstalledWorkflow>> ListCreatedWorkflowsAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant_id, entity_id, installation_id, pack_code, pack_version,
                   template_key, source_sha256, customized
            FROM marketplace_pack_assets
            WHERE tenant_id = @tenant AND installation_id = @installation
              AND entity_type = 'Workflow'
            ORDER BY created_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("installation", installationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<MarketplaceInstalledWorkflow>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new(reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7)));
        return results;
    }

    public async ValueTask RecordCreatedDocumentTypeAsync(
        MarketplaceInstalledDocumentType value,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO marketplace_pack_assets (
                tenant_id, installation_id, pack_code, pack_version, template_key,
                entity_type, entity_id, source_sha256, customized)
            VALUES (@tenant, @installation, @pack, @version, @template,
                    'DocumentType', @document_type, @sha, @customized)
            ON CONFLICT (tenant_id, installation_id, entity_type, entity_id) DO NOTHING
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("installation", value.InstallationId);
            insert.Parameters.AddWithValue("pack", value.PackCode);
            insert.Parameters.AddWithValue("version", value.PackVersion);
            insert.Parameters.AddWithValue("template", value.TemplateKey);
            insert.Parameters.AddWithValue("document_type", value.DocumentTypeId);
            insert.Parameters.AddWithValue("sha", value.SourceSha256);
            insert.Parameters.AddWithValue("customized", value.Customized);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertEventAsync(connection, transaction, value.TenantId, value.InstallationId,
            "DocumentTypeCreated", actorUserId,
            new Dictionary<string, string> { ["documentTypeId"] = value.DocumentTypeId.ToString(),
                ["templateKey"] = value.TemplateKey }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<MarketplaceInstalledDocumentType>> ListCreatedDocumentTypesAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant_id, entity_id, installation_id, pack_code, pack_version,
                   template_key, source_sha256, customized
            FROM marketplace_pack_assets
            WHERE tenant_id = @tenant AND installation_id = @installation
              AND entity_type = 'DocumentType'
            ORDER BY created_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("installation", installationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<MarketplaceInstalledDocumentType>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new(reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7)));
        return results;
    }

    public async ValueTask<IReadOnlyList<MarketplaceInstalledNotificationTemplate>> ProvisionNotificationTemplatesAsync(
        ProvisionMarketplaceNotificationTemplatesCommand value,
        CancellationToken cancellationToken = default)
    {
        if (value.Templates.Count == 0) return [];

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var installation = await FindByIdAsync(connection, transaction, value.TenantId, value.InstallationId,
            true, cancellationToken)
            ?? throw new MarketplaceValidationException("MarketplaceInstallationNotFound",
                "The Marketplace installation was not found.");
        if (installation.Status == MarketplaceInstallationStatus.Archived)
            throw new MarketplaceValidationException("MarketplaceInstallationArchived",
                "An archived Marketplace installation cannot provision notification templates.");
        if (!string.Equals(installation.PackCode, value.PackCode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(installation.InstalledVersion, value.PackVersion, StringComparison.Ordinal))
            throw new MarketplaceValidationException("MarketplaceNotificationTemplateVersionMismatch",
                "Notification templates must match the currently installed immutable pack version.");

        var existingAssets = new Dictionary<string, MarketplaceInstalledNotificationTemplate>(StringComparer.OrdinalIgnoreCase);
        await using (var assets = new NpgsqlCommand("""
            SELECT tenant_id, entity_id, installation_id, pack_code, pack_version,
                   template_key, source_sha256, customized
            FROM marketplace_pack_assets
            WHERE tenant_id = @tenant AND installation_id = @installation
              AND entity_type = 'NotificationTemplate'
            ORDER BY created_at
            """, connection, transaction))
        {
            assets.Parameters.AddWithValue("tenant", value.TenantId);
            assets.Parameters.AddWithValue("installation", value.InstallationId);
            await using var reader = await assets.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var installed = new MarketplaceInstalledNotificationTemplate(
                    reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7));
                if (!existingAssets.TryAdd(installed.TemplateKey, installed))
                    throw new MarketplaceValidationException("MarketplaceNotificationTemplateProvenanceInvalid",
                        $"Notification template '{installed.TemplateKey}' has duplicate Marketplace provenance.");
            }
        }

        var requestedKeys = value.Templates.Select(template => template.TemplateKey.Trim().ToLowerInvariant()).ToArray();
        var tenantTemplateKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var templates = new NpgsqlCommand("""
            SELECT template_key
            FROM workflow_notification_templates
            WHERE tenant_id = @tenant AND template_key = ANY(@keys)
            """, connection, transaction))
        {
            templates.Parameters.AddWithValue("tenant", value.TenantId);
            templates.Parameters.AddWithValue("keys", NpgsqlDbType.Array | NpgsqlDbType.Text, requestedKeys);
            await using var reader = await templates.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) tenantTemplateKeys.Add(reader.GetString(0));
        }

        foreach (var key in requestedKeys)
            if (tenantTemplateKeys.Contains(key) && !existingAssets.ContainsKey(key))
                throw new MarketplaceValidationException("MarketplaceNotificationTemplateConflict",
                    $"Notification template key '{key}' is already in use. Rename it before installing this pack.");

        var results = new List<MarketplaceInstalledNotificationTemplate>();
        foreach (var definition in value.Templates)
        {
            var key = definition.TemplateKey.Trim().ToLowerInvariant();
            if (existingAssets.TryGetValue(key, out var existing) && tenantTemplateKeys.Contains(key))
            {
                results.Add(existing);
                continue;
            }

            await using (var insertTemplate = new NpgsqlCommand("""
                INSERT INTO workflow_notification_templates (
                    tenant_id, template_key, name, subject_template, body_template, body_format, updated_by)
                VALUES (@tenant, @key, @name, @subject, @body, @format, @actor)
                """, connection, transaction))
            {
                insertTemplate.Parameters.AddWithValue("tenant", value.TenantId);
                insertTemplate.Parameters.AddWithValue("key", key);
                insertTemplate.Parameters.AddWithValue("name", definition.Name.Trim());
                insertTemplate.Parameters.AddWithValue("subject", definition.SubjectTemplate.Trim());
                insertTemplate.Parameters.AddWithValue("body", definition.BodyTemplate.Trim());
                insertTemplate.Parameters.AddWithValue("format", definition.BodyFormat);
                insertTemplate.Parameters.AddWithValue("actor", value.ChangedBy);
                await insertTemplate.ExecuteNonQueryAsync(cancellationToken);
            }

            var asset = existing ?? new MarketplaceInstalledNotificationTemplate(
                value.TenantId, Guid.NewGuid(), value.InstallationId, value.PackCode, value.PackVersion,
                key, value.SourceSha256, false);
            if (existing is null)
            {
                await using var insertAsset = new NpgsqlCommand("""
                    INSERT INTO marketplace_pack_assets (
                        tenant_id, installation_id, pack_code, pack_version, template_key,
                        entity_type, entity_id, source_sha256, customized)
                    VALUES (@tenant, @installation, @pack, @version, @template,
                            'NotificationTemplate', @entity, @sha, false)
                    """, connection, transaction);
                insertAsset.Parameters.AddWithValue("tenant", value.TenantId);
                insertAsset.Parameters.AddWithValue("installation", value.InstallationId);
                insertAsset.Parameters.AddWithValue("pack", value.PackCode);
                insertAsset.Parameters.AddWithValue("version", value.PackVersion);
                insertAsset.Parameters.AddWithValue("template", key);
                insertAsset.Parameters.AddWithValue("entity", asset.NotificationTemplateId);
                insertAsset.Parameters.AddWithValue("sha", value.SourceSha256);
                await insertAsset.ExecuteNonQueryAsync(cancellationToken);
            }

            await InsertNotificationTemplateAuditAsync(connection, transaction, value.TenantId,
                value.ChangedBy, key, definition.BodyFormat, cancellationToken);
            await InsertEventAsync(connection, transaction, value.TenantId, value.InstallationId,
                existing is null ? "NotificationTemplateCreated" : "NotificationTemplateRepaired",
                value.ChangedBy, new Dictionary<string, string> { ["templateKey"] = key }, cancellationToken);
            results.Add(asset);
        }

        await transaction.CommitAsync(cancellationToken);
        return results;
    }

    public async ValueTask<IReadOnlyList<MarketplaceInstalledNotificationTemplate>> ListCreatedNotificationTemplatesAsync(
        string tenantId,
        Guid installationId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant_id, entity_id, installation_id, pack_code, pack_version,
                   template_key, source_sha256, customized
            FROM marketplace_pack_assets
            WHERE tenant_id = @tenant AND installation_id = @installation
              AND entity_type = 'NotificationTemplate'
            ORDER BY created_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("installation", installationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<MarketplaceInstalledNotificationTemplate>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new(reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7)));
        return results;
    }

    private static MarketplacePackInstallation ReadInstallation(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        Enum.Parse<MarketplaceInstallationStatus>(reader.GetString(4)), reader.GetInt64(5),
        reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7), reader.GetString(8),
        reader.GetFieldValue<DateTimeOffset>(9),
        JsonSerializer.Deserialize<Dictionary<string, Guid>>(reader.GetString(10), JsonOptions)
            ?? new Dictionary<string, Guid>(),
        JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(11), JsonOptions)
            ?? new Dictionary<string, string>(),
        JsonSerializer.Deserialize<Dictionary<string, Guid>>(reader.GetString(12), JsonOptions)
            ?? new Dictionary<string, Guid>());

    private static async ValueTask<MarketplacePackInstallation?> FindCurrentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string packCode,
        bool forUpdate, CancellationToken cancellationToken)
    {
        var sql = """
            SELECT installation_id, tenant_id, pack_code, installed_version, status,
                   row_version, installed_by, installed_at, updated_by, updated_at,
                   connection_bindings_json, role_bindings_json, resource_bindings_json
            FROM marketplace_pack_installations
            WHERE tenant_id = @tenant AND pack_code = @pack AND status <> 'Archived'
            """ + (forUpdate ? " FOR UPDATE" : string.Empty);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("pack", packCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInstallation(reader) : null;
    }

    private static async ValueTask<MarketplacePackInstallation?> FindByIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid installationId,
        bool forUpdate, CancellationToken cancellationToken)
    {
        var sql = """
            SELECT installation_id, tenant_id, pack_code, installed_version, status,
                   row_version, installed_by, installed_at, updated_by, updated_at,
                   connection_bindings_json, role_bindings_json, resource_bindings_json
            FROM marketplace_pack_installations
            WHERE tenant_id = @tenant AND installation_id = @id
            """ + (forUpdate ? " FOR UPDATE" : string.Empty);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", installationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInstallation(reader) : null;
    }

    private static async ValueTask InsertEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid installationId,
        string eventType,
        string actor,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO marketplace_pack_events (
                tenant_id, installation_id, event_type, actor_user_id, metadata_json)
            VALUES (@tenant, @installation, @event, @actor, @metadata)
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("installation", installationId);
        command.Parameters.AddWithValue("event", eventType);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(metadata, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertNotificationTemplateAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string actor,
        string templateKey,
        string bodyFormat,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action, 'WorkflowNotificationTemplate', @entity,
                true, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("action", AuditAction.WorkflowNotificationTemplateSaved);
        command.Parameters.AddWithValue("entity", templateKey);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(
            new Dictionary<string, string> { ["bodyFormat"] = bodyFormat, ["rowVersion"] = "1",
                ["source"] = "Marketplace" }, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
