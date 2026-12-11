using System.Security.Cryptography;
using System.Text;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSaasAdministrationRepository(NpgsqlDataSource dataSource)
    : ISaasAdministrationRepository
{
    public async ValueTask<SaasSubscriptionSummary?> GetSubscriptionAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT subscription.tenant_id, subscription.plan_code, plan.display_name,
                   subscription.status, subscription.purchased_seats,
                   (SELECT count(*)::integer
                    FROM saas_memberships membership
                    WHERE membership.tenant_id = subscription.tenant_id
                      AND membership.content_role IS NOT NULL
                      AND membership.status IN ('Active', 'Suspended')),
                   (SELECT count(*)::integer
                    FROM saas_member_invitations invitation
                    WHERE invitation.tenant_id = subscription.tenant_id
                      AND invitation.content_role IS NOT NULL
                      AND invitation.status = 'Pending'
                      AND invitation.expires_at > @at),
                   subscription.current_period_starts_at,
                   subscription.current_period_ends_at,
                   subscription.version
            FROM saas_subscriptions subscription
            JOIN product_plans plan ON plan.plan_code = subscription.plan_code
            WHERE subscription.tenant_id = @tenant_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var assigned = reader.GetInt32(5);
        var pending = reader.GetInt32(6);
        var purchased = reader.GetInt32(4);
        return new SaasSubscriptionSummary(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            Enum.Parse<SaasSubscriptionStatus>(reader.GetString(3), true),
            purchased,
            assigned,
            pending,
            Math.Max(0, purchased - assigned - pending),
            reader.GetFieldValue<DateTimeOffset>(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetInt64(9));
    }

    public async ValueTask<SaasRoomOverview> GetRoomOverviewAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT room.room_id, room.room_code, room.display_name, room.description,
                   room.status, room.created_at, room.updated_at,
                   COALESCE(member_stats.member_count, 0)::integer,
                   COALESCE(document_stats.document_count, 0)::bigint,
                   COALESCE(document_stats.storage_bytes, 0)::bigint,
                   COALESCE(configuration_stats.override_count, 0)::integer,
                   GREATEST(
                       room.updated_at,
                       COALESCE(member_stats.last_activity_at, room.updated_at),
                       COALESCE(document_stats.last_activity_at, room.updated_at),
                       COALESCE(configuration_stats.last_activity_at, room.updated_at))
            FROM rooms room
            LEFT JOIN LATERAL (
                SELECT count(*)::integer AS member_count,
                       max(membership.updated_at) AS last_activity_at
                FROM saas_memberships membership
                WHERE membership.tenant_id = room.tenant_id
                  AND membership.status = 'Active'
                  AND membership.content_role IS NOT NULL
                  AND (
                      membership.all_rooms_access
                      OR EXISTS (
                          SELECT 1
                          FROM saas_membership_rooms assignment
                          WHERE assignment.tenant_id = membership.tenant_id
                            AND assignment.user_id = membership.user_id
                            AND assignment.room_id = room.room_id))
            ) member_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE document.status <> 'Deleted')::bigint AS document_count,
                       COALESCE(sum(document.size_bytes) FILTER (WHERE document.status <> 'Deleted'), 0)::bigint AS storage_bytes,
                       max(document.updated_at) AS last_activity_at
                FROM documents document
                WHERE document.tenant_id = room.tenant_id
                  AND document.room_id = room.room_id
            ) document_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*)::integer AS override_count,
                       max(configuration.updated_at) AS last_activity_at
                FROM configuration_values configuration
                WHERE configuration.tenant_id = room.tenant_id
                  AND configuration.scope_type = 'Room'
                  AND configuration.room_id = room.room_id
            ) configuration_stats ON true
            WHERE room.tenant_id = @tenant_id
            ORDER BY CASE room.status WHEN 'Active' THEN 0 WHEN 'Archived' THEN 2 ELSE 1 END,
                     room.display_name;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rooms = new List<SaasRoomOverviewItem>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rooms.Add(new SaasRoomOverviewItem(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.GetInt32(10),
                reader.GetFieldValue<DateTimeOffset>(5),
                reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetFieldValue<DateTimeOffset>(11)));
        }
        await reader.CloseAsync();

        const string assignedSql = """
            SELECT count(*)::integer
            FROM saas_memberships membership
            WHERE membership.tenant_id = @tenant_id
              AND membership.status = 'Active'
              AND membership.content_role IS NOT NULL
              AND (
                  membership.all_rooms_access
                  OR EXISTS (
                      SELECT 1
                      FROM saas_membership_rooms assignment
                      WHERE assignment.tenant_id = membership.tenant_id
                        AND assignment.user_id = membership.user_id))
            """;
        await using var assignedCommand = dataSource.CreateCommand(assignedSql);
        assignedCommand.Parameters.AddWithValue("tenant_id", tenantId);
        var assignedUsers = (int)(await assignedCommand.ExecuteScalarAsync(cancellationToken) ?? 0);
        return new SaasRoomOverview(
            new SaasRoomOverviewSummary(
                rooms.Count,
                rooms.Count(room => room.Status.Equals("Active", StringComparison.OrdinalIgnoreCase)),
                rooms.Count(room => room.Status.Equals("Archived", StringComparison.OrdinalIgnoreCase)),
                assignedUsers),
            rooms);
    }

    public async ValueTask<IReadOnlyList<SaasMemberRecord>> ListMembersAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT membership.user_id, users.display_name, users.email,
                   membership.content_role, membership.is_tenant_administrator,
                   membership.is_tenant_owner, membership.all_rooms_access,
                   ARRAY(SELECT room.room_id FROM saas_membership_rooms assignment
                         JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.tenant_id = membership.tenant_id AND assignment.user_id = membership.user_id
                         ORDER BY room.display_name),
                   ARRAY(SELECT room.room_code FROM saas_membership_rooms assignment
                         JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.tenant_id = membership.tenant_id AND assignment.user_id = membership.user_id
                         ORDER BY room.display_name),
                   ARRAY(SELECT room.display_name FROM saas_membership_rooms assignment
                         JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.tenant_id = membership.tenant_id AND assignment.user_id = membership.user_id
                         ORDER BY room.display_name),
                   membership.status, membership.version, membership.joined_at, membership.updated_at
            FROM saas_memberships membership
            JOIN users
              ON users.tenant_id = membership.tenant_id
             AND users.user_id = membership.user_id
            WHERE membership.tenant_id = @tenant_id
            ORDER BY membership.is_tenant_administrator DESC, users.display_name, users.email
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<SaasMemberRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(ReadMember(reader));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<SaasMemberRecord>> ListMembersWithPermissionAsync(
        string tenantId,
        string permissionCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(permissionCode))
            throw new ArgumentException("Permission code is required.", nameof(permissionCode));

        const string sql = """
            SELECT DISTINCT membership.user_id
            FROM saas_memberships membership
            JOIN saas_subscriptions subscription
              ON subscription.tenant_id = membership.tenant_id
            LEFT JOIN saas_access_roles role
              ON role.tenant_id = membership.tenant_id
             AND role.role_code = membership.content_role
             AND subscription.status IN ('Active', 'Trialing', 'PastDue')
            JOIN access_profile_permissions profile_permission
              ON (membership.is_tenant_administrator
                  AND profile_permission.access_profile_id = subscription.administrator_profile_id)
               OR profile_permission.access_profile_id = role.access_profile_id
            JOIN permissions permission
              ON permission.permission_code = profile_permission.permission_code
             AND permission.is_active
            WHERE membership.tenant_id = @tenant_id
              AND membership.status = 'Active'
              AND profile_permission.permission_code = @permission_code
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("permission_code", permissionCode.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var eligibleUserIds = new HashSet<Guid>();
        while (await reader.ReadAsync(cancellationToken)) eligibleUserIds.Add(reader.GetGuid(0));

        if (eligibleUserIds.Count == 0) return [];
        var members = await ListMembersAsync(tenantId, cancellationToken);
        return members.Where(member => eligibleUserIds.Contains(member.UserId)).ToArray();
    }

    public async ValueTask<IReadOnlyList<SaasInvitationRecord>> ListInvitationsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await ExpireInvitationsAsync(tenantId, at, cancellationToken);
        const string sql = """
            SELECT invitation_id, email, display_name, content_role,
                   is_tenant_administrator, all_rooms_access,
                   ARRAY(SELECT room.room_id FROM saas_invitation_rooms assignment
                         JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.invitation_id = invitation.invitation_id ORDER BY room.display_name),
                   ARRAY(SELECT room.room_code FROM saas_invitation_rooms assignment
                         JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.invitation_id = invitation.invitation_id ORDER BY room.display_name),
                   ARRAY(SELECT room.display_name FROM saas_invitation_rooms assignment
                         JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.invitation_id = invitation.invitation_id ORDER BY room.display_name),
                   status, expires_at, created_at, version
            FROM saas_member_invitations invitation
            WHERE tenant_id = @tenant_id
            ORDER BY created_at DESC
            LIMIT 100
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<SaasInvitationRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(ReadInvitation(reader));
        }
        return values;
    }

    public async ValueTask<CreatedSaasInvitation> CreateInvitationAsync(
        CreateSaasInvitationCommand value,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        SaasMembershipRules.ValidateAccess(value.ContentRole, value.IsTenantAdministrator, value.RoomAccessScope, value.RoomIds);
        var email = NormalizeEmail(value.Email);
        if (email.Length > 320) throw new ArgumentException("Email address is too long.");
        if (value.ExpiresAt <= at) throw new ArgumentException("Invitation expiry must be in the future.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ExpireInvitationsAsync(connection, transaction, value.TenantId, at, cancellationToken);
        var subscription = await LockSubscriptionAsync(
            connection, transaction, value.TenantId, cancellationToken);
        if (subscription.Status is not ("Active" or "Trialing"))
        {
            throw new SaasAdministrationConflictException(
                "SubscriptionNotActive",
                "New members cannot be invited while the subscription is not active.");
        }
        await EnsureRoleExistsAsync(
            connection, transaction, value.TenantId, value.ContentRole, cancellationToken);
        await EnsureRoomsAvailableAsync(
            connection, transaction, value.TenantId, value.RoomIds, cancellationToken);
        await EnsureEmailAvailableAsync(
            connection, transaction, value.TenantId, email, cancellationToken);
        if (value.ContentRole is not null)
        {
            await EnsureCapacityAsync(
                connection, transaction, value.TenantId,
                subscription.PurchasedSeats, at, null, cancellationToken);
        }

        var invitationId = Guid.NewGuid();
        var acceptanceToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
            .ToLowerInvariant();
        var tokenHash = HashToken(acceptanceToken);
        const string sql = """
            INSERT INTO saas_member_invitations (
                invitation_id, tenant_id, email, normalized_email, display_name,
                content_role, is_tenant_administrator, status, invited_by_user_id,
                all_rooms_access, expires_at, token_hash, version, created_at, updated_at)
            VALUES (
                @invitation_id, @tenant_id, @email, @normalized_email, @display_name,
                @content_role, @is_admin, 'Pending', @invited_by_user_id,
                @all_rooms_access, @expires_at, @token_hash, 1, @created_at, @created_at)
            RETURNING invitation_id, email, display_name, content_role,
                      is_tenant_administrator, all_rooms_access,
                      ARRAY[]::uuid[], ARRAY[]::text[], ARRAY[]::text[],
                      status, expires_at, created_at, version
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("invitation_id", invitationId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("normalized_email", email);
        command.Parameters.AddWithValue(
            "display_name",
            NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(value.DisplayName)
                ? DBNull.Value
                : value.DisplayName.Trim());
        command.Parameters.AddWithValue(
            "content_role",
            NpgsqlDbType.Text,
            value.ContentRole is null ? DBNull.Value : value.ContentRole.Value.ToString());
        command.Parameters.AddWithValue("is_admin", value.IsTenantAdministrator);
        command.Parameters.AddWithValue("all_rooms_access", value.RoomAccessScope is SaasRoomAccessScope.AllCurrentAndFuture);
        command.Parameters.AddWithValue("invited_by_user_id", value.InvitedByUserId);
        command.Parameters.AddWithValue("expires_at", value.ExpiresAt);
        command.Parameters.AddWithValue("token_hash", NpgsqlDbType.Bytea, tokenHash);
        command.Parameters.AddWithValue("created_at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var saved = ReadInvitation(reader);
        await reader.CloseAsync();
        await ReplaceInvitationRoomsAsync(connection, transaction, invitationId, value.TenantId, value.RoomIds, cancellationToken);
        saved = saved with { Rooms = await ReadInvitationRoomsAsync(connection, transaction, invitationId, cancellationToken) };
        await transaction.CommitAsync(cancellationToken);
        return new CreatedSaasInvitation(saved, acceptanceToken);
    }

    public async ValueTask<SaasInvitationPreview?> FindInvitationAsync(
        string acceptanceToken,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT invitation.invitation_id, invitation.tenant_id, tenant.display_name,
                   invitation.email, invitation.display_name, invitation.content_role,
                   invitation.is_tenant_administrator, invitation.all_rooms_access,
                   ARRAY(SELECT room.room_id FROM saas_invitation_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.invitation_id = invitation.invitation_id ORDER BY room.display_name),
                   ARRAY(SELECT room.room_code FROM saas_invitation_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.invitation_id = invitation.invitation_id ORDER BY room.display_name),
                   ARRAY(SELECT room.display_name FROM saas_invitation_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.invitation_id = invitation.invitation_id ORDER BY room.display_name),
                   invitation.status, invitation.expires_at
            FROM saas_member_invitations invitation
            JOIN tenants tenant ON tenant.tenant_id = invitation.tenant_id
            WHERE invitation.token_hash = @token_hash
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue(
            "token_hash", NpgsqlDbType.Bytea, HashToken(acceptanceToken));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var status = Enum.Parse<SaasInvitationStatus>(reader.GetString(11), true);
        if (status is SaasInvitationStatus.Pending
            && reader.GetFieldValue<DateTimeOffset>(12) <= at)
        {
            status = SaasInvitationStatus.Expired;
        }
        return new SaasInvitationPreview(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5)
                ? null
                : Enum.Parse<SaasContentRole>(reader.GetString(5), true),
            reader.GetBoolean(6),
            reader.GetBoolean(7) ? SaasRoomAccessScope.AllCurrentAndFuture
                : reader.GetFieldValue<Guid[]>(8).Length > 0 ? SaasRoomAccessScope.Selected : SaasRoomAccessScope.None,
            ReadRooms(reader, 8),
            status,
            reader.GetFieldValue<DateTimeOffset>(12));
    }

    public async ValueTask<SaasMemberRecord> AcceptInvitationAsync(
        string acceptanceToken,
        Guid userId,
        string verifiedEmail,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = NormalizeEmail(verifiedEmail);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string selectSql = """
            SELECT invitation.invitation_id, invitation.tenant_id,
                   invitation.normalized_email, invitation.content_role,
                   invitation.is_tenant_administrator, invitation.invited_by_user_id,
                   invitation.all_rooms_access, invitation.status, invitation.expires_at, subscription.status
            FROM saas_member_invitations invitation
            JOIN saas_subscriptions subscription
              ON subscription.tenant_id = invitation.tenant_id
            WHERE invitation.token_hash = @token_hash
            FOR UPDATE OF invitation, subscription
            """;
        Guid invitationId;
        string tenantId;
        string? contentRole;
        bool isAdministrator;
        bool allRoomsAccess;
        Guid invitedBy;
        await using (var select = new NpgsqlCommand(selectSql, connection, transaction))
        {
            select.Parameters.AddWithValue(
                "token_hash", NpgsqlDbType.Bytea, HashToken(acceptanceToken));
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new KeyNotFoundException("Invitation was not found.");
            }
            invitationId = reader.GetGuid(0);
            tenantId = reader.GetString(1);
            if (!string.Equals(reader.GetString(2), normalizedEmail, StringComparison.Ordinal))
            {
                throw new SaasAdministrationConflictException(
                    "InvitationEmailMismatch",
                    "Sign in with the verified email address that received this invitation.");
            }
            allRoomsAccess = reader.GetBoolean(6);
            if (reader.GetString(7) is not "Pending")
            {
                throw new SaasAdministrationConflictException(
                    "InvitationNotPending",
                    "This invitation has already been used or revoked.");
            }
            if (reader.GetFieldValue<DateTimeOffset>(8) <= at)
            {
                throw new SaasAdministrationConflictException(
                    "InvitationExpired",
                    "This invitation has expired.");
            }
            if (reader.GetString(9) is not ("Active" or "Trialing"))
            {
                throw new SaasAdministrationConflictException(
                    "SubscriptionNotActive",
                    "The inviting organization does not currently accept new members.");
            }
            contentRole = reader.IsDBNull(3) ? null : reader.GetString(3);
            isAdministrator = reader.GetBoolean(4);
            invitedBy = reader.GetGuid(5);
        }

        const string membershipSql = """
            INSERT INTO saas_memberships (
                tenant_id, user_id, content_role, is_tenant_administrator, status,
                all_rooms_access, invited_by_user_id, joined_at, version, created_at, updated_at)
            VALUES (
                @tenant_id, @user_id, @content_role, @is_admin, 'Active',
                @all_rooms_access, @invited_by, @at, 1, @at, @at)
            ON CONFLICT (tenant_id, user_id) DO UPDATE
            SET content_role = EXCLUDED.content_role,
                is_tenant_administrator = EXCLUDED.is_tenant_administrator,
                all_rooms_access = EXCLUDED.all_rooms_access,
                status = 'Active',
                invited_by_user_id = EXCLUDED.invited_by_user_id,
                joined_at = @at,
                suspended_at = NULL,
                removed_at = NULL,
                version = saas_memberships.version + 1,
                updated_at = @at
            WHERE saas_memberships.status = 'Removed'
            """;
        await using (var membership = new NpgsqlCommand(membershipSql, connection, transaction))
        {
            membership.Parameters.AddWithValue("tenant_id", tenantId);
            membership.Parameters.AddWithValue("user_id", userId);
            membership.Parameters.AddWithValue(
                "content_role", NpgsqlDbType.Text, (object?)contentRole ?? DBNull.Value);
            membership.Parameters.AddWithValue("is_admin", isAdministrator);
            membership.Parameters.AddWithValue("all_rooms_access", allRoomsAccess);
            membership.Parameters.AddWithValue("invited_by", invitedBy);
            membership.Parameters.AddWithValue("at", at);
            if (await membership.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new SaasAdministrationConflictException(
                    "MembershipAlreadyExists",
                    "This user already belongs to the organization.");
            }
        }

        await CopyInvitationRoomsAsync(connection, transaction, invitationId, tenantId, userId, invitedBy, cancellationToken);

        const string invitationSql = """
            UPDATE saas_member_invitations
            SET status = 'Accepted', accepted_by_user_id = @user_id,
                accepted_at = @at, updated_at = @at, version = version + 1
            WHERE invitation_id = @invitation_id AND status = 'Pending'
            """;
        await using (var invitation = new NpgsqlCommand(invitationSql, connection, transaction))
        {
            invitation.Parameters.AddWithValue("invitation_id", invitationId);
            invitation.Parameters.AddWithValue("user_id", userId);
            invitation.Parameters.AddWithValue("at", at);
            if (await invitation.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new SaasAdministrationConflictException(
                    "InvitationChanged",
                    "The invitation changed while it was being accepted.");
            }
        }

        var saved = await ReadMemberAsync(
            connection, transaction, tenantId, userId, cancellationToken)
            ?? throw new InvalidOperationException("Accepted membership could not be read.");
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<SaasInvitationRecord?> RevokeInvitationAsync(
        string tenantId,
        Guid invitationId,
        Guid revokedByUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE saas_member_invitations
            SET status = 'Revoked', revoked_at = @at, updated_at = @at,
                version = version + 1
            WHERE tenant_id = @tenant_id AND invitation_id = @invitation_id
              AND status = 'Pending'
            RETURNING invitation_id, email, display_name, content_role,
                      is_tenant_administrator, all_rooms_access,
                      ARRAY[]::uuid[], ARRAY[]::text[], ARRAY[]::text[],
                      status, expires_at, created_at, version
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("invitation_id", invitationId);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInvitation(reader) : null;
    }

    public async ValueTask<SaasMemberRecord> UpdateMemberAsync(
        UpdateSaasMemberCommand value,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        SaasMembershipRules.ValidateAccess(value.ContentRole, value.IsTenantAdministrator, value.RoomAccessScope, value.RoomIds);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ExpireInvitationsAsync(connection, transaction, value.TenantId, at, cancellationToken);
        var subscription = await LockSubscriptionAsync(
            connection, transaction, value.TenantId, cancellationToken);
        var current = await LockMembershipAsync(
            connection, transaction, value.TenantId, value.UserId, cancellationToken)
            ?? throw new KeyNotFoundException("SaaS member was not found.");
        var currentMember = await ReadMemberAsync(
            connection, transaction, value.TenantId, value.UserId, cancellationToken)
            ?? throw new KeyNotFoundException("SaaS member was not found.");
        if (current.Version != value.ExpectedVersion)
        {
            throw new AccessAdministrationConcurrencyException(
                $"SaaS membership version mismatch. Current version is {current.Version}.");
        }
        if (current.IsTenantOwner &&
            (!value.IsTenantAdministrator || value.Status is not SaasMembershipStatus.Active))
            throw new SaasAdministrationConflictException(
                "TenantOwnerProtected",
                "The tenant owner cannot be removed, suspended, or demoted.");

        var removesActiveAdmin = current.IsTenantAdministrator
            && current.Status is SaasMembershipStatus.Active
            && (!value.IsTenantAdministrator || value.Status is not SaasMembershipStatus.Active);
        if (removesActiveAdmin)
        {
            await EnsureAnotherAdministratorAsync(
                connection, transaction, value.TenantId, value.UserId, cancellationToken);
        }
        await EnsureRoleExistsAsync(
            connection, transaction, value.TenantId, value.ContentRole, cancellationToken);
        await EnsureRoomsAvailableAsync(
            connection, transaction, value.TenantId, value.RoomIds, cancellationToken);
        var newlyConsumesSeat = SaasMembershipRules.ConsumesSeat(value.ContentRole, value.Status)
            && !SaasMembershipRules.ConsumesSeat(current.ContentRole, current.Status);
        if (newlyConsumesSeat)
        {
            await EnsureCapacityAsync(
                connection, transaction, value.TenantId,
                subscription.PurchasedSeats, at, value.UserId, cancellationToken);
        }

        const string sql = """
            UPDATE saas_memberships
            SET content_role = @content_role,
                is_tenant_administrator = @is_admin,
                all_rooms_access = @all_rooms_access,
                status = @status,
                suspended_at = CASE WHEN @status = 'Suspended' THEN @at ELSE NULL END,
                removed_at = CASE WHEN @status = 'Removed' THEN @at ELSE NULL END,
                version = version + 1,
                updated_at = @at
            WHERE tenant_id = @tenant_id AND user_id = @user_id
              AND version = @expected_version
            """;
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", value.TenantId);
            command.Parameters.AddWithValue("user_id", value.UserId);
            command.Parameters.AddWithValue(
                "content_role",
                NpgsqlDbType.Text,
                value.ContentRole is null ? DBNull.Value : value.ContentRole.Value.ToString());
            command.Parameters.AddWithValue("is_admin", value.IsTenantAdministrator);
            command.Parameters.AddWithValue("all_rooms_access", value.RoomAccessScope is SaasRoomAccessScope.AllCurrentAndFuture);
            command.Parameters.AddWithValue("status", value.Status.ToString());
            command.Parameters.AddWithValue("at", at);
            command.Parameters.AddWithValue("expected_version", value.ExpectedVersion);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new AccessAdministrationConcurrencyException(
                    "SaaS membership was changed by another administrator.");
            }
        }
        await ReplaceMembershipRoomsAsync(connection, transaction, value.TenantId, value.UserId, value.UpdatedByUserId, value.RoomIds, cancellationToken);

        var saved = await ReadMemberAsync(
            connection, transaction, value.TenantId, value.UserId, cancellationToken)
            ?? throw new InvalidOperationException("SaaS membership could not be read after update.");
        if (saved.Status is SaasMembershipStatus.Active && AccessChanged(currentMember, saved))
        {
            await PostgreSqlUserNotificationPublisher.PublishAsync(
                connection, transaction, new(
                    value.TenantId,
                    value.UserId.ToString(),
                    null,
                    "WorkspaceAccessChanged",
                    "SaasMembership",
                    value.UserId.ToString(),
                    UserNotificationSeverity.Attention,
                    "Your workspace access changed",
                    AccessChangeMessage(currentMember, saved),
                    "/documents",
                    false,
                    $"WorkspaceAccessChanged:{value.UserId}:{saved.Version}",
                    value.UpdatedByUserId.ToString(),
                    new Dictionary<string, string>
                    {
                        ["contentRole"] = saved.ContentRole?.ToString() ?? "None",
                        ["roomAccessScope"] = saved.RoomAccessScope.ToString(),
                        ["status"] = saved.Status.ToString()
                    }), cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    private static bool AccessChanged(SaasMemberRecord before, SaasMemberRecord after) =>
        before.ContentRole != after.ContentRole
        || before.IsTenantAdministrator != after.IsTenantAdministrator
        || before.RoomAccessScope != after.RoomAccessScope
        || before.Status != after.Status
        || !before.Rooms.Select(room => room.RoomId).ToHashSet()
            .SetEquals(after.Rooms.Select(room => room.RoomId));

    private static string AccessChangeMessage(SaasMemberRecord before, SaasMemberRecord after)
    {
        if (before.Status is not SaasMembershipStatus.Active)
            return "Your Contentverse access was restored. Open Documents to continue working.";
        return after.RoomAccessScope switch
        {
            SaasRoomAccessScope.AllCurrentAndFuture =>
                "Your administrator updated your access. You can now work in all rooms.",
            SaasRoomAccessScope.Selected =>
                $"Your administrator updated your access. You can now work in {after.Rooms.Count} selected room{(after.Rooms.Count == 1 ? string.Empty : "s")}.",
            _ => "Your administrator updated your access. You currently have no room access."
        };
    }

    public async ValueTask<IReadOnlySet<Guid>> ListAccessibleRoomIdsAsync(
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT room.room_id
            FROM saas_memberships membership
            JOIN rooms room ON room.tenant_id = membership.tenant_id
            WHERE membership.tenant_id = @tenant_id
              AND membership.user_id = @user_id
              AND membership.status = 'Active'
              AND membership.content_role IS NOT NULL
              AND room.status = 'Active'
              AND (membership.all_rooms_access OR EXISTS (
                    SELECT 1 FROM saas_membership_rooms assignment
                    WHERE assignment.tenant_id = membership.tenant_id
                      AND assignment.user_id = membership.user_id
                      AND assignment.room_id = room.room_id))
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var roomIds = new HashSet<Guid>();
        while (await reader.ReadAsync(cancellationToken)) roomIds.Add(reader.GetGuid(0));
        return roomIds;
    }

    public async ValueTask<bool> CanAccessRoomAsync(
        string tenantId,
        Guid userId,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        var rooms = await ListAccessibleRoomIdsAsync(tenantId, userId, cancellationToken);
        return rooms.Contains(roomId);
    }

    private async ValueTask ExpireInvitationsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE saas_member_invitations
            SET status = 'Expired', updated_at = @at, version = version + 1
            WHERE tenant_id = @tenant_id AND status = 'Pending' AND expires_at <= @at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ExpireInvitationsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE saas_member_invitations
            SET status = 'Expired', updated_at = @at, version = version + 1
            WHERE tenant_id = @tenant_id AND status = 'Pending' AND expires_at <= @at
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<LockedSubscription> LockSubscriptionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT purchased_seats, status
            FROM saas_subscriptions
            WHERE tenant_id = @tenant_id
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new LockedSubscription(reader.GetInt32(0), reader.GetString(1))
            : throw new SaasAdministrationConflictException(
                "SubscriptionNotFound",
                "The tenant has no SaaS subscription.");
    }

    private static async ValueTask EnsureRoleExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        SaasContentRole? role,
        CancellationToken cancellationToken)
    {
        if (role is null) return;
        const string sql = """
            SELECT EXISTS (
                SELECT 1 FROM saas_access_roles
                WHERE tenant_id = @tenant_id AND role_code = @role_code)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("role_code", role.Value.ToString());
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
        {
            throw new SaasAdministrationConflictException(
                "ContentRoleUnavailable",
                $"The SaaS content role '{role}' is not configured for this subscription.");
        }
    }

    private static async ValueTask EnsureEmailAvailableAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string normalizedEmail,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                EXISTS (
                    SELECT 1
                    FROM users
                    JOIN saas_memberships membership
                      ON membership.tenant_id = users.tenant_id
                     AND membership.user_id = users.user_id
                    WHERE users.tenant_id = @tenant_id
                      AND lower(users.email) = @email
                      AND membership.status <> 'Removed'),
                EXISTS (
                    SELECT 1
                    FROM saas_member_invitations
                    WHERE tenant_id = @tenant_id
                      AND normalized_email = @email
                      AND status = 'Pending')
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("email", normalizedEmail);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        if (reader.GetBoolean(0))
        {
            throw new SaasAdministrationConflictException(
                "MemberAlreadyExists",
                "A member with this email address already exists.");
        }
        if (reader.GetBoolean(1))
        {
            throw new SaasAdministrationConflictException(
                "InvitationAlreadyPending",
                "An active invitation already exists for this email address.");
        }
    }

    private static async ValueTask EnsureCapacityAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        int purchasedSeats,
        DateTimeOffset at,
        Guid? excludedUserId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                (SELECT count(*)
                 FROM saas_memberships
                 WHERE tenant_id = @tenant_id
                   AND content_role IS NOT NULL
                   AND status IN ('Active', 'Suspended')
                   AND (@excluded_user_id IS NULL OR user_id <> @excluded_user_id))
              + (SELECT count(*)
                 FROM saas_member_invitations
                 WHERE tenant_id = @tenant_id
                   AND content_role IS NOT NULL
                   AND status = 'Pending'
                   AND expires_at > @at)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue(
            "excluded_user_id",
            NpgsqlDbType.Uuid,
            (object?)excludedUserId ?? DBNull.Value);
        var used = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (used >= purchasedSeats)
        {
            throw new SaasAdministrationConflictException(
                "MemberCapacityReached",
                "All purchased user seats are assigned or reserved by pending invitations.");
        }
    }

    private static async ValueTask<LockedMembership?> LockMembershipAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT content_role, is_tenant_administrator, is_tenant_owner, status, version
            FROM saas_memberships
            WHERE tenant_id = @tenant_id AND user_id = @user_id
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new LockedMembership(
                reader.IsDBNull(0)
                    ? null
                    : Enum.Parse<SaasContentRole>(reader.GetString(0), true),
                reader.GetBoolean(1),
                reader.GetBoolean(2),
                Enum.Parse<SaasMembershipStatus>(reader.GetString(3), true),
                reader.GetInt64(4))
            : null;
    }

    private static async ValueTask EnsureAnotherAdministratorAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid excludedUserId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT count(*)
            FROM saas_memberships
            WHERE tenant_id = @tenant_id
              AND user_id <> @excluded_user_id
              AND is_tenant_administrator
              AND status = 'Active'
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("excluded_user_id", excludedUserId);
        var count = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (count == 0)
        {
            throw new SaasAdministrationConflictException(
                "LastAdministratorProtected",
                "The final active tenant administrator cannot be removed, suspended, or demoted.");
        }
    }

    private static async ValueTask<SaasMemberRecord?> ReadMemberAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT membership.user_id, users.display_name, users.email,
                   membership.content_role, membership.is_tenant_administrator,
                   membership.is_tenant_owner, membership.all_rooms_access,
                   ARRAY(SELECT room.room_id FROM saas_membership_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.tenant_id = membership.tenant_id AND assignment.user_id = membership.user_id ORDER BY room.display_name),
                   ARRAY(SELECT room.room_code FROM saas_membership_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.tenant_id = membership.tenant_id AND assignment.user_id = membership.user_id ORDER BY room.display_name),
                   ARRAY(SELECT room.display_name FROM saas_membership_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
                         WHERE assignment.tenant_id = membership.tenant_id AND assignment.user_id = membership.user_id ORDER BY room.display_name),
                   membership.status, membership.version, membership.joined_at, membership.updated_at
            FROM saas_memberships membership
            JOIN users
              ON users.tenant_id = membership.tenant_id
             AND users.user_id = membership.user_id
            WHERE membership.tenant_id = @tenant_id AND membership.user_id = @user_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadMember(reader) : null;
    }

    private static SaasMemberRecord ReadMember(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3)
                ? null
                : Enum.Parse<SaasContentRole>(reader.GetString(3), true),
            reader.GetBoolean(4),
            reader.GetBoolean(5),
            reader.GetBoolean(6) ? SaasRoomAccessScope.AllCurrentAndFuture
                : reader.GetFieldValue<Guid[]>(7).Length > 0 ? SaasRoomAccessScope.Selected : SaasRoomAccessScope.None,
            ReadRooms(reader, 7),
            Enum.Parse<SaasMembershipStatus>(reader.GetString(10), true),
            reader.GetInt64(11),
            reader.GetFieldValue<DateTimeOffset>(12),
            reader.GetFieldValue<DateTimeOffset>(13));

    private static SaasInvitationRecord ReadInvitation(NpgsqlDataReader reader) =>
        new(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3)
                ? null
                : Enum.Parse<SaasContentRole>(reader.GetString(3), true),
            reader.GetBoolean(4),
            reader.GetBoolean(5) ? SaasRoomAccessScope.AllCurrentAndFuture
                : reader.GetFieldValue<Guid[]>(6).Length > 0 ? SaasRoomAccessScope.Selected : SaasRoomAccessScope.None,
            ReadRooms(reader, 6),
            Enum.Parse<SaasInvitationStatus>(reader.GetString(9), true),
            reader.GetFieldValue<DateTimeOffset>(10),
            reader.GetFieldValue<DateTimeOffset>(11),
            reader.GetInt64(12));

    private static string NormalizeEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) throw new ArgumentException("Email is required.");
        return email.Trim().ToLowerInvariant();
    }

    private static byte[] HashToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 256)
        {
            throw new ArgumentException("Invitation token is invalid.");
        }
        return SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
    }

    private sealed record LockedSubscription(int PurchasedSeats, string Status);

    private sealed record LockedMembership(
        SaasContentRole? ContentRole,
        bool IsTenantAdministrator,
        bool IsTenantOwner,
        SaasMembershipStatus Status,
        long Version);

    private static IReadOnlyList<SaasRoomAccessRecord> ReadRooms(NpgsqlDataReader reader, int start)
    {
        var ids = reader.GetFieldValue<Guid[]>(start);
        var codes = reader.GetFieldValue<string[]>(start + 1);
        var names = reader.GetFieldValue<string[]>(start + 2);
        return ids.Select((id, index) => new SaasRoomAccessRecord(id, codes[index], names[index])).ToArray();
    }

    private static async ValueTask EnsureRoomsAvailableAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        IReadOnlySet<Guid> roomIds,
        CancellationToken cancellationToken)
    {
        if (roomIds.Count == 0) return;
        const string sql = """
            SELECT count(*) FROM rooms
            WHERE tenant_id = @tenant_id AND room_id = ANY(@room_ids) AND status <> 'Archived'
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_ids", roomIds.ToArray());
        var count = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (count != roomIds.Count)
            throw new SaasAdministrationConflictException("RoomAccessInvalid", "One or more selected rooms are unavailable.");
    }

    private static async ValueTask ReplaceMembershipRoomsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid userId,
        Guid actorUserId, IReadOnlySet<Guid> roomIds, CancellationToken cancellationToken)
    {
        await using (var delete = new NpgsqlCommand(
            "DELETE FROM saas_membership_rooms WHERE tenant_id = @tenant_id AND user_id = @user_id", connection, transaction))
        {
            delete.Parameters.AddWithValue("tenant_id", tenantId);
            delete.Parameters.AddWithValue("user_id", userId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }
        foreach (var roomId in roomIds)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO saas_membership_rooms (tenant_id, user_id, room_id, granted_by_user_id)
                VALUES (@tenant_id, @user_id, @room_id, @actor)
                """, connection, transaction);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            insert.Parameters.AddWithValue("user_id", userId);
            insert.Parameters.AddWithValue("room_id", roomId);
            insert.Parameters.AddWithValue("actor", actorUserId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async ValueTask ReplaceInvitationRoomsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid invitationId, string tenantId,
        IReadOnlySet<Guid> roomIds, CancellationToken cancellationToken)
    {
        foreach (var roomId in roomIds)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO saas_invitation_rooms (invitation_id, tenant_id, room_id)
                VALUES (@invitation_id, @tenant_id, @room_id)
                """, connection, transaction);
            insert.Parameters.AddWithValue("invitation_id", invitationId);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            insert.Parameters.AddWithValue("room_id", roomId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async ValueTask<IReadOnlyList<SaasRoomAccessRecord>> ReadInvitationRoomsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid invitationId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT room.room_id, room.room_code, room.display_name
            FROM saas_invitation_rooms assignment JOIN rooms room ON room.room_id = assignment.room_id
            WHERE assignment.invitation_id = @invitation_id ORDER BY room.display_name
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("invitation_id", invitationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rooms = new List<SaasRoomAccessRecord>();
        while (await reader.ReadAsync(cancellationToken))
            rooms.Add(new SaasRoomAccessRecord(reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        return rooms;
    }

    private static async ValueTask CopyInvitationRoomsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid invitationId, string tenantId,
        Guid userId, Guid grantedBy, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO saas_membership_rooms (tenant_id, user_id, room_id, granted_by_user_id)
            SELECT @tenant_id, @user_id, room_id, @granted_by
            FROM saas_invitation_rooms WHERE invitation_id = @invitation_id
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("granted_by", grantedBy);
        command.Parameters.AddWithValue("invitation_id", invitationId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
