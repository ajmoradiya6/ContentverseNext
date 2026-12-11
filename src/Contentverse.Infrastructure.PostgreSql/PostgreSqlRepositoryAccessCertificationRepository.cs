using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRepositoryAccessCertificationRepository(NpgsqlDataSource dataSource)
    : IRepositoryAccessCertificationRepository
{
    public async ValueTask<IReadOnlyList<RepositoryAccessCertificationCampaign>> ListAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT campaign.campaign_id, campaign.tenant_id, campaign.name, campaign.room_id,
                   campaign.folder_id, campaign.resource_name, campaign.starts_at, campaign.due_at,
                   CASE WHEN campaign.status = 'Active' AND campaign.due_at < now() THEN 'Overdue' ELSE campaign.status END,
                   count(item.certification_item_id)::integer,
                   count(*) FILTER (WHERE item.decision = 'Pending')::integer,
                   count(*) FILTER (WHERE item.decision = 'Attested')::integer,
                   count(*) FILTER (WHERE item.decision = 'Extended')::integer,
                   count(*) FILTER (WHERE item.decision = 'Revoked')::integer,
                   campaign.completed_at, campaign.row_version, campaign.template_id, campaign.generated_for,
                   campaign.reviewer_user_ids, campaign.cancelled_at, campaign.cancellation_note
            FROM repository_access_certification_campaigns campaign
            LEFT JOIN repository_access_certification_items item ON item.campaign_id = campaign.campaign_id
            WHERE campaign.tenant_id = @tenant_id
            GROUP BY campaign.campaign_id
            ORDER BY CASE campaign.status WHEN 'Active' THEN 0 WHEN 'Scheduled' THEN 1 ELSE 2 END,
                     campaign.due_at, campaign.created_at DESC
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<RepositoryAccessCertificationCampaign>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadCampaign(reader));
        return values;
    }

    public async ValueTask<RepositoryAccessCertificationCampaign> CreateAsync(
        CreateRepositoryAccessCertificationCommand value, CancellationToken cancellationToken = default)
    {
        var name = value.Name.Trim();
        if (name.Length is < 3 or > 160) throw new ArgumentException("Campaign name must contain 3-160 characters.");
        if (value.StartsAt < DateTimeOffset.UtcNow.AddMinutes(-5) || value.DueAt <= value.StartsAt.AddHours(1)
            || value.DueAt > value.StartsAt.AddYears(1))
            throw new ArgumentException("Choose a valid start and due date within one year.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var resourceName = await FindResourceNameAsync(connection, transaction, value.TenantId, value.RoomId, value.FolderId, cancellationToken)
            ?? throw new ArgumentException("The selected room or folder is unavailable.");
        var campaignId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO repository_access_certification_campaigns
                (campaign_id, tenant_id, name, room_id, folder_id, resource_name,
                 starts_at, due_at, status, created_by, template_id, generated_for)
            VALUES (@campaign_id, @tenant_id, @name, @room_id, @folder_id, @resource_name,
                    @starts_at, @due_at, CASE WHEN @starts_at <= now() THEN 'Active' ELSE 'Scheduled' END,
                    @created_by, @template_id, @generated_for)
            """, connection, transaction))
        {
            AddLocation(insert, value.TenantId, value.RoomId, value.FolderId);
            insert.Parameters.AddWithValue("campaign_id", campaignId); insert.Parameters.AddWithValue("name", name);
            insert.Parameters.AddWithValue("resource_name", resourceName); insert.Parameters.AddWithValue("starts_at", value.StartsAt);
            insert.Parameters.AddWithValue("due_at", value.DueAt); insert.Parameters.AddWithValue("created_by", value.CreatedBy);
            insert.Parameters.Add("template_id", NpgsqlDbType.Uuid).Value = (object?)value.TemplateId ?? DBNull.Value;
            insert.Parameters.Add("generated_for", NpgsqlDbType.TimestampTz).Value = (object?)value.GeneratedFor ?? DBNull.Value;
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await SnapshotPermanentAccessAsync(connection, transaction, value, campaignId, cancellationToken);
        await SnapshotTemporaryAccessAsync(connection, transaction, value, campaignId, cancellationToken);
        await using (var completeEmpty = new NpgsqlCommand("""
            UPDATE repository_access_certification_campaigns campaign
            SET status = 'Completed', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE campaign.campaign_id = @campaign_id AND campaign.status = 'Active'
              AND NOT EXISTS (SELECT 1 FROM repository_access_certification_items item WHERE item.campaign_id = campaign.campaign_id)
            """, connection, transaction))
        {
            completeEmpty.Parameters.AddWithValue("campaign_id", campaignId);
            await completeEmpty.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (await ListAsync(value.TenantId, cancellationToken)).Single(item => item.CampaignId == campaignId);
    }

    public async ValueTask<IReadOnlyList<RepositoryAccessCertificationItem>> ListItemsAsync(
        string tenantId, Guid campaignId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT item.certification_item_id, item.campaign_id, item.item_type, item.source_id,
                   item.subject_type, item.subject_id, item.subject_name, item.role_name,
                   item.source_resource_name, item.access_expires_at, item.decision,
                   decider.display_name, item.decided_at, item.decision_note
            FROM repository_access_certification_items item
            LEFT JOIN users decider ON decider.tenant_id = item.tenant_id AND decider.user_id = item.decided_by_user_id
            WHERE item.tenant_id = @tenant_id AND item.campaign_id = @campaign_id
            ORDER BY CASE item.decision WHEN 'Pending' THEN 0 ELSE 1 END,
                     lower(item.subject_name), item.source_resource_name, item.certification_item_id
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("campaign_id", campaignId);
        var values = new List<RepositoryAccessCertificationItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadItem(reader));
        return values;
    }

    public async ValueTask<RepositoryAccessCertificationItem?> DecideItemAsync(
        DecideRepositoryAccessCertificationItemCommand value, CancellationToken cancellationToken = default)
    {
        if (value.Decision is not ("Attested" or "Extended" or "Revoked"))
            throw new ArgumentException("Decision must be Attested, Extended, or Revoked.");
        var note = string.IsNullOrWhiteSpace(value.Note) ? null : value.Note.Trim();
        if (value.Decision == "Revoked" && (note?.Length ?? 0) < 5)
            throw new ArgumentException("Explain the revocation in at least 5 characters.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string itemType; Guid sourceId;
        await using (var read = new NpgsqlCommand("""
            SELECT item.item_type, item.source_id
            FROM repository_access_certification_items item
            JOIN repository_access_certification_campaigns campaign ON campaign.campaign_id = item.campaign_id
            WHERE item.tenant_id = @tenant_id AND item.campaign_id = @campaign_id
              AND item.certification_item_id = @item_id AND item.decision = 'Pending'
              AND campaign.status IN ('Active', 'Scheduled') AND campaign.starts_at <= now()
            FOR UPDATE OF item
            """, connection, transaction))
        {
            AddDecisionIds(read, value);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            itemType = reader.GetString(0); sourceId = reader.GetGuid(1);
        }
        if (value.Decision == "Extended" && itemType != "TemporaryGrant")
            throw new ArgumentException("Only temporary access can be extended.");
        if (value.Decision == "Extended")
        {
            await using var extend = new NpgsqlCommand("""
                UPDATE repository_temporary_access_grants grant_record
                SET expires_at = now() + make_interval(days => LEAST(365, COALESCE(
                        NULLIF(policy.role_maximum_duration_days_json ->> role.role_code, '')::integer,
                        policy.default_maximum_duration_days, 90))),
                    review_due_at = now() + make_interval(days => LEAST(
                        COALESCE(policy.review_interval_days, 30),
                        COALESCE(NULLIF(policy.role_maximum_duration_days_json ->> role.role_code, '')::integer,
                                 policy.default_maximum_duration_days, 90))),
                    reviewed_by = @actor, reviewed_at = now(), review_note = @note
                FROM repository_roles role
                LEFT JOIN repository_access_governance_policies policy ON policy.tenant_id = @tenant_id
                WHERE grant_record.tenant_id = @tenant_id AND grant_record.grant_id = @source_id
                  AND grant_record.repository_role_id = role.repository_role_id AND grant_record.status = 'Active'
                """, connection, transaction);
            extend.Parameters.AddWithValue("tenant_id", value.TenantId);
            extend.Parameters.AddWithValue("source_id", sourceId);
            extend.Parameters.AddWithValue("actor", value.DecidedBy);
            extend.Parameters.Add("note", NpgsqlDbType.Text).Value = (object?)note ?? DBNull.Value;
            await extend.ExecuteNonQueryAsync(cancellationToken);
        }
        if (value.Decision == "Revoked")
        {
            var sql = itemType == "PermanentAssignment"
                ? "DELETE FROM repository_access_assignments WHERE tenant_id = @tenant_id AND assignment_id = @source_id"
                : "UPDATE repository_temporary_access_grants SET status = 'Revoked', revoked_at = now(), reviewed_by = @actor, reviewed_at = now(), review_note = @note WHERE tenant_id = @tenant_id AND grant_id = @source_id AND status = 'Active'";
            await using var revoke = new NpgsqlCommand(sql, connection, transaction);
            revoke.Parameters.AddWithValue("tenant_id", value.TenantId); revoke.Parameters.AddWithValue("source_id", sourceId);
            if (itemType == "TemporaryGrant")
            {
                revoke.Parameters.AddWithValue("actor", value.DecidedBy);
                revoke.Parameters.Add("note", NpgsqlDbType.Text).Value = note!;
            }
            await revoke.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var update = new NpgsqlCommand("""
            UPDATE repository_access_certification_items
            SET decision = @decision, decided_by_user_id = @user_id, decided_by = @actor,
                decided_at = now(), decision_note = @note
            WHERE tenant_id = @tenant_id AND campaign_id = @campaign_id AND certification_item_id = @item_id
            """, connection, transaction))
        {
            AddDecisionIds(update, value); update.Parameters.AddWithValue("decision", value.Decision);
            update.Parameters.AddWithValue("user_id", value.DecidedByUserId); update.Parameters.AddWithValue("actor", value.DecidedBy);
            update.Parameters.Add("note", NpgsqlDbType.Text).Value = (object?)note ?? DBNull.Value;
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var complete = new NpgsqlCommand("""
            UPDATE repository_access_certification_campaigns campaign
            SET status = 'Completed', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE campaign.tenant_id = @tenant_id AND campaign.campaign_id = @campaign_id
              AND NOT EXISTS (SELECT 1 FROM repository_access_certification_items item
                              WHERE item.campaign_id = campaign.campaign_id AND item.decision = 'Pending')
            """, connection, transaction))
        {
            complete.Parameters.AddWithValue("tenant_id", value.TenantId); complete.Parameters.AddWithValue("campaign_id", value.CampaignId);
            await complete.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (await ListItemsAsync(value.TenantId, value.CampaignId, cancellationToken))
            .FirstOrDefault(item => item.CertificationItemId == value.CertificationItemId);
    }

    public async ValueTask<int> BulkAttestAsync(
        string tenantId, Guid campaignId, IReadOnlyCollection<Guid> itemIds,
        Guid decidedByUserId, string decidedBy, string? note, CancellationToken cancellationToken = default)
    {
        var ids = itemIds.Distinct().ToArray();
        if (ids.Length is < 1 or > 500) throw new ArgumentException("Select between 1 and 500 pending entries.");
        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        int updated;
        await using (var command = new NpgsqlCommand("""
            UPDATE repository_access_certification_items item
            SET decision = 'Attested', decided_by_user_id = @user_id, decided_by = @actor,
                decided_at = now(), decision_note = @note
            FROM repository_access_certification_campaigns campaign
            WHERE item.campaign_id = campaign.campaign_id AND item.tenant_id = @tenant_id
              AND item.campaign_id = @campaign_id AND item.certification_item_id = ANY(@item_ids)
              AND item.decision = 'Pending' AND campaign.status IN ('Active', 'Scheduled')
              AND campaign.starts_at <= now()
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("campaign_id", campaignId);
            command.Parameters.AddWithValue("item_ids", ids);
            command.Parameters.AddWithValue("user_id", decidedByUserId);
            command.Parameters.AddWithValue("actor", decidedBy);
            command.Parameters.Add("note", NpgsqlDbType.Text).Value = (object?)normalizedNote ?? DBNull.Value;
            updated = await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var complete = new NpgsqlCommand("""
            UPDATE repository_access_certification_campaigns campaign
            SET status = 'Completed', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE campaign.tenant_id = @tenant_id AND campaign.campaign_id = @campaign_id
              AND NOT EXISTS (SELECT 1 FROM repository_access_certification_items item
                              WHERE item.campaign_id = campaign.campaign_id AND item.decision = 'Pending')
            """, connection, transaction))
        {
            complete.Parameters.AddWithValue("tenant_id", tenantId);
            complete.Parameters.AddWithValue("campaign_id", campaignId);
            await complete.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return updated;
    }

    public async ValueTask<RepositoryAccessCertificationCampaign> SaveReviewersAsync(
        string tenantId, Guid campaignId, IReadOnlyCollection<Guid> reviewerUserIds,
        long expectedVersion, string updatedBy, CancellationToken cancellationToken = default)
    {
        var ids = reviewerUserIds.Distinct().ToArray();
        if (ids.Length > 50) throw new ArgumentException("Assign no more than 50 campaign reviewers.");
        if (ids.Length > 0)
        {
            await using var validate = dataSource.CreateCommand("SELECT count(*) FROM users WHERE tenant_id = @tenant_id AND user_id = ANY(@user_ids) AND is_active");
            validate.Parameters.AddWithValue("tenant_id", tenantId);
            validate.Parameters.AddWithValue("user_ids", ids);
            if (Convert.ToInt32(await validate.ExecuteScalarAsync(cancellationToken)) != ids.Length)
                throw new ArgumentException("Every campaign reviewer must be an active workspace member.");
        }
        await using var command = dataSource.CreateCommand("""
            UPDATE repository_access_certification_campaigns
            SET reviewer_user_ids = @user_ids, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant_id AND campaign_id = @campaign_id
              AND status IN ('Scheduled', 'Active') AND row_version = @expected_version
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("campaign_id", campaignId);
        command.Parameters.AddWithValue("user_ids", ids);
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new RepositoryPermissionConcurrencyException("The certification campaign changed or can no longer be reassigned. Refresh and try again.");
        return (await ListAsync(tenantId, cancellationToken)).Single(value => value.CampaignId == campaignId);
    }

    public async ValueTask<RepositoryAccessCertificationCampaign> CancelAsync(
        string tenantId, Guid campaignId, long expectedVersion, string cancelledBy,
        string note, CancellationToken cancellationToken = default)
    {
        var normalizedNote = note.Trim();
        if (normalizedNote.Length is < 5 or > 500)
            throw new ArgumentException("Cancellation reason must contain 5-500 characters.");
        await using var command = dataSource.CreateCommand("""
            UPDATE repository_access_certification_campaigns
            SET status = 'Cancelled', cancelled_by = @actor, cancelled_at = now(),
                cancellation_note = @note, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant_id AND campaign_id = @campaign_id
              AND status IN ('Scheduled', 'Active') AND row_version = @expected_version
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("campaign_id", campaignId);
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        command.Parameters.AddWithValue("actor", cancelledBy);
        command.Parameters.AddWithValue("note", normalizedNote);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new RepositoryPermissionConcurrencyException("The certification campaign changed or can no longer be cancelled. Refresh and try again.");
        return (await ListAsync(tenantId, cancellationToken)).Single(value => value.CampaignId == campaignId);
    }

    public async ValueTask<IReadOnlyList<RepositoryAccessCertificationTemplate>> ListTemplatesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT template_id, tenant_id, name, room_id, folder_id, resource_name,
                   interval_months, review_window_days, next_run_at, last_generated_at,
                   is_active, row_version
            FROM repository_access_certification_templates
            WHERE tenant_id = @tenant_id
            ORDER BY is_active DESC, next_run_at, lower(name)
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<RepositoryAccessCertificationTemplate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadTemplate(reader));
        return values;
    }

    public async ValueTask<RepositoryAccessCertificationTemplate> SaveTemplateAsync(
        SaveRepositoryAccessCertificationTemplateCommand value, CancellationToken cancellationToken = default)
    {
        var name = value.Name.Trim();
        if (name.Length is < 3 or > 160) throw new ArgumentException("Template name must contain 3-160 characters.");
        if (value.IntervalMonths is not (1 or 3 or 6 or 12)) throw new ArgumentException("Choose a monthly, quarterly, semiannual, or annual cadence.");
        if (value.ReviewWindowDays is < 1 or > 90) throw new ArgumentException("Review window must be between 1 and 90 days.");
        var nextRunAt = value.NextRunAt;
        if (nextRunAt < DateTimeOffset.UtcNow.AddMinutes(-5))
        {
            if (value.TemplateId is null) throw new ArgumentException("Next run cannot be in the past.");
            if (value.IsActive) nextRunAt = DateTimeOffset.UtcNow;
        }
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var resourceName = await FindResourceNameAsync(connection, transaction, value.TenantId, value.RoomId, value.FolderId, cancellationToken)
            ?? throw new ArgumentException("The selected room or folder is unavailable.");
        var templateId = value.TemplateId ?? Guid.NewGuid();
        var sql = value.TemplateId is null
            ? """
              INSERT INTO repository_access_certification_templates
                  (template_id, tenant_id, name, room_id, folder_id, resource_name, interval_months,
                   review_window_days, next_run_at, is_active, created_by, updated_by)
              VALUES (@template_id, @tenant_id, @name, @room_id, @folder_id, @resource_name, @interval_months,
                      @review_window_days, @next_run_at, @is_active, @updated_by, @updated_by)
              """
            : """
              UPDATE repository_access_certification_templates
              SET name = @name, room_id = @room_id, folder_id = @folder_id, resource_name = @resource_name,
                  interval_months = @interval_months, review_window_days = @review_window_days,
                  next_run_at = @next_run_at, is_active = @is_active, updated_by = @updated_by,
                  updated_at = now(), row_version = row_version + 1
              WHERE tenant_id = @tenant_id AND template_id = @template_id AND row_version = @expected_version
              """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddLocation(command, value.TenantId, value.RoomId, value.FolderId);
        command.Parameters.AddWithValue("template_id", templateId);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("resource_name", resourceName);
        command.Parameters.AddWithValue("interval_months", value.IntervalMonths);
        command.Parameters.AddWithValue("review_window_days", value.ReviewWindowDays);
        command.Parameters.AddWithValue("next_run_at", nextRunAt);
        command.Parameters.AddWithValue("is_active", value.IsActive);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
        if (value.TemplateId is not null) command.Parameters.AddWithValue("expected_version", value.ExpectedVersion ?? 0);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new RepositoryPermissionConcurrencyException("The recurring template changed in another session. Refresh and try again.");
        await transaction.CommitAsync(cancellationToken);
        return (await ListTemplatesAsync(value.TenantId, cancellationToken)).Single(item => item.TemplateId == templateId);
    }

    public async ValueTask<int> GenerateDueCampaignsAsync(CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT template_id, tenant_id, name, room_id, folder_id, resource_name,
                   interval_months, review_window_days, next_run_at, last_generated_at,
                   is_active, row_version
            FROM repository_access_certification_templates
            WHERE is_active AND next_run_at <= now()
            ORDER BY next_run_at LIMIT 100
            """);
        var due = new List<RepositoryAccessCertificationTemplate>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken)) due.Add(ReadTemplate(reader));
        var generated = 0;
        foreach (var template in due)
        {
            try
            {
                var startsAt = DateTimeOffset.UtcNow;
                await CreateAsync(new(template.TenantId, $"{template.Name} · {template.NextRunAt:yyyy-MM-dd}",
                    template.RoomId, template.FolderId, startsAt, startsAt.AddDays(template.ReviewWindowDays),
                    "certification-scheduler", template.TemplateId, template.NextRunAt), cancellationToken);
                generated++;
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation) { }
            await using var advance = dataSource.CreateCommand("""
                UPDATE repository_access_certification_templates
                SET last_generated_at = @cycle_at,
                    next_run_at = @cycle_at + make_interval(months => interval_months),
                    updated_at = now(), updated_by = 'certification-scheduler', row_version = row_version + 1
                WHERE template_id = @template_id AND next_run_at = @cycle_at
                """);
            advance.Parameters.AddWithValue("template_id", template.TemplateId);
            advance.Parameters.AddWithValue("cycle_at", template.NextRunAt);
            await advance.ExecuteNonQueryAsync(cancellationToken);
        }
        return generated;
    }

    public async ValueTask<IReadOnlyList<RepositoryAccessCertificationNotificationCandidate>> SweepAsync(
        CancellationToken cancellationToken = default)
    {
        await using (var activate = dataSource.CreateCommand("""
            UPDATE repository_access_certification_campaigns SET status = 'Active', updated_at = now(), row_version = row_version + 1
            WHERE status = 'Scheduled' AND starts_at <= now()
            """)) await activate.ExecuteNonQueryAsync(cancellationToken);
        await using (var complete = dataSource.CreateCommand("""
            UPDATE repository_access_certification_campaigns campaign
            SET status = 'Completed', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE status = 'Active' AND NOT EXISTS (
                SELECT 1 FROM repository_access_certification_items item
                WHERE item.campaign_id = campaign.campaign_id AND item.decision = 'Pending')
            """)) await complete.ExecuteNonQueryAsync(cancellationToken);
        await using var command = dataSource.CreateCommand("""
            SELECT campaign.tenant_id, campaign.campaign_id, campaign.room_id, campaign.folder_id,
                   CASE WHEN campaign.due_at < now() THEN 'Overdue'
                        WHEN campaign.due_at <= now() + interval '7 days' THEN 'DueSoon' ELSE 'Started' END,
                   CASE WHEN campaign.due_at < now() THEN 'Access certification overdue'
                        WHEN campaign.due_at <= now() + interval '7 days' THEN 'Access certification due soon'
                        ELSE 'Access certification assigned' END,
                   campaign.name || ' for ' || campaign.resource_name || ' has ' ||
                     count(*) FILTER (WHERE item.decision = 'Pending') || ' access entries awaiting review.',
                   campaign.due_at < now(), campaign.reviewer_user_ids
            FROM repository_access_certification_campaigns campaign
            JOIN repository_access_certification_items item ON item.campaign_id = campaign.campaign_id
            WHERE campaign.status = 'Active'
            GROUP BY campaign.campaign_id HAVING count(*) FILTER (WHERE item.decision = 'Pending') > 0
            ORDER BY campaign.due_at LIMIT 2000
            """);
        var values = new List<RepositoryAccessCertificationNotificationCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(
            reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7),
            reader.GetFieldValue<Guid[]>(8)));
        return values;
    }

    private static async ValueTask SnapshotPermanentAccessAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CreateRepositoryAccessCertificationCommand value,
        Guid campaignId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            WITH RECURSIVE descendants AS (
                SELECT folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                UNION ALL
                SELECT child.folder_id FROM repository_folders child
                JOIN descendants parent ON child.parent_folder_id = parent.folder_id
                WHERE child.tenant_id = @tenant_id AND child.room_id = @room_id
            ), ancestors AS (
                SELECT folder_id, parent_folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                UNION ALL
                SELECT parent.folder_id, parent.parent_folder_id FROM repository_folders parent
                JOIN ancestors child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            )
            INSERT INTO repository_access_certification_items
                (certification_item_id, campaign_id, tenant_id, item_type, source_id,
                 subject_type, subject_id, subject_name, role_name, source_resource_name, snapshot_json)
            SELECT gen_random_uuid(), @campaign_id, assignment.tenant_id, 'PermanentAssignment', assignment.assignment_id,
                   assignment.subject_type, COALESCE(assignment.user_id, assignment.group_id),
                   COALESCE(account.display_name, groups.display_name), role.display_name,
                   COALESCE(folder.name, room.display_name),
                   jsonb_build_object('effect', assignment.effect, 'roleCode', role.role_code,
                                      'scopeId', scope.security_scope_id, 'capturedAt', now())
            FROM repository_access_assignments assignment
            JOIN repository_security_scopes scope ON scope.security_scope_id = assignment.security_scope_id
            JOIN rooms room ON room.tenant_id = scope.tenant_id AND room.room_id = scope.room_id
            LEFT JOIN repository_folders folder ON folder.tenant_id = scope.tenant_id AND folder.folder_id = scope.folder_id
            LEFT JOIN users account ON account.tenant_id = assignment.tenant_id AND account.user_id = assignment.user_id
            LEFT JOIN repository_groups groups ON groups.tenant_id = assignment.tenant_id AND groups.group_id = assignment.group_id
            JOIN repository_roles role ON role.repository_role_id = assignment.repository_role_id
            WHERE assignment.tenant_id = @tenant_id AND scope.room_id = @room_id AND assignment.effect = 'Allow'
              AND (@folder_id IS NULL OR scope.folder_id IS NULL OR scope.folder_id IN (SELECT folder_id FROM descendants)
                   OR scope.folder_id IN (SELECT folder_id FROM ancestors))
            ON CONFLICT DO NOTHING
            """, connection, transaction);
        AddSnapshotParameters(command, value, campaignId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask SnapshotTemporaryAccessAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CreateRepositoryAccessCertificationCommand value,
        Guid campaignId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            WITH RECURSIVE descendants AS (
                SELECT folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                UNION ALL SELECT child.folder_id FROM repository_folders child
                JOIN descendants parent ON child.parent_folder_id = parent.folder_id
                WHERE child.tenant_id = @tenant_id AND child.room_id = @room_id
            ), ancestors AS (
                SELECT folder_id, parent_folder_id FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                UNION ALL SELECT parent.folder_id, parent.parent_folder_id FROM repository_folders parent
                JOIN ancestors child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            )
            INSERT INTO repository_access_certification_items
                (certification_item_id, campaign_id, tenant_id, item_type, source_id,
                 subject_type, subject_id, subject_name, role_name, source_resource_name,
                 access_expires_at, snapshot_json)
            SELECT gen_random_uuid(), @campaign_id, grant_record.tenant_id, 'TemporaryGrant', grant_record.grant_id,
                   'User', grant_record.user_id, account.display_name, role.display_name,
                   COALESCE(folder.name, room.display_name), grant_record.expires_at,
                   jsonb_build_object('grantedAt', grant_record.granted_at, 'reviewDueAt', grant_record.review_due_at,
                                      'roleCode', role.role_code, 'capturedAt', now())
            FROM repository_temporary_access_grants grant_record
            JOIN users account ON account.tenant_id = grant_record.tenant_id AND account.user_id = grant_record.user_id
            JOIN rooms room ON room.tenant_id = grant_record.tenant_id AND room.room_id = grant_record.room_id
            LEFT JOIN repository_folders folder ON folder.tenant_id = grant_record.tenant_id AND folder.folder_id = grant_record.folder_id
            JOIN repository_roles role ON role.repository_role_id = grant_record.repository_role_id
            WHERE grant_record.tenant_id = @tenant_id AND grant_record.room_id = @room_id
              AND grant_record.status = 'Active' AND grant_record.expires_at > now()
              AND (@folder_id IS NULL OR grant_record.folder_id IS NULL
                   OR grant_record.folder_id IN (SELECT folder_id FROM descendants)
                   OR grant_record.folder_id IN (SELECT folder_id FROM ancestors))
            ON CONFLICT DO NOTHING
            """, connection, transaction);
        AddSnapshotParameters(command, value, campaignId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static RepositoryAccessCertificationCampaign ReadCampaign(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetGuid(3),
        reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetString(5), reader.GetFieldValue<DateTimeOffset>(6),
        reader.GetFieldValue<DateTimeOffset>(7), reader.GetString(8), reader.GetInt32(9), reader.GetInt32(10),
        reader.GetInt32(11), reader.GetInt32(12), reader.GetInt32(13),
        reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14), reader.GetInt64(15),
        reader.IsDBNull(16) ? null : reader.GetGuid(16),
        reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
        reader.GetFieldValue<Guid[]>(18),
        reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19),
        reader.IsDBNull(20) ? null : reader.GetString(20));

    private static RepositoryAccessCertificationTemplate ReadTemplate(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetGuid(3),
        reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetString(5), reader.GetInt32(6),
        reader.GetInt32(7), reader.GetFieldValue<DateTimeOffset>(8),
        reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9), reader.GetBoolean(10), reader.GetInt64(11));

    private static RepositoryAccessCertificationItem ReadItem(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetGuid(3), reader.GetString(4),
        reader.GetGuid(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9), reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetString(13));

    private static async ValueTask<string?> FindResourceNameAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        var sql = folderId is null
            ? "SELECT display_name FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id AND status = 'Active'"
            : "SELECT name FROM repository_folders WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id AND status = 'Active'";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddLocation(command, tenantId, roomId, folderId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static void AddLocation(NpgsqlCommand command, string tenantId, Guid roomId, Guid? folderId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.Add("folder_id", NpgsqlDbType.Uuid).Value = (object?)folderId ?? DBNull.Value;
    }

    private static void AddSnapshotParameters(NpgsqlCommand command, CreateRepositoryAccessCertificationCommand value, Guid campaignId)
    {
        AddLocation(command, value.TenantId, value.RoomId, value.FolderId);
        command.Parameters.AddWithValue("campaign_id", campaignId);
    }

    private static void AddDecisionIds(NpgsqlCommand command, DecideRepositoryAccessCertificationItemCommand value)
    {
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("campaign_id", value.CampaignId);
        command.Parameters.AddWithValue("item_id", value.CertificationItemId);
    }
}
