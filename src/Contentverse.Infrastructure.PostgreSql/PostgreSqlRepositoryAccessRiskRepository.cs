using System.Text.Json;
using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRepositoryAccessRiskRepository(NpgsqlDataSource dataSource)
    : IRepositoryAccessRiskRepository
{
    public async ValueTask<IReadOnlyList<RepositoryAccessRiskFinding>> ListAsync(
        string tenantId, string? status = null, string? severity = null, string? category = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT finding_id, tenant_id, category, severity, status, title, description, recommendation,
                   subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                   source_type, source_id, evidence_json, first_detected_at, last_detected_at,
                   acknowledged_by, acknowledged_at, resolved_at, row_version
                   , remediation_action, remediated_by, remediated_at
            FROM repository_access_risk_findings
            WHERE tenant_id = @tenant_id
              AND (@status IS NULL OR status = @status)
              AND (@severity IS NULL OR severity = @severity)
              AND (@category IS NULL OR category = @category)
            ORDER BY CASE severity WHEN 'Critical' THEN 0 WHEN 'High' THEN 1 WHEN 'Medium' THEN 2 ELSE 3 END,
                     CASE status WHEN 'Open' THEN 0 WHEN 'Acknowledged' THEN 1 ELSE 2 END,
                     last_detected_at DESC, finding_id
            LIMIT 5000
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        AddOptional(command, "status", status); AddOptional(command, "severity", severity); AddOptional(command, "category", category);
        var values = new List<RepositoryAccessRiskFinding>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    public async ValueTask<RepositoryAccessRiskScanResult> ScanAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        var detected = await DetectAsync(tenantId, cancellationToken);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var finding in detected)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO repository_access_risk_findings
                    (finding_id, tenant_id, fingerprint, category, severity, title, description, recommendation,
                     subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                     source_type, source_id, evidence_json)
                VALUES (gen_random_uuid(), @tenant_id, @fingerprint, @category, @severity, @title, @description,
                        @recommendation, @subject_type, @subject_id, @subject_name, @role_name, @room_id,
                        @folder_id, @resource_name, @source_type, @source_id, @evidence::jsonb)
                ON CONFLICT (tenant_id, fingerprint) DO UPDATE SET
                    category = EXCLUDED.category, severity = EXCLUDED.severity, title = EXCLUDED.title,
                    description = EXCLUDED.description, recommendation = EXCLUDED.recommendation,
                    subject_type = EXCLUDED.subject_type, subject_id = EXCLUDED.subject_id,
                    subject_name = EXCLUDED.subject_name, role_name = EXCLUDED.role_name,
                    room_id = EXCLUDED.room_id, folder_id = EXCLUDED.folder_id,
                    resource_name = EXCLUDED.resource_name, source_type = EXCLUDED.source_type,
                    source_id = EXCLUDED.source_id, evidence_json = EXCLUDED.evidence_json,
                    last_detected_at = now(), status = CASE
                        WHEN repository_access_risk_findings.status = 'Resolved' THEN 'Open'
                        ELSE repository_access_risk_findings.status END,
                    resolved_at = NULL, row_version = repository_access_risk_findings.row_version + 1,
                    remediation_action = CASE WHEN repository_access_risk_findings.status = 'Resolved' THEN NULL ELSE repository_access_risk_findings.remediation_action END,
                    remediated_by = CASE WHEN repository_access_risk_findings.status = 'Resolved' THEN NULL ELSE repository_access_risk_findings.remediated_by END,
                    remediated_at = CASE WHEN repository_access_risk_findings.status = 'Resolved' THEN NULL ELSE repository_access_risk_findings.remediated_at END,
                    updated_at = now()
                """, connection, transaction);
            finding.AddTo(command, tenantId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var resolve = new NpgsqlCommand("""
            UPDATE repository_access_risk_findings
            SET status = 'Resolved', resolved_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant_id AND status <> 'Resolved' AND NOT (fingerprint = ANY(@fingerprints))
            """, connection, transaction))
        {
            resolve.Parameters.AddWithValue("tenant_id", tenantId);
            resolve.Parameters.AddWithValue("fingerprints", detected.Select(value => value.Fingerprint).ToArray());
            await resolve.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        var all = await ListAsync(tenantId, cancellationToken: cancellationToken);
        return new(tenantId, detected.Count, all.Count(value => value.Status == "Open"),
            all.Count(value => value.Status == "Acknowledged"), all.Count(value => value.Status == "Resolved"),
            DateTimeOffset.UtcNow);
    }

    public async ValueTask<int> ScanAllAsync(CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("SELECT tenant_id FROM tenants WHERE status = 'Active' ORDER BY tenant_id");
        var tenants = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken)) tenants.Add(reader.GetString(0));
        var total = 0;
        foreach (var tenantId in tenants) total += (await ScanAsync(tenantId, cancellationToken)).DetectedCount;
        return total;
    }

    public async ValueTask<RepositoryAccessRiskFinding?> SetStatusAsync(
        string tenantId, Guid findingId, string status, long expectedVersion, string actor,
        CancellationToken cancellationToken = default)
    {
        if (status is not ("Open" or "Acknowledged")) throw new ArgumentException("Status must be Open or Acknowledged.");
        await using var command = dataSource.CreateCommand("""
            UPDATE repository_access_risk_findings
            SET status = @status,
                acknowledged_by = CASE WHEN @status = 'Acknowledged' THEN @actor ELSE NULL END,
                acknowledged_at = CASE WHEN @status = 'Acknowledged' THEN now() ELSE NULL END,
                row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant_id AND finding_id = @finding_id AND row_version = @expected_version
              AND status <> 'Resolved'
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("finding_id", findingId);
        command.Parameters.AddWithValue("status", status); command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return null;
        return (await ListAsync(tenantId, cancellationToken: cancellationToken)).First(value => value.FindingId == findingId);
    }

    public async ValueTask<RepositoryAccessRiskRemediationResult?> RemediateAsync(
        string tenantId, Guid findingId, string action, Guid? groupId,
        long expectedVersion, string actor, CancellationToken cancellationToken = default)
    {
        if (action is not ("Revoke" or "MoveToGroup" or "StartCertification"))
            throw new ArgumentException("Choose Revoke, MoveToGroup, or StartCertification.");
        if (action == "MoveToGroup" && groupId is null) throw new ArgumentException("Choose a destination group.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        string sourceType; Guid sourceId; string category;
        await using (var read = new NpgsqlCommand("""
            SELECT source_type, source_id, category
            FROM repository_access_risk_findings
            WHERE tenant_id = @tenant_id AND finding_id = @finding_id
              AND row_version = @expected_version AND status <> 'Resolved'
            FOR UPDATE
            """, connection, transaction))
        {
            read.Parameters.AddWithValue("tenant_id", tenantId); read.Parameters.AddWithValue("finding_id", findingId);
            read.Parameters.AddWithValue("expected_version", expectedVersion);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            sourceType = reader.GetString(0); sourceId = reader.GetGuid(1); category = reader.GetString(2);
        }
        Guid? replacementAssignmentId = null;
        if (action == "Revoke")
        {
            var sql = sourceType switch
            {
                "PermanentAssignment" => "DELETE FROM repository_access_assignments WHERE tenant_id = @tenant_id AND assignment_id = @source_id",
                "TemporaryGrant" => "UPDATE repository_temporary_access_grants SET status = 'Revoked', revoked_at = now(), reviewed_by = @actor, reviewed_at = now(), review_note = 'Revoked from access-risk remediation' WHERE tenant_id = @tenant_id AND grant_id = @source_id AND status = 'Active'",
                _ => throw new ArgumentException("This finding does not reference revocable repository access.")
            };
            await using var revoke = new NpgsqlCommand(sql, connection, transaction);
            revoke.Parameters.AddWithValue("tenant_id", tenantId); revoke.Parameters.AddWithValue("source_id", sourceId);
            if (sourceType == "TemporaryGrant") revoke.Parameters.AddWithValue("actor", actor);
            await revoke.ExecuteNonQueryAsync(cancellationToken);
        }
        else if (action == "MoveToGroup")
        {
            if (sourceType != "PermanentAssignment" || category != "DirectAssignment")
                throw new ArgumentException("Only a direct permanent user assignment can be moved to a group.");
            Guid scopeId; Guid roleId; string effect;
            await using (var readAssignment = new NpgsqlCommand("""
                SELECT security_scope_id, repository_role_id, effect
                FROM repository_access_assignments
                WHERE tenant_id = @tenant_id AND assignment_id = @source_id AND subject_type = 'User'
                FOR UPDATE
                """, connection, transaction))
            {
                readAssignment.Parameters.AddWithValue("tenant_id", tenantId); readAssignment.Parameters.AddWithValue("source_id", sourceId);
                await using var reader = await readAssignment.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("The direct assignment no longer exists.");
                scopeId = reader.GetGuid(0); roleId = reader.GetGuid(1); effect = reader.GetString(2);
            }
            await using (var validateGroup = new NpgsqlCommand("""
                SELECT 1 FROM repository_groups WHERE tenant_id = @tenant_id AND group_id = @group_id AND is_active
                """, connection, transaction))
            {
                validateGroup.Parameters.AddWithValue("tenant_id", tenantId); validateGroup.Parameters.AddWithValue("group_id", groupId!.Value);
                if (await validateGroup.ExecuteScalarAsync(cancellationToken) is null) throw new ArgumentException("The selected group is unavailable.");
            }
            await using (var existing = new NpgsqlCommand("""
                SELECT repository_role_id, effect FROM repository_access_assignments
                WHERE security_scope_id = @scope_id AND subject_type = 'Group' AND group_id = @group_id
                FOR UPDATE
                """, connection, transaction))
            {
                existing.Parameters.AddWithValue("scope_id", scopeId); existing.Parameters.AddWithValue("group_id", groupId!.Value);
                await using var reader = await existing.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken)
                    && (reader.IsDBNull(0) || reader.GetGuid(0) != roleId || reader.GetString(1) != effect))
                    throw new InvalidOperationException("The selected group already has a different assignment at this location.");
                if (!reader.HasRows)
                {
                    replacementAssignmentId = Guid.NewGuid();
                }
            }
            if (replacementAssignmentId is Guid replacementId)
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO repository_access_assignments
                        (assignment_id, security_scope_id, tenant_id, subject_type, group_id,
                         repository_role_id, effect, created_by)
                    VALUES (@assignment_id, @scope_id, @tenant_id, 'Group', @group_id,
                            @role_id, @effect, @actor)
                    """, connection, transaction);
                insert.Parameters.AddWithValue("assignment_id", replacementId); insert.Parameters.AddWithValue("scope_id", scopeId);
                insert.Parameters.AddWithValue("tenant_id", tenantId); insert.Parameters.AddWithValue("group_id", groupId!.Value);
                insert.Parameters.AddWithValue("role_id", roleId); insert.Parameters.AddWithValue("effect", effect);
                insert.Parameters.AddWithValue("actor", actor); await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var removeDirect = new NpgsqlCommand(
                "DELETE FROM repository_access_assignments WHERE tenant_id = @tenant_id AND assignment_id = @source_id", connection, transaction);
            removeDirect.Parameters.AddWithValue("tenant_id", tenantId); removeDirect.Parameters.AddWithValue("source_id", sourceId);
            await removeDirect.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var update = new NpgsqlCommand("""
            UPDATE repository_access_risk_findings
            SET status = CASE WHEN @action = 'StartCertification' THEN 'Acknowledged' ELSE 'Resolved' END,
                acknowledged_by = @actor, acknowledged_at = now(),
                resolved_at = CASE WHEN @action = 'StartCertification' THEN NULL ELSE now() END,
                remediation_action = @action, remediated_by = @actor, remediated_at = now(),
                row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant_id AND finding_id = @finding_id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant_id", tenantId); update.Parameters.AddWithValue("finding_id", findingId);
            update.Parameters.AddWithValue("action", action); update.Parameters.AddWithValue("actor", actor);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        var finding = (await ListAsync(tenantId, cancellationToken: cancellationToken)).First(value => value.FindingId == findingId);
        return new(finding, action, replacementAssignmentId);
    }

    private async ValueTask<List<DetectedRisk>> DetectAsync(string tenantId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(DetectionSql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<DetectedRisk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.IsDBNull(11) ? null : reader.GetGuid(11),
            reader.IsDBNull(12) ? null : reader.GetString(12), reader.GetString(13), reader.GetGuid(14), reader.GetString(15)));
        return values;
    }

    private static RepositoryAccessRiskFinding Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetGuid(12),
        reader.IsDBNull(13) ? null : reader.GetGuid(13), reader.IsDBNull(14) ? null : reader.GetString(14),
        reader.GetString(15), reader.GetGuid(16), JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(17)) ?? [],
        reader.GetFieldValue<DateTimeOffset>(18), reader.GetFieldValue<DateTimeOffset>(19),
        reader.IsDBNull(20) ? null : reader.GetString(20), reader.IsDBNull(21) ? null : reader.GetFieldValue<DateTimeOffset>(21),
        reader.IsDBNull(22) ? null : reader.GetFieldValue<DateTimeOffset>(22), reader.GetInt64(23),
        reader.IsDBNull(24) ? null : reader.GetString(24), reader.IsDBNull(25) ? null : reader.GetString(25),
        reader.IsDBNull(26) ? null : reader.GetFieldValue<DateTimeOffset>(26));

    private static void AddOptional(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(name, NpgsqlDbType.Text).Value = string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private sealed record DetectedRisk(
        string Fingerprint, string Category, string Severity, string Title, string Description, string Recommendation,
        string? SubjectType, Guid? SubjectId, string? SubjectName, string? RoleName, Guid? RoomId, Guid? FolderId,
        string? ResourceName, string SourceType, Guid SourceId, string Evidence)
    {
        public void AddTo(NpgsqlCommand command, string tenantId)
        {
            command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("fingerprint", Fingerprint);
            command.Parameters.AddWithValue("category", Category); command.Parameters.AddWithValue("severity", Severity);
            command.Parameters.AddWithValue("title", Title); command.Parameters.AddWithValue("description", Description);
            command.Parameters.AddWithValue("recommendation", Recommendation);
            command.Parameters.Add("subject_type", NpgsqlDbType.Text).Value = (object?)SubjectType ?? DBNull.Value;
            command.Parameters.Add("subject_id", NpgsqlDbType.Uuid).Value = (object?)SubjectId ?? DBNull.Value;
            command.Parameters.Add("subject_name", NpgsqlDbType.Text).Value = (object?)SubjectName ?? DBNull.Value;
            command.Parameters.Add("role_name", NpgsqlDbType.Text).Value = (object?)RoleName ?? DBNull.Value;
            command.Parameters.Add("room_id", NpgsqlDbType.Uuid).Value = (object?)RoomId ?? DBNull.Value;
            command.Parameters.Add("folder_id", NpgsqlDbType.Uuid).Value = (object?)FolderId ?? DBNull.Value;
            command.Parameters.Add("resource_name", NpgsqlDbType.Text).Value = (object?)ResourceName ?? DBNull.Value;
            command.Parameters.AddWithValue("source_type", SourceType); command.Parameters.AddWithValue("source_id", SourceId);
            command.Parameters.AddWithValue("evidence", Evidence);
        }
    }

    private const string DetectionSql = """
        WITH assignment_base AS (
            SELECT assignment.assignment_id AS source_id, assignment.subject_type,
                   COALESCE(assignment.user_id, assignment.group_id) AS subject_id,
                   COALESCE(account.display_name, group_record.display_name) AS subject_name,
                   account.is_active AS user_active, account.created_at AS user_created_at,
                   role.repository_role_id, role.role_code, role.display_name AS role_name,
                   assignment.effect, scope.room_id, scope.folder_id,
                   COALESCE(folder.name, room.display_name) AS resource_name,
                   EXISTS (SELECT 1 FROM repository_role_permissions permission
                           WHERE permission.repository_role_id = role.repository_role_id
                             AND permission.permission_code = 'repository.access.manage') AS privileged,
                   COALESCE(role.role_code = ANY(policy.sensitive_role_codes), false) AS sensitive,
                   (SELECT max(event.occurred_at) FROM audit_events event
                    WHERE event.tenant_id = assignment.tenant_id AND event.user_id = assignment.user_id::text) AS last_activity
            FROM repository_access_assignments assignment
            JOIN repository_security_scopes scope ON scope.security_scope_id = assignment.security_scope_id
            JOIN rooms room ON room.tenant_id = scope.tenant_id AND room.room_id = scope.room_id
            LEFT JOIN repository_folders folder ON folder.tenant_id = scope.tenant_id AND folder.folder_id = scope.folder_id
            LEFT JOIN users account ON account.tenant_id = assignment.tenant_id AND account.user_id = assignment.user_id
            LEFT JOIN repository_groups group_record ON group_record.tenant_id = assignment.tenant_id AND group_record.group_id = assignment.group_id
            LEFT JOIN repository_roles role ON role.repository_role_id = assignment.repository_role_id
            LEFT JOIN repository_access_governance_policies policy ON policy.tenant_id = assignment.tenant_id
            WHERE assignment.tenant_id = @tenant_id
        ), detected AS (
            SELECT 'inactive:' || source_id, 'InactiveAccount', 'Critical', 'Inactive user retains repository access',
                   subject_name || ' is inactive but still has ' || role_name || ' access to ' || resource_name || '.',
                   'Remove the direct assignment or transfer required access to an active group.',
                   subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                   'PermanentAssignment', source_id, jsonb_build_object('accountStatus','Inactive','effect',effect)::text evidence
            FROM assignment_base WHERE subject_type = 'User' AND effect = 'Allow' AND user_active = false
            UNION ALL
            SELECT 'dormant:' || source_id, 'DormantAccount', 'Medium', 'No recent activity for directly assigned user',
                   subject_name || ' has direct ' || role_name || ' access but no recorded activity in the last 90 days.',
                   'Confirm that the user still needs access; prefer a managed group if access remains required.',
                   subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                   'PermanentAssignment', source_id, jsonb_build_object('lastRecordedActivity',COALESCE(last_activity::text,'None'),'thresholdDays','90')::text
            FROM assignment_base WHERE subject_type = 'User' AND effect = 'Allow' AND user_active
              AND user_created_at < now() - interval '90 days' AND COALESCE(last_activity, user_created_at) < now() - interval '90 days'
            UNION ALL
            SELECT 'privileged:' || source_id, 'PrivilegedAccess',
                   CASE WHEN subject_type = 'User' THEN 'Critical' ELSE 'High' END,
                   'Repository access-management privilege assigned',
                   subject_name || ' can manage repository access at ' || resource_name || ' through role ' || role_name || '.',
                   'Validate least privilege and require periodic certification for this assignment.',
                   subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                   'PermanentAssignment', source_id, jsonb_build_object('permission','repository.access.manage','effect',effect)::text
            FROM assignment_base WHERE effect = 'Allow' AND privileged
            UNION ALL
            SELECT 'sensitive:' || source_id, 'SensitiveRole', 'High', 'Sensitive role requires focused review',
                   subject_name || ' has governance-designated sensitive role ' || role_name || ' at ' || resource_name || '.',
                   'Confirm business ownership and include this location in a recurring certification campaign.',
                   subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                   'PermanentAssignment', source_id, jsonb_build_object('roleCode',role_code,'policy','Sensitive role')::text
            FROM assignment_base WHERE effect = 'Allow' AND sensitive
            UNION ALL
            SELECT 'direct:' || source_id, 'DirectAssignment', 'Low', 'Direct user assignment bypasses group lifecycle',
                   subject_name || ' receives ' || role_name || ' directly at ' || resource_name || '.',
                   'Move stable access to a native or directory group; keep direct access only as a documented exception.',
                   subject_type, subject_id, subject_name, role_name, room_id, folder_id, resource_name,
                   'PermanentAssignment', source_id, jsonb_build_object('assignmentType','Direct user','effect',effect)::text
            FROM assignment_base WHERE subject_type = 'User' AND effect = 'Allow' AND user_active
            UNION ALL
            SELECT 'conflict:' || base.source_id, 'ConflictingRules', 'High', 'Conflicting direct rules in one room',
                   base.subject_name || ' has both allow and no-access assignments within room ' || room.display_name || '.',
                   'Review folder inheritance and retain only intentional, documented exceptions.',
                   base.subject_type, base.subject_id, base.subject_name, base.role_name, base.room_id, base.folder_id,
                   base.resource_name, 'PermanentAssignment', base.source_id,
                   jsonb_build_object('room',room.display_name,'currentEffect',base.effect,'otherEffect',other.effect)::text
            FROM assignment_base base JOIN assignment_base other
              ON other.subject_type = 'User' AND other.subject_id = base.subject_id AND other.room_id = base.room_id
             AND other.effect <> base.effect AND other.source_id <> base.source_id
            JOIN rooms room ON room.tenant_id = @tenant_id AND room.room_id = base.room_id
            WHERE base.subject_type = 'User'
            UNION ALL
            SELECT 'temporary:' || grant_record.grant_id, 'OverdueTemporaryAccess',
                   CASE WHEN grant_record.expires_at <= now() THEN 'Critical' ELSE 'High' END,
                   CASE WHEN grant_record.expires_at <= now() THEN 'Expired temporary access remains active' ELSE 'Temporary access review is overdue' END,
                   account.display_name || ' has temporary ' || role.display_name || ' access at ' ||
                     COALESCE(folder.name, room.display_name) || ' requiring attention.',
                   'Revoke the grant or complete a documented extension review.', 'User', account.user_id,
                   account.display_name, role.display_name, grant_record.room_id, grant_record.folder_id,
                   COALESCE(folder.name, room.display_name), 'TemporaryGrant', grant_record.grant_id,
                   jsonb_build_object('expiresAt',grant_record.expires_at::text,'reviewDueAt',grant_record.review_due_at::text)::text
            FROM repository_temporary_access_grants grant_record
            JOIN users account ON account.tenant_id = grant_record.tenant_id AND account.user_id = grant_record.user_id
            JOIN repository_roles role ON role.repository_role_id = grant_record.repository_role_id
            JOIN rooms room ON room.tenant_id = grant_record.tenant_id AND room.room_id = grant_record.room_id
            LEFT JOIN repository_folders folder ON folder.tenant_id = grant_record.tenant_id AND folder.folder_id = grant_record.folder_id
            WHERE grant_record.tenant_id = @tenant_id AND grant_record.status = 'Active'
              AND (grant_record.review_due_at < now() OR grant_record.expires_at <= now())
        )
        SELECT * FROM detected ORDER BY 1
        """;
}
