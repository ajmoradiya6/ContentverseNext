using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRepositoryApprovalDelegationRepository(NpgsqlDataSource dataSource)
    : IRepositoryApprovalDelegationRepository
{
    public async ValueTask<RepositoryApprovalDelegationResolution?> ResolveAsync(
        string tenantId, Guid roomId, Guid? folderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var resourceName = await FindResourceNameAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        if (resourceName is null) return null;
        var local = await FindLocalScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        var effective = await ResolveScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        var assignments = effective is null
            ? Array.Empty<RepositoryApprovalAssignment>()
            : await ReadAssignmentsAsync(connection, null, tenantId, effective.ScopeId, cancellationToken);
        return new(roomId, folderId, resourceName, local is not null,
            effective is null ? null : effective.FolderId is null ? "Room" : "Folder",
            effective?.FolderId ?? (effective is null ? null : roomId), effective?.Name,
            local?.Version ?? 0, effective?.RequireSecondApproval ?? false, assignments);
    }

    public async ValueTask<RepositoryApprovalDelegationResolution?> SaveAsync(
        SaveRepositoryApprovalDelegationCommand value, CancellationToken cancellationToken = default)
    {
        ValidateAssignments(value.Assignments);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await FindResourceNameAsync(connection, transaction, value.TenantId, value.RoomId, value.FolderId, cancellationToken) is null)
            return null;
        await ValidateSubjectsAsync(connection, transaction, value.TenantId, value.Assignments, cancellationToken);
        var local = await FindLocalScopeAsync(connection, transaction, value.TenantId, value.RoomId, value.FolderId, cancellationToken);
        Guid scopeId;
        if (local is null)
        {
            if (value.ExpectedVersion != 0) throw Changed();
            scopeId = Guid.NewGuid();
            await using var insert = new NpgsqlCommand("""
                INSERT INTO repository_approval_scopes
                    (approval_scope_id, tenant_id, room_id, folder_id, require_second_approval, updated_by)
                VALUES (@scope_id, @tenant_id, @room_id, @folder_id, @require_second, @updated_by)
                """, connection, transaction);
            AddLocation(insert, value.TenantId, value.RoomId, value.FolderId);
            insert.Parameters.AddWithValue("scope_id", scopeId);
            insert.Parameters.AddWithValue("require_second", value.RequireSecondApproval);
            insert.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            scopeId = local.ScopeId;
            await using var update = new NpgsqlCommand("""
                UPDATE repository_approval_scopes
                SET require_second_approval = @require_second, row_version = row_version + 1,
                    updated_by = @updated_by, updated_at = now()
                WHERE approval_scope_id = @scope_id AND row_version = @expected_version
                RETURNING row_version
                """, connection, transaction);
            update.Parameters.AddWithValue("scope_id", scopeId);
            update.Parameters.AddWithValue("expected_version", value.ExpectedVersion);
            update.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            update.Parameters.AddWithValue("require_second", value.RequireSecondApproval);
            if (await update.ExecuteScalarAsync(cancellationToken) is null) throw Changed();
        }
        await using (var clear = new NpgsqlCommand(
            "DELETE FROM repository_approval_assignments WHERE approval_scope_id = @scope_id", connection, transaction))
        {
            clear.Parameters.AddWithValue("scope_id", scopeId);
            await clear.ExecuteNonQueryAsync(cancellationToken);
        }
        foreach (var assignment in value.Assignments)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO repository_approval_assignments
                    (approval_assignment_id, approval_scope_id, tenant_id, subject_type, user_id, group_id, created_by)
                VALUES (gen_random_uuid(), @scope_id, @tenant_id, @subject_type, @user_id, @group_id, @created_by)
                """, connection, transaction);
            insert.Parameters.AddWithValue("scope_id", scopeId);
            insert.Parameters.AddWithValue("tenant_id", value.TenantId);
            insert.Parameters.AddWithValue("subject_type", assignment.SubjectType);
            insert.Parameters.Add("user_id", NpgsqlDbType.Uuid).Value = assignment.SubjectType == "User" ? assignment.SubjectId : DBNull.Value;
            insert.Parameters.Add("group_id", NpgsqlDbType.Uuid).Value = assignment.SubjectType == "Group" ? assignment.SubjectId : DBNull.Value;
            insert.Parameters.AddWithValue("created_by", value.UpdatedBy);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return await ResolveAsync(value.TenantId, value.RoomId, value.FolderId, cancellationToken);
    }

    public async ValueTask<RepositoryApprovalDelegationResolution?> ResetAsync(
        string tenantId, Guid roomId, Guid folderId, long expectedVersion, string updatedBy,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            DELETE FROM repository_approval_scopes
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
              AND row_version = @expected_version RETURNING approval_scope_id
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", folderId);
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        if (await command.ExecuteScalarAsync(cancellationToken) is null) throw Changed();
        return await ResolveAsync(tenantId, roomId, folderId, cancellationToken);
    }

    public async ValueTask<bool> CanApproveAsync(
        string tenantId, Guid userId, Guid roomId, Guid? folderId, bool isTenantAdministrator,
        CancellationToken cancellationToken = default)
    {
        if (isTenantAdministrator) return true;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var scope = await ResolveScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        if (scope is null) return false;
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM repository_approval_assignments assignment
                LEFT JOIN repository_groups groups
                  ON groups.tenant_id = assignment.tenant_id AND groups.group_id = assignment.group_id AND groups.is_active
                WHERE assignment.tenant_id = @tenant_id AND assignment.approval_scope_id = @scope_id
                  AND ((assignment.subject_type = 'User' AND assignment.user_id = @user_id)
                    OR (assignment.subject_type = 'Group' AND (
                      (groups.source = 'Native' AND EXISTS (
                        SELECT 1 FROM repository_group_memberships membership
                        WHERE membership.tenant_id = @tenant_id AND membership.group_id = groups.group_id
                          AND membership.user_id = @user_id))
                      OR (groups.source = 'External' AND EXISTS (
                        SELECT 1 FROM repository_user_external_groups snapshot
                        WHERE snapshot.tenant_id = @tenant_id AND snapshot.user_id = @user_id
                          AND snapshot.external_group_id = groups.external_group_id))))))
            """, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("scope_id", scope.ScopeId);
        command.Parameters.AddWithValue("user_id", userId);
        return (bool?)await command.ExecuteScalarAsync(cancellationToken) ?? false;
    }

    public async ValueTask<IReadOnlyList<Guid>> ListApproverUserIdsAsync(
        string tenantId, Guid roomId, Guid? folderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var scope = await ResolveScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        if (scope is null) return await ReadFallbackReviewersAsync(connection, tenantId, cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT DISTINCT candidate.user_id FROM (
                SELECT assignment.user_id
                FROM repository_approval_assignments assignment
                WHERE assignment.tenant_id = @tenant_id AND assignment.approval_scope_id = @scope_id
                  AND assignment.subject_type = 'User'
                UNION ALL
                SELECT membership.user_id
                FROM repository_approval_assignments assignment
                JOIN repository_groups groups ON groups.tenant_id = assignment.tenant_id
                  AND groups.group_id = assignment.group_id AND groups.is_active AND groups.source = 'Native'
                JOIN repository_group_memberships membership ON membership.tenant_id = groups.tenant_id
                  AND membership.group_id = groups.group_id
                WHERE assignment.tenant_id = @tenant_id AND assignment.approval_scope_id = @scope_id
                UNION ALL
                SELECT snapshot.user_id
                FROM repository_approval_assignments assignment
                JOIN repository_groups groups ON groups.tenant_id = assignment.tenant_id
                  AND groups.group_id = assignment.group_id AND groups.is_active AND groups.source = 'External'
                JOIN repository_user_external_groups snapshot ON snapshot.tenant_id = groups.tenant_id
                  AND snapshot.external_group_id = groups.external_group_id
                WHERE assignment.tenant_id = @tenant_id AND assignment.approval_scope_id = @scope_id
            ) candidate
            JOIN users account ON account.tenant_id = @tenant_id AND account.user_id = candidate.user_id AND account.is_active
            ORDER BY candidate.user_id
            """, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("scope_id", scope.ScopeId);
        var ids = new List<Guid>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken)) ids.Add(reader.GetGuid(0));
        return ids.Count > 0 ? ids : await ReadFallbackReviewersAsync(connection, tenantId, cancellationToken);
    }

    private static async ValueTask<IReadOnlyList<Guid>> ReadFallbackReviewersAsync(
        NpgsqlConnection connection, string tenantId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT unnest(reviewer_user_ids) FROM repository_access_governance_policies
            WHERE tenant_id = @tenant_id AND notify_administrators
            """, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) ids.Add(reader.GetGuid(0));
        return ids;
    }

    private static async ValueTask<ResolvedScope?> ResolveScopeAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            WITH RECURSIVE lineage AS (
                SELECT folder.folder_id, folder.parent_folder_id, folder.name, 0 AS depth
                FROM repository_folders folder
                WHERE folder.tenant_id = @tenant_id AND folder.room_id = @room_id AND folder.folder_id = @folder_id
                UNION ALL
                SELECT parent.folder_id, parent.parent_folder_id, parent.name, child.depth + 1
                FROM repository_folders parent JOIN lineage child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            ), candidates AS (
                SELECT scope.approval_scope_id, scope.folder_id, scope.row_version, lineage.name,
                       scope.require_second_approval, lineage.depth
                FROM lineage JOIN repository_approval_scopes scope
                  ON scope.tenant_id = @tenant_id AND scope.room_id = @room_id AND scope.folder_id = lineage.folder_id
                UNION ALL
                SELECT scope.approval_scope_id, NULL, scope.row_version, room.display_name,
                       scope.require_second_approval, 2147483647
                FROM repository_approval_scopes scope
                JOIN rooms room ON room.tenant_id = scope.tenant_id AND room.room_id = scope.room_id
                WHERE scope.tenant_id = @tenant_id AND scope.room_id = @room_id AND scope.folder_id IS NULL
            ) SELECT approval_scope_id, folder_id, row_version, name, require_second_approval
              FROM candidates ORDER BY depth LIMIT 1
            """, connection, transaction);
        AddLocation(command, tenantId, roomId, folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetInt64(2), reader.GetString(3), reader.GetBoolean(4)) : null;
    }

    private static async ValueTask<ResolvedScope?> FindLocalScopeAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT approval_scope_id, folder_id, row_version, '', require_second_approval FROM repository_approval_scopes
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id IS NOT DISTINCT FROM @folder_id
            """, connection, transaction);
        AddLocation(command, tenantId, roomId, folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetInt64(2), reader.GetString(3), reader.GetBoolean(4)) : null;
    }

    private static async ValueTask<string?> FindResourceNameAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        var sql = folderId is null
            ? "SELECT display_name FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id"
            : "SELECT name FROM repository_folders WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddLocation(command, tenantId, roomId, folderId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static async ValueTask<IReadOnlyList<RepositoryApprovalAssignment>> ReadAssignmentsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid scopeId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT assignment.approval_assignment_id, assignment.subject_type,
                   COALESCE(assignment.user_id, assignment.group_id),
                   COALESCE(users.display_name, groups.display_name), COALESCE(groups.source, 'Canonical')
            FROM repository_approval_assignments assignment
            LEFT JOIN users ON users.tenant_id = assignment.tenant_id AND users.user_id = assignment.user_id
            LEFT JOIN repository_groups groups ON groups.tenant_id = assignment.tenant_id AND groups.group_id = assignment.group_id
            WHERE assignment.tenant_id = @tenant_id AND assignment.approval_scope_id = @scope_id
            ORDER BY CASE assignment.subject_type WHEN 'Group' THEN 0 ELSE 1 END,
                     lower(COALESCE(users.display_name, groups.display_name))
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("scope_id", scopeId);
        var result = new List<RepositoryApprovalAssignment>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4)));
        return result;
    }

    private static void ValidateAssignments(IReadOnlyCollection<(string SubjectType, Guid SubjectId)> assignments)
    {
        if (assignments.Count > 100) throw new ArgumentException("A location can contain at most 100 delegated approvers.");
        if (assignments.Any(value => value.SubjectType is not ("User" or "Group"))
            || assignments.GroupBy(value => (value.SubjectType, value.SubjectId)).Any(group => group.Count() > 1))
            throw new ArgumentException("Each valid user or group can be assigned only once.");
    }

    private static async ValueTask ValidateSubjectsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        IReadOnlyCollection<(string SubjectType, Guid SubjectId)> assignments, CancellationToken cancellationToken)
    {
        foreach (var assignment in assignments)
        {
            var sql = assignment.SubjectType == "User"
                ? "SELECT EXISTS (SELECT 1 FROM users WHERE tenant_id = @tenant_id AND user_id = @id AND is_active)"
                : "SELECT EXISTS (SELECT 1 FROM repository_groups WHERE tenant_id = @tenant_id AND group_id = @id AND is_active)";
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("id", assignment.SubjectId);
            if (!((bool?)await command.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new ArgumentException("One or more delegated approvers are unavailable.");
        }
    }

    private static void AddLocation(NpgsqlCommand command, string tenantId, Guid roomId, Guid? folderId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.Add("folder_id", NpgsqlDbType.Uuid).Value = (object?)folderId ?? DBNull.Value;
    }

    private static RepositoryPermissionConcurrencyException Changed() =>
        new("The delegated approver settings changed in another session. Refresh and try again.");

    private sealed record ResolvedScope(Guid ScopeId, Guid? FolderId, long Version, string Name, bool RequireSecondApproval);
}
