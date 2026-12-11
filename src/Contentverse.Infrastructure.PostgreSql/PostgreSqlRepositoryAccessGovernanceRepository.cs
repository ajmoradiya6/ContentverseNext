using System.Text.Json;
using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRepositoryAccessGovernanceRepository(NpgsqlDataSource dataSource)
    : IRepositoryAccessGovernanceRepository
{
    private const string RequestSelect = """
        SELECT req.request_id, req.requester_user_id, requester.display_name,
               req.room_id, req.folder_id, COALESCE(folder.name, room.display_name),
               req.repository_role_id, role.display_name, req.justification, req.status,
               req.requested_at, req.desired_expires_at, decider.display_name,
               req.decided_at, req.decision_note, grant_record.expires_at,
               req.required_approval_steps, req.completed_approval_steps,
               first_approver.display_name, req.first_approved_at
        FROM repository_access_requests req
        JOIN users requester ON requester.tenant_id = req.tenant_id AND requester.user_id = req.requester_user_id
        JOIN rooms room ON room.tenant_id = req.tenant_id AND room.room_id = req.room_id
        LEFT JOIN repository_folders folder ON folder.tenant_id = req.tenant_id AND folder.room_id = req.room_id AND folder.folder_id = req.folder_id
        JOIN repository_roles role ON role.repository_role_id = req.repository_role_id
        LEFT JOIN users decider ON decider.tenant_id = req.tenant_id AND decider.user_id::text = req.decided_by
        LEFT JOIN users first_approver ON first_approver.tenant_id = req.tenant_id
             AND first_approver.user_id = req.first_approved_by_user_id
        LEFT JOIN repository_temporary_access_grants grant_record ON grant_record.request_id = req.request_id
        """;

    public async ValueTask<RepositoryAccessRequestRecord> CreateRequestAsync(
        CreateRepositoryAccessRequestCommand value, CancellationToken cancellationToken = default)
    {
        var justification = value.Justification.Trim();
        if (justification.Length is < 5 or > 1000) throw new ArgumentException("Explain why access is needed in 5-1000 characters.");
        if (value.DesiredExpiresAt is { } desired && desired <= DateTimeOffset.UtcNow.AddHours(1))
            throw new ArgumentException("The requested access expiration must be in the future.");
        var (policy, maximumDays, roleCode) = await GetRulesForRoleAsync(value.TenantId, value.RepositoryRoleId, cancellationToken);
        if (value.DesiredExpiresAt is { } requestedUntil && requestedUntil > DateTimeOffset.UtcNow.AddDays(maximumDays))
            throw new ArgumentException($"This role can be requested for at most {maximumDays} days.");
        var requestId = Guid.NewGuid();
        var requiresSecondApproval = policy.SensitiveRoleCodes.Contains(roleCode, StringComparer.OrdinalIgnoreCase)
            || await LocationRequiresSecondApprovalAsync(value.TenantId, value.RoomId, value.FolderId, cancellationToken);
        await using var command = dataSource.CreateCommand("""
            INSERT INTO repository_access_requests (
                request_id, tenant_id, requester_user_id, room_id, folder_id,
                repository_role_id, justification, status, desired_expires_at, required_approval_steps)
            SELECT @request_id, @tenant_id, @user_id, @room_id, @folder_id,
                   role.repository_role_id, @justification, 'Pending', @desired_expires_at, @required_steps
            FROM repository_roles role
            WHERE role.repository_role_id = @role_id AND role.is_active
              AND (role.tenant_id IS NULL OR role.tenant_id = @tenant_id)
              AND NOT EXISTS (SELECT 1 FROM repository_role_permissions privileged
                  WHERE privileged.repository_role_id = role.repository_role_id
                    AND privileged.permission_code = 'repository.access.manage')
              AND EXISTS (SELECT 1 FROM users WHERE tenant_id = @tenant_id AND user_id = @user_id AND is_active)
              AND (
                  (@folder_id IS NULL AND EXISTS (SELECT 1 FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id AND status = 'Active'))
                  OR EXISTS (SELECT 1 FROM repository_folders WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id AND status = 'Active'))
            RETURNING request_id
            """);
        AddLocation(command, value.TenantId, value.RoomId, value.FolderId);
        command.Parameters.AddWithValue("request_id", requestId);
        command.Parameters.AddWithValue("user_id", value.RequesterUserId);
        command.Parameters.AddWithValue("role_id", value.RepositoryRoleId);
        command.Parameters.AddWithValue("justification", justification);
        command.Parameters.AddWithValue("required_steps", requiresSecondApproval ? 2 : 1);
        command.Parameters.Add("desired_expires_at", NpgsqlDbType.TimestampTz).Value = (object?)value.DesiredExpiresAt ?? DBNull.Value;
        try
        {
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
                throw new ArgumentException("The selected user, location, or role is unavailable.");
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new RepositoryAccessGovernanceException("A pending request already exists for this location.");
        }
        return (await FindRequestAsync(value.TenantId, requestId, cancellationToken))!;
    }

    public async ValueTask<IReadOnlyList<RepositoryAccessRequestRecord>> ListMyRequestsAsync(
        string tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        await ListRequestsCoreAsync(tenantId, null, userId, cancellationToken);

    public async ValueTask<IReadOnlyList<RepositoryAccessRequestRecord>> ListRequestsAsync(
        string tenantId, string? status, CancellationToken cancellationToken = default) =>
        await ListRequestsCoreAsync(tenantId, status, null, cancellationToken);

    public async ValueTask<RepositoryAccessRequestRecord?> DecideRequestAsync(
        DecideRepositoryAccessRequestCommand value, CancellationToken cancellationToken = default)
    {
        if (value.Decision is not ("Approved" or "Rejected")) throw new ArgumentException("Decision must be Approved or Rejected.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid requesterId; Guid roomId; Guid? folderId; Guid roleId; DateTimeOffset? desired;
        int requiredSteps; int completedSteps; Guid? firstApproverId;
        await using (var read = new NpgsqlCommand("""
            SELECT requester_user_id, room_id, folder_id, repository_role_id, desired_expires_at,
                   required_approval_steps, completed_approval_steps, first_approved_by_user_id
            FROM repository_access_requests
            WHERE tenant_id = @tenant_id AND request_id = @request_id AND status = 'Pending'
            FOR UPDATE
            """, connection, transaction))
        {
            read.Parameters.AddWithValue("tenant_id", value.TenantId); read.Parameters.AddWithValue("request_id", value.RequestId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            requesterId = reader.GetGuid(0); roomId = reader.GetGuid(1); folderId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
            roleId = reader.GetGuid(3); desired = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4);
            requiredSteps = reader.GetInt32(5); completedSteps = reader.GetInt32(6);
            firstApproverId = reader.IsDBNull(7) ? null : reader.GetGuid(7);
        }
        DateTimeOffset? expiresAt = null;
        var (policy, maximumDays, _) = await GetRulesForRoleAsync(value.TenantId, roleId, cancellationToken);
        if (policy.RequireDecisionNote && string.IsNullOrWhiteSpace(value.DecisionNote))
            throw new ArgumentException("The governance policy requires a decision note.");
        var isFirstStage = value.Decision == "Approved" && requiredSteps == 2 && completedSteps == 0;
        if (completedSteps > 0 && firstApproverId == value.DecidedByUserId)
            throw new ArgumentException("The second approval must be completed by a different person.");
        if (isFirstStage)
        {
            await using var first = new NpgsqlCommand("""
                UPDATE repository_access_requests SET completed_approval_steps = 1,
                    first_approved_by_user_id = @user_id, first_approved_by = @actor,
                    first_approved_at = now(), first_approval_note = @note
                WHERE tenant_id = @tenant_id AND request_id = @request_id
                """, connection, transaction);
            first.Parameters.AddWithValue("user_id", value.DecidedByUserId);
            first.Parameters.AddWithValue("actor", value.DecidedBy);
            first.Parameters.Add("note", NpgsqlDbType.Text).Value = (object?)Normalize(value.DecisionNote) ?? DBNull.Value;
            first.Parameters.AddWithValue("tenant_id", value.TenantId); first.Parameters.AddWithValue("request_id", value.RequestId);
            await first.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return await FindRequestAsync(value.TenantId, value.RequestId, cancellationToken);
        }
        if (value.Decision == "Approved")
        {
            expiresAt = value.AccessExpiresAt ?? desired ?? DateTimeOffset.UtcNow.AddDays(maximumDays);
            if (expiresAt <= DateTimeOffset.UtcNow.AddHours(1) || expiresAt > DateTimeOffset.UtcNow.AddDays(maximumDays))
                throw new ArgumentException($"Approved access must expire within {maximumDays} days.");
            await using var grant = new NpgsqlCommand("""
                INSERT INTO repository_temporary_access_grants (
                    grant_id, request_id, tenant_id, user_id, room_id, folder_id, repository_role_id,
                    status, granted_by, expires_at, review_due_at)
                VALUES (gen_random_uuid(), @request_id, @tenant_id, @user_id, @room_id, @folder_id, @role_id,
                        'Active', @decided_by, @expires_at, LEAST(@expires_at, now() + make_interval(days => @review_interval)))
                """, connection, transaction);
            AddLocation(grant, value.TenantId, roomId, folderId); grant.Parameters.AddWithValue("request_id", value.RequestId);
            grant.Parameters.AddWithValue("user_id", requesterId); grant.Parameters.AddWithValue("role_id", roleId);
            grant.Parameters.AddWithValue("decided_by", value.DecidedBy); grant.Parameters.AddWithValue("expires_at", expiresAt.Value);
            grant.Parameters.AddWithValue("review_interval", policy.ReviewIntervalDays);
            await grant.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var update = new NpgsqlCommand("""
            UPDATE repository_access_requests SET status = @decision, decided_by = @decided_by,
                decided_at = now(), decision_note = @note,
                completed_approval_steps = CASE WHEN @decision = 'Approved' THEN required_approval_steps ELSE completed_approval_steps END
            WHERE tenant_id = @tenant_id AND request_id = @request_id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("decision", value.Decision); update.Parameters.AddWithValue("decided_by", value.DecidedBy);
            update.Parameters.Add("note", NpgsqlDbType.Text).Value = (object?)Normalize(value.DecisionNote) ?? DBNull.Value;
            update.Parameters.AddWithValue("tenant_id", value.TenantId); update.Parameters.AddWithValue("request_id", value.RequestId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return await FindRequestAsync(value.TenantId, value.RequestId, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<RepositoryAccessGrantReviewRecord>> ListGrantReviewsAsync(
        string tenantId, bool dueOnly, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT grant_record.grant_id, grant_record.request_id, grant_record.user_id, users.display_name,
                   grant_record.room_id, grant_record.folder_id, COALESCE(folder.name, room.display_name),
                   grant_record.repository_role_id, role.display_name, grant_record.granted_at,
                   grant_record.expires_at, grant_record.review_due_at,
                   CASE WHEN grant_record.status = 'Active' AND grant_record.expires_at <= now() THEN 'Expired' ELSE grant_record.status END
            FROM repository_temporary_access_grants grant_record
            JOIN users ON users.tenant_id = grant_record.tenant_id AND users.user_id = grant_record.user_id
            JOIN rooms room ON room.tenant_id = grant_record.tenant_id AND room.room_id = grant_record.room_id
            LEFT JOIN repository_folders folder ON folder.tenant_id = grant_record.tenant_id AND folder.folder_id = grant_record.folder_id
            JOIN repository_roles role ON role.repository_role_id = grant_record.repository_role_id
            WHERE grant_record.tenant_id = @tenant_id
              AND (NOT @due_only OR (grant_record.status = 'Active' AND (grant_record.review_due_at <= now() + interval '30 days' OR grant_record.expires_at <= now() + interval '30 days')))
            ORDER BY CASE WHEN grant_record.status = 'Active' THEN 0 ELSE 1 END, grant_record.review_due_at, users.display_name
            LIMIT 1000
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("due_only", dueOnly);
        var values = new List<RepositoryAccessGrantReviewRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadGrant(reader));
        return values;
    }

    public async ValueTask<RepositoryAccessGrantReviewRecord?> ReviewGrantAsync(
        ReviewRepositoryAccessGrantCommand value, CancellationToken cancellationToken = default)
    {
        if (value.Decision is not ("Extend" or "Revoke")) throw new ArgumentException("Review decision must be Extend or Revoke.");
        await using var roleCommand = dataSource.CreateCommand("SELECT repository_role_id FROM repository_temporary_access_grants WHERE tenant_id = @tenant_id AND grant_id = @grant_id AND status = 'Active'");
        roleCommand.Parameters.AddWithValue("tenant_id", value.TenantId); roleCommand.Parameters.AddWithValue("grant_id", value.GrantId);
        if (await roleCommand.ExecuteScalarAsync(cancellationToken) is not Guid roleId) return null;
        var (policy, maximumDays, _) = await GetRulesForRoleAsync(value.TenantId, roleId, cancellationToken);
        if (policy.RequireDecisionNote && string.IsNullOrWhiteSpace(value.ReviewNote))
            throw new ArgumentException("The governance policy requires a review note.");
        var expires = value.ExpiresAt ?? DateTimeOffset.UtcNow.AddDays(Math.Min(90, maximumDays));
        if (value.Decision == "Extend" && (expires <= DateTimeOffset.UtcNow.AddHours(1) || expires > DateTimeOffset.UtcNow.AddDays(maximumDays)))
            throw new ArgumentException($"Extended access must expire within {maximumDays} days.");
        await using var command = dataSource.CreateCommand("""
            UPDATE repository_temporary_access_grants SET
                status = CASE WHEN @decision = 'Revoke' THEN 'Revoked' ELSE 'Active' END,
                expires_at = CASE WHEN @decision = 'Extend' THEN @expires_at ELSE expires_at END,
                review_due_at = CASE WHEN @decision = 'Extend' THEN LEAST(@expires_at, now() + make_interval(days => @review_interval)) ELSE review_due_at END,
                reviewed_by = @reviewed_by, reviewed_at = now(), review_note = @note,
                revoked_at = CASE WHEN @decision = 'Revoke' THEN now() ELSE NULL END
            WHERE tenant_id = @tenant_id AND grant_id = @grant_id AND status = 'Active'
            RETURNING grant_id
            """);
        command.Parameters.AddWithValue("decision", value.Decision); command.Parameters.AddWithValue("expires_at", expires);
        command.Parameters.AddWithValue("review_interval", policy.ReviewIntervalDays);
        command.Parameters.AddWithValue("reviewed_by", value.ReviewedBy);
        command.Parameters.Add("note", NpgsqlDbType.Text).Value = (object?)Normalize(value.ReviewNote) ?? DBNull.Value;
        command.Parameters.AddWithValue("tenant_id", value.TenantId); command.Parameters.AddWithValue("grant_id", value.GrantId);
        if (await command.ExecuteScalarAsync(cancellationToken) is null) return null;
        return (await ListGrantReviewsAsync(value.TenantId, false, cancellationToken)).FirstOrDefault(item => item.GrantId == value.GrantId);
    }

    public async ValueTask<RepositoryAccessGovernancePolicy> GetPolicyAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO repository_access_governance_policies (tenant_id)
            VALUES (@tenant_id) ON CONFLICT (tenant_id) DO UPDATE SET tenant_id = EXCLUDED.tenant_id
            RETURNING tenant_id, default_maximum_duration_days, role_maximum_duration_days_json,
                      require_decision_note, review_interval_days, reminder_days, escalation_days,
                      notify_administrators, reviewer_user_ids, sensitive_role_codes, row_version
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("Governance policy could not be loaded.");
        return ReadPolicy(reader);
    }

    public async ValueTask<RepositoryAccessGovernancePolicy> SavePolicyAsync(
        SaveRepositoryAccessGovernancePolicyCommand value, CancellationToken cancellationToken = default)
    {
        ValidatePolicy(value);
        var reviewerIds = value.ReviewerUserIds.Distinct().ToArray();
        if (value.NotifyAdministrators && reviewerIds.Length == 0)
            throw new ArgumentException("Select at least one governance reviewer when notifications are enabled.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var validate = new NpgsqlCommand("SELECT count(*) FROM users WHERE tenant_id = @tenant_id AND user_id = ANY(@ids) AND is_active", connection))
        {
            validate.Parameters.AddWithValue("tenant_id", value.TenantId);
            validate.Parameters.AddWithValue("ids", reviewerIds);
            if ((long)(await validate.ExecuteScalarAsync(cancellationToken) ?? 0L) != reviewerIds.Length)
                throw new ArgumentException("One or more selected governance reviewers are unavailable.");
        }
        var sensitiveRoles = value.SensitiveRoleCodes.Select(code => code.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await using (var validate = new NpgsqlCommand("""
            SELECT count(*) FROM repository_roles
            WHERE role_code = ANY(@codes) AND is_active AND (tenant_id IS NULL OR tenant_id = @tenant_id)
            """, connection))
        {
            validate.Parameters.AddWithValue("tenant_id", value.TenantId);
            validate.Parameters.AddWithValue("codes", sensitiveRoles);
            if ((long)(await validate.ExecuteScalarAsync(cancellationToken) ?? 0L) != sensitiveRoles.Length)
                throw new ArgumentException("One or more sensitive repository roles are unavailable.");
        }
        await using var command = new NpgsqlCommand("""
            UPDATE repository_access_governance_policies SET
                default_maximum_duration_days = @default_days,
                role_maximum_duration_days_json = @role_days,
                require_decision_note = @require_note, review_interval_days = @review_interval,
                reminder_days = @reminder_days, escalation_days = @escalation_days,
                notify_administrators = @notify, reviewer_user_ids = @reviewers,
                sensitive_role_codes = @sensitive_roles,
                row_version = row_version + 1, updated_by = @updated_by, updated_at = now()
            WHERE tenant_id = @tenant_id AND row_version = @expected_version
            RETURNING tenant_id, default_maximum_duration_days, role_maximum_duration_days_json,
                      require_decision_note, review_interval_days, reminder_days, escalation_days,
                      notify_administrators, reviewer_user_ids, sensitive_role_codes, row_version
            """, connection);
        command.Parameters.AddWithValue("tenant_id", value.TenantId); command.Parameters.AddWithValue("default_days", value.DefaultMaximumDurationDays);
        command.Parameters.AddWithValue("role_days", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.RoleMaximumDurationDays));
        command.Parameters.AddWithValue("require_note", value.RequireDecisionNote); command.Parameters.AddWithValue("review_interval", value.ReviewIntervalDays);
        command.Parameters.AddWithValue("reminder_days", value.ReminderDays); command.Parameters.AddWithValue("escalation_days", value.EscalationDays);
        command.Parameters.AddWithValue("notify", value.NotifyAdministrators); command.Parameters.AddWithValue("reviewers", reviewerIds);
        command.Parameters.AddWithValue("sensitive_roles", sensitiveRoles);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy); command.Parameters.AddWithValue("expected_version", value.ExpectedVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new RepositoryPermissionConcurrencyException("The governance policy changed in another session.");
        return ReadPolicy(reader);
    }

    public async ValueTask<IReadOnlyList<RepositoryGovernanceNotificationCandidate>> ListNotificationCandidatesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            WITH reviewers AS (
                SELECT policy.*, unnest(policy.reviewer_user_ids) AS reviewer_user_id
                FROM repository_access_governance_policies policy
                WHERE policy.notify_administrators AND cardinality(policy.reviewer_user_ids) > 0
            ), candidates AS (
                SELECT reviewers.tenant_id, reviewers.reviewer_user_id, req.room_id, req.folder_id,
                       CASE
                           WHEN req.requested_at <= now() - make_interval(days => reviewers.reminder_days + reviewers.escalation_days) THEN 'RequestEscalation'
                           WHEN req.requested_at <= now() - make_interval(days => reviewers.reminder_days) THEN 'RequestReminder'
                           WHEN req.completed_approval_steps > 0 THEN 'SecondApproval'
                           ELSE 'RequestNew'
                       END AS stage,
                       'RepositoryAccessRequest' AS entity_type, req.request_id AS entity_id,
                       CASE WHEN req.requested_at <= now() - make_interval(days => reviewers.reminder_days + reviewers.escalation_days)
                            THEN 'Overdue access request'
                            WHEN req.completed_approval_steps > 0 THEN 'Second approval required'
                            ELSE 'Access request awaiting review' END AS title,
                       requester.display_name || ' requested ' || role.display_name || ' access to ' || COALESCE(folder.name, room.display_name) AS message,
                       req.requested_at <= now() - make_interval(days => reviewers.reminder_days + reviewers.escalation_days) AS urgent,
                       req.completed_approval_steps > 0 AS route_to_governance
                FROM reviewers
                JOIN repository_access_requests req ON req.tenant_id = reviewers.tenant_id AND req.status = 'Pending'
                JOIN users requester ON requester.tenant_id = req.tenant_id AND requester.user_id = req.requester_user_id
                JOIN rooms room ON room.tenant_id = req.tenant_id AND room.room_id = req.room_id
                LEFT JOIN repository_folders folder ON folder.tenant_id = req.tenant_id AND folder.folder_id = req.folder_id
                JOIN repository_roles role ON role.repository_role_id = req.repository_role_id
                UNION ALL
                SELECT reviewers.tenant_id, reviewers.reviewer_user_id, grant_record.room_id, grant_record.folder_id,
                       CASE WHEN grant_record.review_due_at <= now() - make_interval(days => reviewers.escalation_days)
                            THEN 'ReviewEscalation' ELSE 'ReviewReminder' END,
                       'RepositoryAccessGrant', grant_record.grant_id,
                       CASE WHEN grant_record.review_due_at <= now() - make_interval(days => reviewers.escalation_days)
                            THEN 'Overdue access review' ELSE 'Access review due soon' END,
                       users.display_name || '''s ' || role.display_name || ' access to ' || COALESCE(folder.name, room.display_name) || ' needs review',
                       grant_record.review_due_at <= now() - make_interval(days => reviewers.escalation_days), false
                FROM reviewers
                JOIN repository_temporary_access_grants grant_record ON grant_record.tenant_id = reviewers.tenant_id
                     AND grant_record.status = 'Active' AND grant_record.expires_at > now()
                     AND grant_record.review_due_at <= now() + make_interval(days => reviewers.reminder_days)
                JOIN users ON users.tenant_id = grant_record.tenant_id AND users.user_id = grant_record.user_id
                JOIN rooms room ON room.tenant_id = grant_record.tenant_id AND room.room_id = grant_record.room_id
                LEFT JOIN repository_folders folder ON folder.tenant_id = grant_record.tenant_id AND folder.folder_id = grant_record.folder_id
                JOIN repository_roles role ON role.repository_role_id = grant_record.repository_role_id
            )
            SELECT tenant_id, reviewer_user_id, room_id, folder_id, stage, entity_type, entity_id, title, message, urgent,
                   route_to_governance
            FROM candidates ORDER BY urgent DESC, tenant_id, entity_id LIMIT 5000
            """);
        var values = new List<RepositoryGovernanceNotificationCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(
            reader.GetString(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetString(4), reader.GetString(5), reader.GetGuid(6),
            reader.GetString(7), reader.GetString(8), "/access-approvals", reader.GetBoolean(9), reader.GetBoolean(10)));
        return values;
    }

    public async ValueTask<bool> CanCompleteSecondApprovalAsync(
        string tenantId, Guid requestId, Guid userId, string actorId, bool isTenantAdministrator,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT req.completed_approval_steps = 1 AND req.required_approval_steps = 2
                   AND req.first_approved_by_user_id <> @user_id
                   AND (account.user_id = ANY(policy.reviewer_user_ids)
                        OR (cardinality(policy.reviewer_user_ids) = 0 AND @is_admin))
            FROM repository_access_requests req
            JOIN repository_access_governance_policies policy ON policy.tenant_id = req.tenant_id
            JOIN users account ON account.tenant_id = req.tenant_id AND account.user_id = @user_id AND account.is_active
            WHERE req.tenant_id = @tenant_id AND req.request_id = @request_id AND req.status = 'Pending'
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("request_id", requestId);
        command.Parameters.AddWithValue("user_id", userId); command.Parameters.AddWithValue("is_admin", isTenantAdministrator);
        return (bool?)await command.ExecuteScalarAsync(cancellationToken) ?? false;
    }

    public async ValueTask<IReadOnlyList<Guid>> ListGovernanceReviewerUserIdsAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT reviewer FROM repository_access_governance_policies policy
            CROSS JOIN LATERAL unnest(policy.reviewer_user_ids) reviewer
            JOIN users account ON account.tenant_id = @tenant_id AND account.user_id = reviewer AND account.is_active
            WHERE policy.tenant_id = @tenant_id AND policy.notify_administrators ORDER BY reviewer
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(reader.GetGuid(0));
        return values;
    }

    private async ValueTask<IReadOnlyList<RepositoryAccessRequestRecord>> ListRequestsCoreAsync(
        string tenantId, string? status, Guid? userId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(RequestSelect + "\n" + """
            WHERE req.tenant_id = @tenant_id
              AND (@status IS NULL OR req.status = @status)
              AND (@user_id IS NULL OR req.requester_user_id = @user_id)
            ORDER BY CASE req.status WHEN 'Pending' THEN 0 ELSE 1 END, req.requested_at DESC LIMIT 1000
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.Add("status", NpgsqlDbType.Text).Value = (object?)Normalize(status) ?? DBNull.Value;
        command.Parameters.Add("user_id", NpgsqlDbType.Uuid).Value = (object?)userId ?? DBNull.Value;
        var values = new List<RepositoryAccessRequestRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadRequest(reader));
        return values;
    }

    private async ValueTask<RepositoryAccessRequestRecord?> FindRequestAsync(string tenantId, Guid requestId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(RequestSelect + "\nWHERE req.tenant_id = @tenant_id AND req.request_id = @request_id");
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("request_id", requestId);
        await using var reader = await command.ExecuteReaderAsync(ct); return await reader.ReadAsync(ct) ? ReadRequest(reader) : null;
    }

    private static RepositoryAccessRequestRecord ReadRequest(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetGuid(4),
        reader.GetString(5), reader.GetGuid(6), reader.GetString(7), reader.GetString(8), reader.GetString(9),
        reader.GetFieldValue<DateTimeOffset>(10), reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
        reader.IsDBNull(12) ? null : reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
        reader.IsDBNull(14) ? null : reader.GetString(14), reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
        reader.GetInt32(16), reader.GetInt32(17), reader.IsDBNull(18) ? null : reader.GetString(18),
        reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19));
    private static RepositoryAccessGrantReviewRecord ReadGrant(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetGuid(4),
        reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetString(6), reader.GetGuid(7), reader.GetString(8),
        reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10), reader.GetFieldValue<DateTimeOffset>(11), reader.GetString(12));
    private static RepositoryAccessGovernancePolicy ReadPolicy(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetInt32(1),
        JsonSerializer.Deserialize<Dictionary<string, int>>(reader.GetString(2)) ?? [],
        reader.GetFieldValue<string[]>(9), reader.GetBoolean(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6),
        reader.GetBoolean(7), reader.GetFieldValue<Guid[]>(8), reader.GetInt64(10));
    private async ValueTask<(RepositoryAccessGovernancePolicy Policy, int MaximumDays, string RoleCode)> GetRulesForRoleAsync(
        string tenantId, Guid roleId, CancellationToken cancellationToken)
    {
        var policy = await GetPolicyAsync(tenantId, cancellationToken);
        await using var command = dataSource.CreateCommand("SELECT role_code FROM repository_roles WHERE repository_role_id = @role_id AND is_active AND (tenant_id IS NULL OR tenant_id = @tenant_id)");
        command.Parameters.AddWithValue("role_id", roleId); command.Parameters.AddWithValue("tenant_id", tenantId);
        var roleCode = await command.ExecuteScalarAsync(cancellationToken) as string
            ?? throw new ArgumentException("The selected repository role is unavailable.");
        var maximum = policy.RoleMaximumDurationDays.TryGetValue(roleCode, out var configured)
            ? configured : policy.DefaultMaximumDurationDays;
        return (policy, maximum, roleCode);
    }
    private static void ValidatePolicy(SaveRepositoryAccessGovernancePolicyCommand value)
    {
        if (value.DefaultMaximumDurationDays is < 1 or > 365 || value.ReviewIntervalDays is < 1 or > 365
            || value.ReminderDays is < 1 or > 90 || value.EscalationDays is < 1 or > 90)
            throw new ArgumentException("Governance policy values are outside the supported range.");
        if (value.RoleMaximumDurationDays.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is < 1 or > 365))
            throw new ArgumentException("Role duration limits must be between 1 and 365 days.");
        if (value.SensitiveRoleCodes.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Sensitive role codes cannot be empty.");
    }
    private async ValueTask<bool> LocationRequiresSecondApprovalAsync(
        string tenantId, Guid roomId, Guid? folderId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            WITH RECURSIVE lineage AS (
                SELECT folder.folder_id, folder.parent_folder_id, 0 AS depth
                FROM repository_folders folder
                WHERE folder.tenant_id = @tenant_id AND folder.room_id = @room_id AND folder.folder_id = @folder_id
                UNION ALL
                SELECT parent.folder_id, parent.parent_folder_id, child.depth + 1
                FROM repository_folders parent JOIN lineage child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            ), candidates AS (
                SELECT scope.require_second_approval, lineage.depth
                FROM lineage JOIN repository_approval_scopes scope
                  ON scope.tenant_id = @tenant_id AND scope.room_id = @room_id AND scope.folder_id = lineage.folder_id
                UNION ALL
                SELECT scope.require_second_approval, 2147483647
                FROM repository_approval_scopes scope
                WHERE scope.tenant_id = @tenant_id AND scope.room_id = @room_id AND scope.folder_id IS NULL
            ) SELECT require_second_approval FROM candidates ORDER BY depth LIMIT 1
            """);
        AddLocation(command, tenantId, roomId, folderId);
        return (bool?)await command.ExecuteScalarAsync(cancellationToken) ?? false;
    }
    private static void AddLocation(NpgsqlCommand command, string tenantId, Guid roomId, Guid? folderId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.Add("folder_id", NpgsqlDbType.Uuid).Value = (object?)folderId ?? DBNull.Value;
    }
    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
