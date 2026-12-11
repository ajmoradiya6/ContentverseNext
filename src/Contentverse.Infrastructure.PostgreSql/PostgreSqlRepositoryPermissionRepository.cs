using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;
using System.Text.RegularExpressions;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRepositoryPermissionRepository(NpgsqlDataSource dataSource)
    : IRepositoryPermissionRepository
{
    public async ValueTask<IReadOnlyList<RepositoryPermissionDefinition>> ListPermissionDefinitionsAsync(
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT permission_code, display_name, description,
                   CASE WHEN permission_code = 'repository.access.manage' THEN 'Access administration'
                        WHEN permission_code LIKE 'forms.%' THEN 'Forms'
                        WHEN permission_code = 'workflow.task.participate' THEN 'Workflow'
                        WHEN permission_code IN ('document.download', 'document.print', 'document.share') THEN 'Sharing and delivery'
                        ELSE 'Content permissions' END
            FROM permissions
            WHERE is_active AND (
                permission_code LIKE 'repository.%'
                OR permission_code LIKE 'document.%'
                OR permission_code LIKE 'folder.%'
                OR permission_code LIKE 'forms.%'
                OR permission_code = 'workflow.task.participate')
            ORDER BY 4, display_name
            """;
        await using var command = dataSource.CreateCommand(sql);
        var values = new List<RepositoryPermissionDefinition>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
        return values;
    }

    public async ValueTask<IReadOnlyList<RepositoryRoomAccessOverview>> ListRoomAccessOverviewAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT room.room_id, room.room_code, room.display_name, room.description,
                   room_scope.security_scope_id IS NOT NULL,
                   COALESCE(assignment_counts.group_count, 0),
                   COALESCE(assignment_counts.user_count, 0),
                   COALESCE(assignment_counts.assignment_count, 0),
                   COALESCE(folder_counts.restricted_folder_count, 0)
            FROM rooms room
            LEFT JOIN repository_security_scopes room_scope
              ON room_scope.tenant_id = room.tenant_id
             AND room_scope.room_id = room.room_id
             AND room_scope.folder_id IS NULL
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE assignment.subject_type = 'Group') AS group_count,
                       count(*) FILTER (WHERE assignment.subject_type = 'User') AS user_count,
                       count(*) AS assignment_count
                FROM repository_access_assignments assignment
                WHERE assignment.tenant_id = room.tenant_id
                  AND assignment.security_scope_id = room_scope.security_scope_id
            ) assignment_counts ON true
            LEFT JOIN LATERAL (
                SELECT count(*) AS restricted_folder_count
                FROM repository_security_scopes scope
                WHERE scope.tenant_id = room.tenant_id
                  AND scope.room_id = room.room_id
                  AND scope.folder_id IS NOT NULL
            ) folder_counts ON true
            WHERE room.tenant_id = @tenant_id AND room.status = 'Active'
            ORDER BY lower(room.display_name), room.room_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<RepositoryRoomAccessOverview>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetBoolean(4),
            reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8)));
        return values;
    }

    public async ValueTask<RepositoryAuthorizationReadiness> GetAuthorizationReadinessAsync(
        string? tenantId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var state = new NpgsqlCommand("""
            SELECT EXISTS (
                       SELECT 1 FROM schema_migrations
                       WHERE migration_id = '0127_repository_location_authorization_cutover_postgresql'),
                   to_regclass('legacy_document_access_grants_archive') IS NOT NULL
            """, connection);
        bool migrationApplied;
        bool archiveAvailable;
        await using (var reader = await state.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            migrationApplied = reader.GetBoolean(0);
            archiveAvailable = reader.GetBoolean(1);
        }

        await using var counts = new NpgsqlCommand("""
            SELECT
              (SELECT count(*) FROM rooms room
               WHERE room.status = 'Active'
                 AND (@tenant_id IS NULL OR room.tenant_id = @tenant_id)
                 AND NOT EXISTS (
                   SELECT 1 FROM repository_security_scopes scope
                   WHERE scope.tenant_id = room.tenant_id
                     AND scope.room_id = room.room_id AND scope.folder_id IS NULL)),
              (SELECT count(*) FROM repository_security_scopes scope
               WHERE (@tenant_id IS NULL OR scope.tenant_id = @tenant_id)
                 AND NOT EXISTS (
                   SELECT 1 FROM repository_access_assignments assignment
                   WHERE assignment.security_scope_id = scope.security_scope_id)),
              (SELECT count(*) FROM repository_security_scopes scope
               WHERE (@tenant_id IS NULL OR scope.tenant_id = @tenant_id)
                 AND NOT EXISTS (
                   SELECT 1 FROM repository_access_assignments assignment
                   JOIN repository_role_permissions permission
                     ON permission.repository_role_id = assignment.repository_role_id
                    AND permission.permission_code = 'repository.browse'
                   WHERE assignment.security_scope_id = scope.security_scope_id
                     AND assignment.effect = 'Allow')),
              (SELECT count(*) FROM repository_security_scopes scope
               WHERE (@tenant_id IS NULL OR scope.tenant_id = @tenant_id)
                 AND NOT EXISTS (
                   SELECT 1 FROM repository_access_assignments assignment
                   JOIN repository_role_permissions permission
                     ON permission.repository_role_id = assignment.repository_role_id
                    AND permission.permission_code = 'repository.access.manage'
                   WHERE assignment.security_scope_id = scope.security_scope_id
                     AND assignment.effect = 'Allow'))
            """, connection);
        counts.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Text)
            { Value = (object?)tenantId ?? DBNull.Value });
        long unconfiguredRooms;
        long emptyScopes;
        long scopesWithoutBrowse;
        long scopesWithoutManager;
        await using (var reader = await counts.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            unconfiguredRooms = reader.GetInt64(0);
            emptyScopes = reader.GetInt64(1);
            scopesWithoutBrowse = reader.GetInt64(2);
            scopesWithoutManager = reader.GetInt64(3);
        }

        long pendingReviews = 0;
        if (archiveAvailable)
        {
            await using var legacy = new NpgsqlCommand("""
                SELECT count(*) FROM legacy_document_access_grants_archive
                WHERE disposition = 'PendingReview'
                  AND (@tenant_id IS NULL OR tenant_id = @tenant_id)
                """, connection);
            legacy.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Text)
                { Value = (object?)tenantId ?? DBNull.Value });
            pendingReviews = (long)(await legacy.ExecuteScalarAsync(cancellationToken) ?? 0L);
        }

        return RepositoryAuthorizationReadiness.Create(
            migrationApplied, archiveAvailable, unconfiguredRooms, emptyScopes,
            scopesWithoutBrowse, scopesWithoutManager, pendingReviews, DateTimeOffset.UtcNow);
    }

    public async ValueTask<IReadOnlyList<RepositoryRoleRecord>> ListRolesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT role.repository_role_id, role.tenant_id, role.role_code, role.display_name,
                   role.description, role.is_system, role.is_active, role.row_version,
                   COALESCE(array_agg(permission.permission_code ORDER BY permission.permission_code)
                       FILTER (WHERE permission.permission_code IS NOT NULL), ARRAY[]::text[])
            FROM repository_roles role
            LEFT JOIN repository_role_permissions permission ON permission.repository_role_id = role.repository_role_id
            WHERE role.tenant_id IS NULL OR role.tenant_id = @tenant_id
            GROUP BY role.repository_role_id
            ORDER BY role.is_system DESC, lower(role.display_name), role.repository_role_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<RepositoryRoleRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadRole(reader));
        return values;
    }

    public async ValueTask<RepositoryRoleRecord> SaveRoleAsync(
        SaveRepositoryRoleCommand value, CancellationToken cancellationToken = default)
    {
        var code = value.RoleCode.Trim().ToLowerInvariant();
        var name = value.DisplayName.Trim();
        if (!Regex.IsMatch(code, "^[a-z0-9][a-z0-9._-]{1,99}$"))
            throw new ArgumentException("Role code must contain 2-100 lowercase letters, numbers, dots, underscores, or hyphens.");
        if (name.Length is < 1 or > 120) throw new ArgumentException("Role name must contain 1-120 characters.");
        var permissions = value.Permissions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid roleId;
        long version;
        if (value.ExpectedVersion is null)
        {
            await using var capacity = new NpgsqlCommand(
                "SELECT count(*) FROM repository_roles WHERE tenant_id = @tenant_id", connection, transaction);
            capacity.Parameters.AddWithValue("tenant_id", value.TenantId);
            if ((long)(await capacity.ExecuteScalarAsync(cancellationToken) ?? 0L) >= 100)
                throw new InvalidOperationException("A tenant can have at most 100 custom repository roles.");
            roleId = Guid.NewGuid();
            version = 1;
            await using var insert = new NpgsqlCommand("""
                INSERT INTO repository_roles (
                    repository_role_id, tenant_id, role_code, display_name, description,
                    is_system, is_active, row_version, created_by, updated_by)
                VALUES (@role_id, @tenant_id, @code, @name, @description,
                        false, @active, 1, @updated_by, @updated_by)
                """, connection, transaction);
            AddRoleParameters(insert, value, roleId, code, name);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            await using var update = new NpgsqlCommand("""
                UPDATE repository_roles
                SET display_name = @name, description = @description, is_active = @active,
                    row_version = row_version + 1, updated_by = @updated_by, updated_at = now()
                WHERE tenant_id = @tenant_id AND role_code = @code AND NOT is_system
                  AND row_version = @expected_version
                RETURNING repository_role_id, row_version
                """, connection, transaction);
            AddRoleParameters(update, value, Guid.Empty, code, name);
            update.Parameters.AddWithValue("expected_version", value.ExpectedVersion.Value);
            await using var reader = await update.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new RepositoryPermissionConcurrencyException("The role changed in another session. Refresh and try again.");
            roleId = reader.GetGuid(0);
            version = reader.GetInt64(1);
        }

        await ValidatePermissionsAsync(connection, transaction, permissions, cancellationToken);
        await using (var clear = new NpgsqlCommand(
            "DELETE FROM repository_role_permissions WHERE repository_role_id = @role_id", connection, transaction))
        {
            clear.Parameters.AddWithValue("role_id", roleId);
            await clear.ExecuteNonQueryAsync(cancellationToken);
        }
        foreach (var permission in permissions)
        {
            await using var add = new NpgsqlCommand(
                "INSERT INTO repository_role_permissions (repository_role_id, permission_code) VALUES (@role_id, @permission)",
                connection, transaction);
            add.Parameters.AddWithValue("role_id", roleId);
            add.Parameters.AddWithValue("permission", permission);
            await add.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(roleId, value.TenantId, code, name, Normalize(value.Description), false,
            value.IsActive, version, permissions.Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public async ValueTask<IReadOnlyList<RepositoryGroupRecord>> ListGroupsAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await SynchronizeMappedExternalGroupsAsync(tenantId, cancellationToken);
        const string sql = """
            SELECT groups.group_id, groups.tenant_id, groups.group_code, groups.display_name,
                   groups.description, groups.source, groups.provider_id, groups.external_group_id,
                   groups.is_active, groups.row_version,
                   COALESCE(array_agg(member.user_id ORDER BY member.user_id)
                       FILTER (WHERE member.user_id IS NOT NULL), ARRAY[]::uuid[])
            FROM repository_groups groups
            LEFT JOIN repository_group_memberships member ON member.group_id = groups.group_id
            WHERE groups.tenant_id = @tenant_id
            GROUP BY groups.group_id
            ORDER BY CASE groups.source WHEN 'Native' THEN 0 ELSE 1 END,
                     lower(groups.display_name), groups.group_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<RepositoryGroupRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadGroup(reader));
        return values;
    }

    public async ValueTask<RepositoryGroupRecord> SaveGroupAsync(
        SaveRepositoryGroupCommand value, CancellationToken cancellationToken = default)
    {
        var code = value.GroupCode.Trim().ToLowerInvariant();
        var name = value.DisplayName.Trim();
        if (!Regex.IsMatch(code, "^[a-z0-9][a-z0-9._-]{1,99}$"))
            throw new ArgumentException("Group code must contain 2-100 lowercase letters, numbers, dots, underscores, or hyphens.");
        if (name.Length is < 1 or > 160) throw new ArgumentException("Group name must contain 1-160 characters.");
        var members = value.MemberUserIds.Distinct().ToArray();

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var groupId = value.GroupId ?? Guid.NewGuid();
        long version;
        if (value.GroupId is null)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO repository_groups (
                    group_id, tenant_id, group_code, display_name, description, source,
                    is_active, row_version, created_by, updated_by)
                VALUES (@group_id, @tenant_id, @code, @name, @description, 'Native',
                        @active, 1, @updated_by, @updated_by)
                RETURNING row_version
                """, connection, transaction);
            AddGroupParameters(insert, value, groupId, code, name);
            version = (long)(await insert.ExecuteScalarAsync(cancellationToken) ?? 1L);
        }
        else
        {
            await using var update = new NpgsqlCommand("""
                UPDATE repository_groups
                SET display_name = @name, description = @description, is_active = @active,
                    row_version = row_version + 1, updated_by = @updated_by, updated_at = now()
                WHERE tenant_id = @tenant_id AND group_id = @group_id AND source = 'Native'
                  AND row_version = @expected_version
                RETURNING row_version
                """, connection, transaction);
            AddGroupParameters(update, value, groupId, code, name);
            update.Parameters.AddWithValue("expected_version", value.ExpectedVersion ?? 0);
            var result = await update.ExecuteScalarAsync(cancellationToken);
            if (result is null)
                throw new RepositoryPermissionConcurrencyException("The group changed in another session. Refresh and try again.");
            version = (long)result;
        }
        await ValidateUsersAsync(connection, transaction, value.TenantId, members, cancellationToken);
        await using (var clear = new NpgsqlCommand(
            "DELETE FROM repository_group_memberships WHERE tenant_id = @tenant_id AND group_id = @group_id", connection, transaction))
        {
            clear.Parameters.AddWithValue("tenant_id", value.TenantId);
            clear.Parameters.AddWithValue("group_id", groupId);
            await clear.ExecuteNonQueryAsync(cancellationToken);
        }
        foreach (var userId in members)
        {
            await using var add = new NpgsqlCommand("""
                INSERT INTO repository_group_memberships (tenant_id, group_id, user_id, added_by)
                VALUES (@tenant_id, @group_id, @user_id, @updated_by)
                """, connection, transaction);
            add.Parameters.AddWithValue("tenant_id", value.TenantId);
            add.Parameters.AddWithValue("group_id", groupId);
            add.Parameters.AddWithValue("user_id", userId);
            add.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            await add.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(groupId, value.TenantId, code, name, Normalize(value.Description), "Native", null, null,
            value.IsActive, version, members);
    }

    public async ValueTask<IReadOnlyList<RepositoryPrincipalRecord>> ListPrincipalsAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await SynchronizeMappedExternalGroupsAsync(tenantId, cancellationToken);
        const string sql = """
            SELECT 'Group', group_id, display_name,
                   CASE source WHEN 'External' THEN COALESCE(external_group_id, provider_id) ELSE description END,
                   source
            FROM repository_groups WHERE tenant_id = @tenant_id AND is_active
            UNION ALL
            SELECT 'User', user_id, display_name, email, 'Canonical'
            FROM users WHERE tenant_id = @tenant_id AND is_active
            ORDER BY 1, 3
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<RepositoryPrincipalRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetString(0), reader.GetGuid(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4)));
        return values;
    }

    public async ValueTask<bool> CanManageAccessAsync(
        string tenantId, Guid roomId, Guid? folderId, RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        if (principal.IsTenantAdministrator || principal.CanManageLicensing) return true;
        if (!principal.CanManageDocuments) return false;
        return await HasPermissionAsync(
            tenantId, roomId, folderId, principal, RepositoryPermissionCodes.ManageAccess, cancellationToken);
    }

    public async ValueTask<bool> HasPermissionAsync(
        string tenantId, Guid roomId, Guid? folderId, RepositoryPermissionPrincipal principal,
        string permissionCode, CancellationToken cancellationToken = default)
    {
        if (!IsProductEligible(principal, permissionCode)) return false;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await HasPermissionAsync(
            connection, tenantId, roomId, folderId, principal, permissionCode, cancellationToken);
    }

    public async ValueTask<IReadOnlySet<Guid>> FilterDocumentsAsync(
        string tenantId, IReadOnlyCollection<Guid> documentIds, RepositoryPermissionPrincipal principal,
        string permissionCode, CancellationToken cancellationToken = default)
    {
        var result = new HashSet<Guid>();
        if (documentIds.Count == 0 || !IsProductEligible(principal, permissionCode)) return result;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT document_id, room_id, folder_id
            FROM documents
            WHERE tenant_id = @tenant_id AND document_id = ANY(@document_ids)
              AND room_id IS NOT NULL
            """, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue(
            "document_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, documentIds.Distinct().ToArray());
        var locations = new List<(Guid DocumentId, Guid RoomId, Guid? FolderId)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                locations.Add((reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2)));
        }

        foreach (var location in locations)
            if (await HasPermissionAsync(connection, tenantId, location.RoomId, location.FolderId,
                    principal, permissionCode, cancellationToken))
                result.Add(location.DocumentId);
        return result;
    }

    public async ValueTask<IReadOnlySet<Guid>> FilterFoldersAsync(
        string tenantId, Guid roomId, IReadOnlyCollection<Guid> folderIds,
        RepositoryPermissionPrincipal principal, string permissionCode,
        CancellationToken cancellationToken = default)
    {
        var result = new HashSet<Guid>();
        if (folderIds.Count == 0 || !IsProductEligible(principal, permissionCode)) return result;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        foreach (var folderId in folderIds.Distinct())
            if (await HasPermissionAsync(connection, tenantId, roomId, folderId,
                    principal, permissionCode, cancellationToken))
                result.Add(folderId);
        return result;
    }

    public async ValueTask<RepositoryUserAccessReport?> ExplainUserAccessAsync(
        string tenantId, Guid userId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var resourceName = await FindResourceNameAsync(
            connection, null, tenantId, roomId, folderId, cancellationToken);
        if (resourceName is null) return null;

        await using var userCommand = new NpgsqlCommand("""
            SELECT users.display_name, users.email, users.is_active,
                   COALESCE(bool_or(membership.is_tenant_administrator)
                       FILTER (WHERE membership.status = 'Active'), false)
            FROM users
            LEFT JOIN saas_memberships membership
              ON membership.tenant_id = users.tenant_id AND membership.user_id = users.user_id
            WHERE users.tenant_id = @tenant_id AND users.user_id = @user_id
            GROUP BY users.user_id
            """, connection);
        userCommand.Parameters.AddWithValue("tenant_id", tenantId);
        userCommand.Parameters.AddWithValue("user_id", userId);
        string displayName;
        string email;
        bool userActive;
        bool saasAdministrator;
        await using (var reader = await userCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            displayName = reader.GetString(0);
            email = reader.GetString(1);
            userActive = reader.GetBoolean(2);
            saasAdministrator = reader.GetBoolean(3);
        }

        var externalGroups = new List<string>();
        DateTimeOffset? groupsObservedAt = null;
        await using (var groupCommand = new NpgsqlCommand("""
            SELECT external_group_id, observed_at
            FROM repository_user_external_groups
            WHERE tenant_id = @tenant_id AND user_id = @user_id
            ORDER BY lower(external_group_id)
            """, connection))
        {
            groupCommand.Parameters.AddWithValue("tenant_id", tenantId);
            groupCommand.Parameters.AddWithValue("user_id", userId);
            await using var reader = await groupCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                externalGroups.Add(reader.GetString(0));
                var observed = reader.GetFieldValue<DateTimeOffset>(1);
                groupsObservedAt = groupsObservedAt is null || observed > groupsObservedAt ? observed : groupsObservedAt;
            }
        }

        var profiles = new List<(Guid Id, string Name)>();
        await using (var profileCommand = new NpgsqlCommand("""
            SELECT DISTINCT profile.access_profile_id, profile.display_name
            FROM access_profiles profile
            WHERE profile.tenant_id = @tenant_id AND profile.is_active
              AND (
                  EXISTS (
                      SELECT 1
                      FROM saas_memberships membership
                      JOIN saas_subscriptions subscription ON subscription.tenant_id = membership.tenant_id
                      WHERE membership.tenant_id = @tenant_id AND membership.user_id = @user_id
                        AND membership.status = 'Active'
                        AND profile.access_profile_id IN (
                            CASE WHEN membership.is_tenant_administrator
                                 THEN subscription.administrator_profile_id END,
                            CASE WHEN subscription.status IN ('Active', 'Trialing', 'PastDue')
                                 THEN (SELECT role.access_profile_id FROM saas_access_roles role
                                       WHERE role.tenant_id = membership.tenant_id
                                         AND role.role_code = membership.content_role) END))
                  OR EXISTS (
                      SELECT 1
                      FROM external_group_access_profile_mappings mapping
                      JOIN repository_user_external_groups snapshot
                        ON snapshot.tenant_id = mapping.tenant_id
                       AND snapshot.user_id = @user_id
                       AND snapshot.external_group_id = mapping.external_group_id
                      WHERE mapping.tenant_id = @tenant_id
                        AND mapping.access_profile_id = profile.access_profile_id
                        AND mapping.is_active
                        AND EXISTS (
                            SELECT 1 FROM external_user_identities identity
                            WHERE identity.tenant_id = mapping.tenant_id
                              AND identity.user_id = @user_id
                              AND identity.provider_id = mapping.provider_id))
              )
            ORDER BY profile.display_name
            """, connection))
        {
            profileCommand.Parameters.AddWithValue("tenant_id", tenantId);
            profileCommand.Parameters.AddWithValue("user_id", userId);
            await using var reader = await profileCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                profiles.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        var productPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (profiles.Count > 0)
        {
            await using var permissionCommand = new NpgsqlCommand("""
                SELECT DISTINCT permission.permission_code
                FROM access_profile_permissions permission
                JOIN permissions definition ON definition.permission_code = permission.permission_code
                WHERE permission.access_profile_id = ANY(@profile_ids) AND definition.is_active
                ORDER BY permission.permission_code
                """, connection);
            permissionCommand.Parameters.AddWithValue(
                "profile_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, profiles.Select(value => value.Id).ToArray());
            await using var reader = await permissionCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) productPermissions.Add(reader.GetString(0));
        }

        var repositoryGroups = new List<string>();
        await using (var repositoryGroupCommand = new NpgsqlCommand("""
            SELECT DISTINCT groups.display_name
            FROM repository_groups groups
            WHERE groups.tenant_id = @tenant_id AND groups.is_active
              AND (
                  (groups.source = 'Native' AND EXISTS (
                      SELECT 1 FROM repository_group_memberships membership
                      WHERE membership.tenant_id = @tenant_id
                        AND membership.group_id = groups.group_id
                        AND membership.user_id = @user_id))
                  OR (groups.source = 'External' AND EXISTS (
                      SELECT 1 FROM repository_user_external_groups snapshot
                      WHERE snapshot.tenant_id = @tenant_id AND snapshot.user_id = @user_id
                        AND snapshot.external_group_id = groups.external_group_id)))
            ORDER BY groups.display_name
            """, connection))
        {
            repositoryGroupCommand.Parameters.AddWithValue("tenant_id", tenantId);
            repositoryGroupCommand.Parameters.AddWithValue("user_id", userId);
            await using var reader = await repositoryGroupCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) repositoryGroups.Add(reader.GetString(0));
        }

        var scope = await ResolveScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        var matches = new List<ExplainedAssignment>();
        if (scope is not null)
        {
            await using var assignmentCommand = new NpgsqlCommand("""
                SELECT assignment.effect,
                       COALESCE(users.display_name, groups.display_name),
                       role.display_name,
                       COALESCE(array_agg(role_permission.permission_code ORDER BY role_permission.permission_code)
                           FILTER (WHERE role_permission.permission_code IS NOT NULL), ARRAY[]::text[])
                FROM repository_access_assignments assignment
                LEFT JOIN users ON users.tenant_id = assignment.tenant_id AND users.user_id = assignment.user_id
                LEFT JOIN repository_groups groups
                  ON groups.tenant_id = assignment.tenant_id AND groups.group_id = assignment.group_id AND groups.is_active
                LEFT JOIN repository_roles role
                  ON role.repository_role_id = assignment.repository_role_id AND role.is_active
                LEFT JOIN repository_role_permissions role_permission
                  ON role_permission.repository_role_id = role.repository_role_id
                WHERE assignment.tenant_id = @tenant_id AND assignment.security_scope_id = @scope_id
                  AND (
                      (assignment.subject_type = 'User' AND assignment.user_id = @user_id)
                      OR (assignment.subject_type = 'Group' AND groups.group_id IS NOT NULL AND (
                          (groups.source = 'Native' AND EXISTS (
                              SELECT 1 FROM repository_group_memberships membership
                              WHERE membership.tenant_id = @tenant_id
                                AND membership.group_id = groups.group_id
                                AND membership.user_id = @user_id))
                          OR (groups.source = 'External' AND EXISTS (
                              SELECT 1 FROM repository_user_external_groups snapshot
                              WHERE snapshot.tenant_id = @tenant_id AND snapshot.user_id = @user_id
                                AND snapshot.external_group_id = groups.external_group_id)))))
                GROUP BY assignment.assignment_id, users.display_name, groups.display_name, role.display_name
                ORDER BY CASE assignment.subject_type WHEN 'Group' THEN 0 ELSE 1 END,
                         lower(COALESCE(users.display_name, groups.display_name))
                """, connection);
            assignmentCommand.Parameters.AddWithValue("tenant_id", tenantId);
            assignmentCommand.Parameters.AddWithValue("scope_id", scope.ScopeId);
            assignmentCommand.Parameters.AddWithValue("user_id", userId);
            await using var reader = await assignmentCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                matches.Add(new(
                    reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetFieldValue<string[]>(3)));

            await using var temporaryCommand = new NpgsqlCommand("""
                SELECT 'Allow', 'Approved access until ' || to_char(grant_record.expires_at, 'YYYY-MM-DD'),
                       role.display_name,
                       array_agg(role_permission.permission_code ORDER BY role_permission.permission_code)
                FROM repository_temporary_access_grants grant_record
                JOIN repository_roles role ON role.repository_role_id = grant_record.repository_role_id AND role.is_active
                JOIN repository_role_permissions role_permission ON role_permission.repository_role_id = role.repository_role_id
                WHERE grant_record.tenant_id = @tenant_id AND grant_record.user_id = @user_id
                  AND grant_record.room_id = @room_id AND grant_record.status = 'Active' AND grant_record.expires_at > now()
                  AND (grant_record.folder_id IS NULL OR grant_record.folder_id = @folder_id OR EXISTS (
                      WITH RECURSIVE ancestors AS (
                          SELECT folder.folder_id, folder.parent_folder_id FROM repository_folders folder
                          WHERE folder.tenant_id = @tenant_id AND folder.room_id = @room_id AND folder.folder_id = @folder_id
                          UNION ALL
                          SELECT parent.folder_id, parent.parent_folder_id FROM repository_folders parent
                          JOIN ancestors ON ancestors.parent_folder_id = parent.folder_id
                          WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id)
                      SELECT 1 FROM ancestors WHERE ancestors.folder_id = grant_record.folder_id))
                GROUP BY grant_record.grant_id, role.display_name
                """, connection);
            temporaryCommand.Parameters.AddWithValue("tenant_id", tenantId);
            temporaryCommand.Parameters.AddWithValue("user_id", userId);
            temporaryCommand.Parameters.AddWithValue("room_id", roomId);
            temporaryCommand.Parameters.Add("folder_id", NpgsqlDbType.Uuid).Value = (object?)folderId ?? DBNull.Value;
            await using var temporaryReader = await temporaryCommand.ExecuteReaderAsync(cancellationToken);
            while (await temporaryReader.ReadAsync(cancellationToken))
                matches.Add(new(temporaryReader.GetString(0), temporaryReader.GetString(1),
                    temporaryReader.GetString(2), temporaryReader.GetFieldValue<string[]>(3)));
        }

        var principal = new RepositoryPermissionPrincipal(
            userId,
            saasAdministrator || productPermissions.Contains("platform.tenant-admin"),
            productPermissions.Contains("licensing.manage"),
            productPermissions.Contains("documents.view"),
            productPermissions.Contains("documents.manage"),
            externalGroups.ToHashSet(StringComparer.OrdinalIgnoreCase));
        var definitions = await ListPermissionDefinitionsAsync(cancellationToken);
        var denied = matches.Where(value => value.Effect == "NoAccess").ToArray();
        var evaluations = definitions.Select(definition => ExplainPermission(
            definition, userActive, IsProductEligible(principal, definition.PermissionCode), scope is not null,
            matches, denied)).ToArray();
        var roomName = await FindResourceNameAsync(connection, null, tenantId, roomId, null, cancellationToken) ?? "Room";
        return new(
            userId, displayName, email, userActive, roomId, folderId, resourceName,
            scope?.FolderId is Guid ? "Folder" : "Room", scope?.FolderId ?? roomId,
            scope?.Name ?? roomName, scope is not null, repositoryGroups, externalGroups,
            groupsObservedAt, profiles.Select(value => value.Name).ToArray(),
            productPermissions.Order(StringComparer.OrdinalIgnoreCase).ToArray(), evaluations, DateTimeOffset.UtcNow);
    }

    public async ValueTask<RepositoryAccessSimulationResult?> SimulateUserAccessAsync(
        SimulateRepositoryUserAccessCommand value, CancellationToken cancellationToken = default)
    {
        if (value.Effect is not ("None" or "Allow" or "NoAccess"))
            throw new ArgumentException("Simulation effect must be None, Allow, or NoAccess.");
        if (value.Effect == "Allow" && value.RepositoryRoleId is null)
            throw new ArgumentException("Choose a repository role for an Allow simulation.");
        var current = await ExplainUserAccessAsync(value.TenantId, value.UserId, value.RoomId, value.FolderId, cancellationToken);
        if (current is null) return null;
        string? roleName = null;
        var rolePermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (value.Effect == "Allow")
        {
            await using var role = dataSource.CreateCommand("""
                SELECT role.display_name, permission.permission_code
                FROM repository_roles role
                LEFT JOIN repository_role_permissions permission ON permission.repository_role_id = role.repository_role_id
                WHERE role.repository_role_id = @role_id AND role.is_active
                  AND (role.tenant_id IS NULL OR role.tenant_id = @tenant_id)
                ORDER BY permission.permission_code
                """);
            role.Parameters.AddWithValue("role_id", value.RepositoryRoleId!.Value);
            role.Parameters.AddWithValue("tenant_id", value.TenantId);
            await using var reader = await role.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                roleName ??= reader.GetString(0);
                if (!reader.IsDBNull(1)) rolePermissions.Add(reader.GetString(1));
            }
            if (roleName is null) throw new ArgumentException("The selected repository role is unavailable.");
        }
        var scenario = value.SimulateInactive
            ? "Account is inactive"
            : value.Effect == "NoAccess" ? $"Direct No Access at {current.ResourceName}"
            : value.Effect == "Allow" ? $"Direct {roleName} role at {current.ResourceName}"
            : "No permission change";
        var hypothetical = value.Effect == "NoAccess" ? $"{current.UserDisplayName} — No Access (simulated)"
            : value.Effect == "Allow" ? $"{current.UserDisplayName} — {roleName} (simulated)" : null;
        var simulated = current.Permissions.Select(permission =>
        {
            if (value.SimulateInactive)
                return SimulatedEvaluation(permission, false, "SimulationUserInactive",
                    "The simulated inactive account blocks every repository permission.", scenario,
                    hypothetical is null ? permission.MatchedAssignments : [.. permission.MatchedAssignments, hypothetical]);
            if (permission.ReasonCode is "UserInactive" or "ProductPermissionMissing") return permission;
            if (value.Effect == "NoAccess")
                return SimulatedEvaluation(permission, false, "SimulationNoAccess",
                    "The simulated No Access assignment overrides every allowed role.", scenario,
                    [.. permission.MatchedAssignments, hypothetical!]);
            if (value.Effect == "Allow" && permission.ReasonCode == "NoAccessAssignment") return permission;
            if (value.Effect == "Allow" && rolePermissions.Contains(permission.PermissionCode))
                return SimulatedEvaluation(permission, true, "SimulationRoleGranted",
                    $"The simulated {roleName} role includes this permission.", scenario,
                    [.. permission.MatchedAssignments, hypothetical!]);
            return permission;
        }).ToArray();
        var before = current.Permissions.Where(permission => permission.Allowed).Select(permission => permission.PermissionCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var after = simulated.Where(permission => permission.Allowed).Select(permission => permission.PermissionCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(current, simulated, scenario, before.Count, after.Count,
            after.Except(before, StringComparer.OrdinalIgnoreCase).Order().ToArray(),
            before.Except(after, StringComparer.OrdinalIgnoreCase).Order().ToArray(), false, DateTimeOffset.UtcNow);
    }

    private static RepositoryPermissionEvaluation ExplainPermission(
        RepositoryPermissionDefinition definition,
        bool userActive,
        bool productEligible,
        bool hasScope,
        IReadOnlyCollection<ExplainedAssignment> matches,
        IReadOnlyCollection<ExplainedAssignment> denied)
    {
        if (!userActive)
            return Evaluation(false, "UserInactive", "The user account is inactive.", []);
        if (!productEligible)
            return Evaluation(false, "ProductPermissionMissing",
                "The user's access profile does not include the required product permission.", []);
        if (!hasScope)
            return Evaluation(false, "NoSecurityScope",
                "No room access is configured. Repository access is denied by default.", []);
        if (denied.Count > 0)
            return Evaluation(false, "NoAccessAssignment",
                "A matching No Access assignment overrides every allowed role.",
                denied.Select(AssignmentLabel).ToArray());
        var allowed = matches.Where(value => value.Effect == "Allow" &&
            value.Permissions.Contains(definition.PermissionCode, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (allowed.Length > 0)
            return Evaluation(true, "RoleGranted",
                "A matching repository role includes this permission.",
                allowed.Select(AssignmentLabel).ToArray());
        return Evaluation(false, matches.Count == 0 ? "NoMatchingAssignment" : "RolePermissionMissing",
            matches.Count == 0
                ? "No user or group assignment matches at the effective access scope."
                : "Matching roles do not include this permission.",
            matches.Select(AssignmentLabel).ToArray());

        RepositoryPermissionEvaluation Evaluation(
            bool allowedValue, string reasonCode, string reason, IReadOnlyList<string> assignments) =>
            new(definition.PermissionCode, definition.DisplayName, definition.Category,
                allowedValue, reasonCode, reason, assignments,
                BuildTrace(userActive, productEligible, hasScope, allowedValue, reasonCode, reason, assignments));
    }

    private static RepositoryPermissionEvaluation SimulatedEvaluation(
        RepositoryPermissionEvaluation current, bool allowed, string reasonCode, string reason,
        string scenario, IReadOnlyList<string> assignments) => new(
        current.PermissionCode, current.DisplayName, current.Category, allowed, reasonCode, reason, assignments,
        [
            new("Account", reasonCode == "SimulationUserInactive" ? "Blocked" : "Passed",
                reasonCode == "SimulationUserInactive" ? "The account is inactive in this scenario." : "The account is active.", []),
            new("Product entitlement", current.ReasonCode == "ProductPermissionMissing" ? "Blocked" : "Passed",
                current.ReasonCode == "ProductPermissionMissing" ? current.Reason : "The product access profile permits evaluation.", []),
            new("Repository scope", "Simulated", scenario, []),
            new("Matching assignments", assignments.Count > 0 ? "Matched" : "None", reason, assignments),
            new("Final decision", allowed ? "Allowed" : "Denied", reason, [])
        ]);

    private static IReadOnlyList<RepositoryPermissionTraceStep> BuildTrace(
        bool userActive, bool productEligible, bool hasScope, bool allowed,
        string reasonCode, string reason, IReadOnlyList<string> assignments) =>
        [
            new("Account", userActive ? "Passed" : "Blocked",
                userActive ? "The canonical account is active." : "The canonical account is inactive.", []),
            new("Product entitlement", productEligible ? "Passed" : "Blocked",
                productEligible ? "The access profile permits this product capability." : "The access profile does not include this product capability.", []),
            new("Repository scope", hasScope ? "Configured" : "Not configured",
                hasScope ? "The nearest room or folder access list is evaluated." : "No room access is configured, so access is denied.", []),
            new("Matching assignments", assignments.Count > 0 ? "Matched" : "None",
                reasonCode == "NoAccessAssignment" ? "A No Access assignment has highest priority." : reason, assignments),
            new("Final decision", allowed ? "Allowed" : "Denied", reason, [])
        ];

    private static string AssignmentLabel(ExplainedAssignment value) => value.Effect == "NoAccess"
        ? $"{value.SubjectName} — No Access"
        : $"{value.SubjectName} — {value.RoleName}";

    private static bool IsProductEligible(RepositoryPermissionPrincipal principal, string permissionCode) =>
        permissionCode switch
        {
            RepositoryPermissionCodes.Browse or RepositoryPermissionCodes.Read or
            RepositoryPermissionCodes.Download or RepositoryPermissionCodes.Print => principal.CanViewDocuments,
            RepositoryPermissionCodes.ManageAccess => principal.IsTenantAdministrator ||
                                                       principal.CanManageLicensing ||
                                                       principal.CanManageDocuments,
            _ => principal.CanManageDocuments
        };

    private static async ValueTask<bool> HasPermissionAsync(
        NpgsqlConnection connection, string tenantId, Guid roomId, Guid? folderId,
        RepositoryPermissionPrincipal principal, string permissionCode, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT repository_has_permission(
                @tenant_id, @room_id, @folder_id, @canonical_user_id,
                @external_groups, @permission_code)
            """, connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.Add("folder_id", NpgsqlDbType.Uuid).Value = (object?)folderId ?? DBNull.Value;
        command.Parameters.AddWithValue("permission_code", permissionCode);
        command.Parameters.AddWithValue(
            "canonical_user_id", NpgsqlDbType.Uuid, (object?)principal.CanonicalUserId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "external_groups", NpgsqlDbType.Array | NpgsqlDbType.Text, principal.ExternalGroups.ToArray());

        return (bool?)await command.ExecuteScalarAsync(cancellationToken) ?? false;
    }

    private async ValueTask SynchronizeMappedExternalGroupsAsync(string tenantId, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO repository_groups (
                group_id, tenant_id, group_code, display_name, description, source,
                provider_id, external_group_id, is_active, created_by, updated_by)
            SELECT gen_random_uuid(), mapping.tenant_id,
                   'external-' || substring(md5(mapping.provider_id || ':' || mapping.external_group_id), 1, 24),
                   COALESCE(NULLIF(mapping.external_group_path, ''), mapping.external_group_id),
                   'Synchronized from the configured identity-provider mapping.', 'External',
                   mapping.provider_id, mapping.external_group_id, mapping.is_active, 'system', 'system'
            FROM external_group_access_profile_mappings mapping
            WHERE mapping.tenant_id = @tenant_id
            ON CONFLICT (tenant_id, provider_id, external_group_id) WHERE source = 'External'
            DO UPDATE SET display_name = EXCLUDED.display_name, is_active = EXCLUDED.is_active,
                          updated_by = 'system', updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ValidatePermissionsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string[] permissions,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM permissions
            WHERE permission_code = ANY(@permissions) AND is_active
              AND (permission_code LIKE 'repository.%'
                   OR permission_code LIKE 'document.%'
                   OR permission_code LIKE 'folder.%'
                   OR permission_code LIKE 'forms.%'
                   OR permission_code = 'workflow.task.participate')
            """, connection, transaction);
        command.Parameters.AddWithValue("permissions", permissions);
        if ((long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L) != permissions.Length)
            throw new ArgumentException("One or more repository permissions are unavailable.");
    }

    private static async ValueTask ValidateUsersAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid[] userIds,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM users WHERE tenant_id = @tenant_id AND user_id = ANY(@user_ids) AND is_active",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_ids", userIds);
        if ((long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L) != userIds.Length)
            throw new ArgumentException("One or more selected users are unavailable.");
    }

    private static RepositoryRoleRecord ReadRole(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
        reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5),
        reader.GetBoolean(6), reader.GetInt64(7), reader.GetFieldValue<string[]>(8));

    private static RepositoryGroupRecord ReadGroup(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.GetBoolean(8), reader.GetInt64(9), reader.GetFieldValue<Guid[]>(10));

    private static void AddRoleParameters(
        NpgsqlCommand command, SaveRepositoryRoleCommand value, Guid roleId, string code, string name)
    {
        command.Parameters.AddWithValue("role_id", roleId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("description", (object?)Normalize(value.Description) ?? DBNull.Value);
        command.Parameters.AddWithValue("active", value.IsActive);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
    }

    private static void AddGroupParameters(
        NpgsqlCommand command, SaveRepositoryGroupCommand value, Guid groupId, string code, string name)
    {
        command.Parameters.AddWithValue("group_id", groupId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("description", (object?)Normalize(value.Description) ?? DBNull.Value);
        command.Parameters.AddWithValue("active", value.IsActive);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public async ValueTask<RepositoryAccessResolution?> ResolveAccessAsync(
        string tenantId, Guid roomId, Guid? folderId, RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var resourceName = await FindResourceNameAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        if (resourceName is null) return null;
        var local = await FindLocalScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        var effective = await ResolveScopeAsync(connection, null, tenantId, roomId, folderId, cancellationToken);
        var assignments = effective is null
            ? Array.Empty<RepositoryAccessAssignmentRecord>()
            : await ReadAssignmentsAsync(connection, null, tenantId, effective.ScopeId, cancellationToken);
        var sourceType = effective?.FolderId is Guid ? "Folder" : "Room";
        var sourceId = effective?.FolderId ?? roomId;
        var sourceName = effective?.Name ?? await FindResourceNameAsync(connection, null, tenantId, roomId, null, cancellationToken) ?? "Room";
        return new(roomId, folderId, resourceName, local is not null, sourceType, sourceId, sourceName,
            local?.Version ?? 0, await CanManageAccessAsync(tenantId, roomId, folderId, principal, cancellationToken), assignments);
    }

    public async ValueTask<RepositoryAccessResolution?> SaveAccessAsync(
        SaveRepositoryAccessCommand value, RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        if (!await CanManageAccessAsync(value.TenantId, value.RoomId, value.FolderId, principal, cancellationToken))
            throw new UnauthorizedAccessException("Repository access administration permission is required.");
        var location = value.FolderId.HasValue
            ? RepositoryPermissionLocation.ForFolder(value.RoomId, value.FolderId.Value)
            : RepositoryPermissionLocation.ForRoom(value.RoomId);
        RepositoryPermissionModel.ValidateAccessChange(location, value.AccessMode, value.Assignments.Count);
        if (value.AccessMode == RepositoryFolderAccessMode.Inherit)
            throw new ArgumentException("Use reset access to make a folder inherit from its parent.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await FindResourceNameAsync(connection, transaction, value.TenantId, value.RoomId, value.FolderId, cancellationToken) is null)
            return null;
        var local = await FindLocalScopeAsync(connection, transaction, value.TenantId, value.RoomId, value.FolderId, cancellationToken);
        Guid scopeId;
        if (local is null)
        {
            if (value.ExpectedVersion != 0)
                throw new RepositoryPermissionConcurrencyException("The access settings changed in another session. Refresh and try again.");
            scopeId = Guid.NewGuid();
            await using var insert = new NpgsqlCommand("""
                INSERT INTO repository_security_scopes (
                    security_scope_id, tenant_id, room_id, folder_id, row_version, updated_by)
                VALUES (@scope_id, @tenant_id, @room_id, @folder_id, 1, @updated_by)
                """, connection, transaction);
            AddScopeParameters(insert, value.TenantId, value.RoomId, value.FolderId);
            insert.Parameters.AddWithValue("scope_id", scopeId);
            insert.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            scopeId = local.ScopeId;
            await using var update = new NpgsqlCommand("""
                UPDATE repository_security_scopes
                SET row_version = row_version + 1, updated_by = @updated_by, updated_at = now()
                WHERE security_scope_id = @scope_id AND row_version = @expected_version
                RETURNING row_version
                """, connection, transaction);
            update.Parameters.AddWithValue("scope_id", scopeId);
            update.Parameters.AddWithValue("expected_version", value.ExpectedVersion);
            update.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            if (await update.ExecuteScalarAsync(cancellationToken) is null)
                throw new RepositoryPermissionConcurrencyException("The access settings changed in another session. Refresh and try again.");
        }
        await ValidateAssignmentsAsync(connection, transaction, value.TenantId, value.Assignments, cancellationToken);
        await ValidateRestrictedAccessSafetyAsync(connection, transaction, value.Assignments, cancellationToken);
        await using (var clear = new NpgsqlCommand(
            "DELETE FROM repository_access_assignments WHERE security_scope_id = @scope_id", connection, transaction))
        {
            clear.Parameters.AddWithValue("scope_id", scopeId);
            await clear.ExecuteNonQueryAsync(cancellationToken);
        }
        foreach (var assignment in value.Assignments)
            await InsertAssignmentAsync(connection, transaction, value.TenantId, scopeId, assignment, value.UpdatedBy, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ResolveAccessAsync(value.TenantId, value.RoomId, value.FolderId, principal, cancellationToken);
    }

    public async ValueTask<RepositoryAccessResolution?> ResetAccessAsync(
        string tenantId, Guid roomId, Guid folderId, long expectedVersion, string updatedBy,
        RepositoryPermissionPrincipal principal, CancellationToken cancellationToken = default)
    {
        if (!await CanManageAccessAsync(tenantId, roomId, folderId, principal, cancellationToken))
            throw new UnauthorizedAccessException("Repository access administration permission is required.");
        await using var command = dataSource.CreateCommand("""
            DELETE FROM repository_security_scopes
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
              AND row_version = @expected_version
            RETURNING security_scope_id
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("folder_id", folderId);
        command.Parameters.AddWithValue("expected_version", expectedVersion);
        if (await command.ExecuteScalarAsync(cancellationToken) is null)
            throw new RepositoryPermissionConcurrencyException("The access settings changed in another session. Refresh and try again.");
        return await ResolveAccessAsync(tenantId, roomId, folderId, principal, cancellationToken);
    }

    // No room-wide assignment is created implicitly. A scope exists only after an authorized explicit save.
    private static async ValueTask<ResolvedScope?> ResolveScopeAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH RECURSIVE lineage AS (
                SELECT folder.folder_id, folder.parent_folder_id, folder.name, 0 AS depth
                FROM repository_folders folder
                WHERE folder.tenant_id = @tenant_id AND folder.room_id = @room_id AND folder.folder_id = @folder_id
                UNION ALL
                SELECT parent.folder_id, parent.parent_folder_id, parent.name, child.depth + 1
                FROM repository_folders parent
                JOIN lineage child ON child.parent_folder_id = parent.folder_id
                WHERE parent.tenant_id = @tenant_id AND parent.room_id = @room_id
            ), candidates AS (
                SELECT scope.security_scope_id, scope.folder_id, scope.row_version, lineage.name, lineage.depth
                FROM lineage
                JOIN repository_security_scopes scope
                  ON scope.tenant_id = @tenant_id AND scope.room_id = @room_id AND scope.folder_id = lineage.folder_id
                UNION ALL
                SELECT scope.security_scope_id, NULL, scope.row_version, room.display_name, 2147483647
                FROM repository_security_scopes scope
                JOIN rooms room ON room.tenant_id = scope.tenant_id AND room.room_id = scope.room_id
                WHERE scope.tenant_id = @tenant_id AND scope.room_id = @room_id AND scope.folder_id IS NULL
            )
            SELECT security_scope_id, folder_id, row_version, name FROM candidates ORDER BY depth LIMIT 1
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddScopeParameters(command, tenantId, roomId, folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetInt64(2), reader.GetString(3))
            : null;
    }

    private static async ValueTask<ResolvedScope?> FindLocalScopeAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT security_scope_id, folder_id, row_version, ''
            FROM repository_security_scopes
            WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id IS NOT DISTINCT FROM @folder_id
            """, connection, transaction);
        AddScopeParameters(command, tenantId, roomId, folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetInt64(2), reader.GetString(3))
            : null;
    }

    private static async ValueTask<string?> FindResourceNameAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid roomId, Guid? folderId,
        CancellationToken cancellationToken)
    {
        var sql = folderId is null
            ? "SELECT display_name FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id"
            : "SELECT name FROM repository_folders WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddScopeParameters(command, tenantId, roomId, folderId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static async ValueTask<IReadOnlyList<RepositoryAccessAssignmentRecord>> ReadAssignmentsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string tenantId, Guid scopeId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT assignment.assignment_id, assignment.subject_type,
                   COALESCE(assignment.user_id, assignment.group_id),
                   COALESCE(users.display_name, groups.display_name), assignment.repository_role_id,
                   role.role_code, role.display_name, assignment.effect
            FROM repository_access_assignments assignment
            LEFT JOIN users ON users.tenant_id = assignment.tenant_id AND users.user_id = assignment.user_id
            LEFT JOIN repository_groups groups ON groups.tenant_id = assignment.tenant_id AND groups.group_id = assignment.group_id
            LEFT JOIN repository_roles role ON role.repository_role_id = assignment.repository_role_id
            WHERE assignment.tenant_id = @tenant_id AND assignment.security_scope_id = @scope_id
            ORDER BY CASE assignment.subject_type WHEN 'Group' THEN 0 ELSE 1 END,
                     lower(COALESCE(users.display_name, groups.display_name)), assignment.assignment_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("scope_id", scopeId);
        var values = new List<RepositoryAccessAssignmentRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetString(7)));
        return values;
    }

    private static async ValueTask ValidateAssignmentsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        IReadOnlyCollection<SaveRepositoryAccessAssignment> assignments, CancellationToken cancellationToken)
    {
        if (assignments.Count > 500) throw new ArgumentException("A location can contain at most 500 access assignments.");
        if (assignments.GroupBy(value => (value.SubjectType, value.SubjectId)).Any(group => group.Count() > 1))
            throw new ArgumentException("A user or group can be assigned only once at a location.");
        foreach (var assignment in assignments)
        {
            if (assignment.SubjectType is not ("User" or "Group") || assignment.Effect is not ("Allow" or "NoAccess"))
                throw new ArgumentException("Invalid repository access assignment.");
            if ((assignment.Effect == "Allow") != (assignment.RepositoryRoleId is not null))
                throw new ArgumentException("Allowed assignments require a role; No Access assignments cannot contain one.");
            var subjectSql = assignment.SubjectType == "User"
                ? "SELECT EXISTS (SELECT 1 FROM users WHERE tenant_id = @tenant_id AND user_id = @subject_id AND is_active)"
                : "SELECT EXISTS (SELECT 1 FROM repository_groups WHERE tenant_id = @tenant_id AND group_id = @subject_id AND is_active)";
            await using var subject = new NpgsqlCommand(subjectSql, connection, transaction);
            subject.Parameters.AddWithValue("tenant_id", tenantId);
            subject.Parameters.AddWithValue("subject_id", assignment.SubjectId);
            if (!((bool?)await subject.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new ArgumentException("One or more selected users or groups are unavailable.");
            if (assignment.RepositoryRoleId is Guid roleId)
            {
                await using var role = new NpgsqlCommand("""
                    SELECT EXISTS (SELECT 1 FROM repository_roles
                    WHERE repository_role_id = @role_id AND is_active AND (tenant_id IS NULL OR tenant_id = @tenant_id))
                    """, connection, transaction);
                role.Parameters.AddWithValue("role_id", roleId);
                role.Parameters.AddWithValue("tenant_id", tenantId);
                if (!((bool?)await role.ExecuteScalarAsync(cancellationToken) ?? false))
                    throw new ArgumentException("One or more selected repository roles are unavailable.");
            }
        }
    }

    private static async ValueTask ValidateRestrictedAccessSafetyAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyCollection<SaveRepositoryAccessAssignment> assignments, CancellationToken cancellationToken)
    {
        var allowedRoleIds = assignments
            .Where(value => value.Effect == "Allow" && value.RepositoryRoleId.HasValue)
            .Select(value => value.RepositoryRoleId!.Value)
            .Distinct()
            .ToArray();
        if (allowedRoleIds.Length == 0)
        {
            RepositoryPermissionModel.ValidateRestrictedAccessSafety(false, false);
            return;
        }

        await using var command = new NpgsqlCommand("""
            SELECT COALESCE(bool_or(permission_code = @browse), false),
                   COALESCE(bool_or(permission_code = @manage), false)
            FROM repository_role_permissions
            WHERE repository_role_id = ANY(@role_ids)
              AND permission_code IN (@browse, @manage)
            """, connection, transaction);
        command.Parameters.AddWithValue("role_ids", allowedRoleIds);
        command.Parameters.AddWithValue("browse", RepositoryPermissionCodes.Browse);
        command.Parameters.AddWithValue("manage", RepositoryPermissionCodes.ManageAccess);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        RepositoryPermissionModel.ValidateRestrictedAccessSafety(reader.GetBoolean(0), reader.GetBoolean(1));
    }

    private static async ValueTask InsertAssignmentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid scopeId,
        SaveRepositoryAccessAssignment value, string updatedBy, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO repository_access_assignments (
                assignment_id, security_scope_id, tenant_id, subject_type, user_id, group_id,
                repository_role_id, effect, created_by)
            VALUES (gen_random_uuid(), @scope_id, @tenant_id, @subject_type, @user_id, @group_id,
                    @role_id, @effect, @updated_by)
            """, connection, transaction);
        command.Parameters.AddWithValue("scope_id", scopeId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("subject_type", value.SubjectType);
        command.Parameters.Add(new NpgsqlParameter("user_id", NpgsqlDbType.Uuid)
            { Value = value.SubjectType == "User" ? value.SubjectId : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("group_id", NpgsqlDbType.Uuid)
            { Value = value.SubjectType == "Group" ? value.SubjectId : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("role_id", NpgsqlDbType.Uuid)
            { Value = (object?)value.RepositoryRoleId ?? DBNull.Value });
        command.Parameters.AddWithValue("effect", value.Effect);
        command.Parameters.AddWithValue("updated_by", updatedBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddScopeParameters(NpgsqlCommand command, string tenantId, Guid roomId, Guid? folderId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.Add(new NpgsqlParameter("folder_id", NpgsqlDbType.Uuid)
            { Value = (object?)folderId ?? DBNull.Value });
    }

    private sealed record ResolvedScope(Guid ScopeId, Guid? FolderId, long Version, string Name);
    private sealed record ExplainedAssignment(
        string Effect, string SubjectName, string? RoleName, IReadOnlyList<string> Permissions);
}
