using System.Net.Mail;
using Contentverse.Modules.Identity;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDirectorySynchronizationRepository(NpgsqlDataSource dataSource)
    : IDirectorySynchronizationRepository
{
    public async ValueTask<IReadOnlyList<DirectorySyncPolicyRecord>> ListPoliciesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT provider.tenant_id, provider.provider_id, provider.display_name,
                   COALESCE(policy.is_enabled, false), COALESCE(policy.missing_user_action, 'Keep'),
                   COALESCE(policy.grace_period_days, 7), COALESCE(policy.reactivate_when_found, true),
                   COALESCE(policy.release_named_seat, true), COALESCE(policy.row_version, 0),
                   policy.last_sync_at, policy.last_sync_status, COALESCE(policy.last_user_count, 0),
                   COALESCE(policy.last_group_count, 0), COALESCE(policy.updated_by, 'Not configured')
            FROM external_identity_providers provider
            LEFT JOIN directory_sync_policies policy
              ON policy.tenant_id = provider.tenant_id AND policy.provider_id = provider.provider_id
            WHERE provider.tenant_id = @tenant_id
            ORDER BY provider.display_name, provider.provider_id
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        var values = new List<DirectorySyncPolicyRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadPolicy(reader));
        return values;
    }

    public async ValueTask<DirectorySyncPolicyRecord> SavePolicyAsync(
        SaveDirectorySyncPolicyCommand value, CancellationToken cancellationToken = default)
    {
        ValidatePolicy(value);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        long currentVersion;
        await using (var read = new NpgsqlCommand("""
            SELECT COALESCE(policy.row_version, 0)
            FROM external_identity_providers provider
            LEFT JOIN directory_sync_policies policy
              ON policy.tenant_id = provider.tenant_id AND policy.provider_id = provider.provider_id
            WHERE provider.tenant_id = @tenant_id AND provider.provider_id = @provider_id
            FOR UPDATE OF provider
            """, connection, transaction))
        {
            AddProvider(read, value.TenantId, value.ProviderId);
            var result = await read.ExecuteScalarAsync(cancellationToken)
                ?? throw new ArgumentException("The selected identity provider is unavailable.");
            currentVersion = Convert.ToInt64(result);
        }
        if (value.ExpectedVersion.HasValue && value.ExpectedVersion.Value != currentVersion)
            throw new DirectorySyncConcurrencyException("The directory lifecycle policy changed in another session. Refresh and try again.");
        await using (var save = new NpgsqlCommand("""
            INSERT INTO directory_sync_policies
                (tenant_id, provider_id, is_enabled, missing_user_action, grace_period_days,
                 reactivate_when_found, release_named_seat, row_version, updated_by)
            VALUES (@tenant_id, @provider_id, @enabled, @action, @grace,
                    @reactivate, @release_seat, 1, @actor)
            ON CONFLICT (tenant_id, provider_id) DO UPDATE SET
                is_enabled = EXCLUDED.is_enabled, missing_user_action = EXCLUDED.missing_user_action,
                grace_period_days = EXCLUDED.grace_period_days,
                reactivate_when_found = EXCLUDED.reactivate_when_found,
                release_named_seat = EXCLUDED.release_named_seat,
                row_version = directory_sync_policies.row_version + 1,
                updated_by = EXCLUDED.updated_by, updated_at = now()
            """, connection, transaction))
        {
            AddProvider(save, value.TenantId, value.ProviderId);
            save.Parameters.AddWithValue("enabled", value.IsEnabled);
            save.Parameters.AddWithValue("action", value.MissingUserAction);
            save.Parameters.AddWithValue("grace", value.GracePeriodDays);
            save.Parameters.AddWithValue("reactivate", value.ReactivateWhenFound);
            save.Parameters.AddWithValue("release_seat", value.ReleaseNamedSeat);
            save.Parameters.AddWithValue("actor", value.UpdatedBy);
            await save.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (await ListPoliciesAsync(value.TenantId, cancellationToken)).Single(item => item.ProviderId == value.ProviderId);
    }

    public async ValueTask<DirectorySyncRunRecord> ApplySnapshotAsync(
        ApplyDirectorySnapshotCommand value, CancellationToken cancellationToken = default)
    {
        var users = ValidateSnapshot(value);
        var startedAt = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        DirectoryPolicy policy;
        await using (var readPolicy = new NpgsqlCommand("""
            SELECT policy.missing_user_action, policy.grace_period_days,
                   policy.reactivate_when_found, policy.release_named_seat
            FROM directory_sync_policies policy
            JOIN external_identity_providers provider
              ON provider.tenant_id = policy.tenant_id AND provider.provider_id = policy.provider_id
            WHERE policy.tenant_id = @tenant_id AND policy.provider_id = @provider_id
              AND policy.is_enabled AND provider.is_enabled
            FOR UPDATE OF policy
            """, connection, transaction))
        {
            AddProvider(readPolicy, value.TenantId, value.ProviderId);
            await using var reader = await readPolicy.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new ArgumentException("Directory synchronization is not enabled for this identity provider.");
            policy = new(reader.GetString(0), reader.GetInt32(1), reader.GetBoolean(2), reader.GetBoolean(3));
        }
        var created = 0; var updated = 0; var reactivated = 0; var memberships = 0;
        var suspendedIds = new List<Guid>();
        foreach (var user in users)
        {
            var current = await FindUserAsync(connection, transaction, value.TenantId, value.ProviderId,
                user.Subject, user.Email, cancellationToken);
            var userId = current?.UserId ?? Guid.NewGuid();
            var shouldBeActive = user.IsEnabled && (current is null || current.IsActive || policy.ReactivateWhenFound);
            if (current is null)
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO users(user_id, tenant_id, display_name, email, is_active, created_at, updated_at)
                    VALUES (@user_id, @tenant_id, @name, @email, @active, now(), now())
                    """, connection, transaction);
                AddUser(insert, value.TenantId, userId, user, shouldBeActive);
                await insert.ExecuteNonQueryAsync(cancellationToken); created++;
            }
            else
            {
                await using var update = new NpgsqlCommand("""
                    UPDATE users SET display_name = @name, email = @email, is_active = @active, updated_at = now()
                    WHERE tenant_id = @tenant_id AND user_id = @user_id
                      AND (display_name IS DISTINCT FROM @name OR email IS DISTINCT FROM @email OR is_active IS DISTINCT FROM @active)
                    """, connection, transaction);
                AddUser(update, value.TenantId, userId, user, shouldBeActive);
                if (await update.ExecuteNonQueryAsync(cancellationToken) > 0) updated++;
                if (!current.IsActive && shouldBeActive) reactivated++;
                if (current.IsActive && !shouldBeActive) suspendedIds.Add(userId);
            }
            await using (var identity = new NpgsqlCommand("""
                INSERT INTO external_user_identities
                    (external_identity_id, user_id, tenant_id, provider_id, provider_subject,
                     user_principal_name, email, created_at, directory_last_seen_at, directory_missing_since)
                VALUES (gen_random_uuid(), @user_id, @tenant_id, @provider_id, @subject,
                        @email, @email, now(), @seen_at, NULL)
                ON CONFLICT (tenant_id, provider_id, provider_subject) DO UPDATE SET
                    user_principal_name = EXCLUDED.user_principal_name, email = EXCLUDED.email,
                    directory_last_seen_at = EXCLUDED.directory_last_seen_at, directory_missing_since = NULL
                """, connection, transaction))
            {
                AddProvider(identity, value.TenantId, value.ProviderId);
                identity.Parameters.AddWithValue("user_id", userId);
                identity.Parameters.AddWithValue("subject", user.Subject);
                identity.Parameters.AddWithValue("email", user.Email);
                identity.Parameters.AddWithValue("seen_at", startedAt);
                await identity.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var clear = new NpgsqlCommand(
                "DELETE FROM repository_user_external_groups WHERE tenant_id = @tenant_id AND user_id = @user_id",
                connection, transaction))
            {
                clear.Parameters.AddWithValue("tenant_id", value.TenantId); clear.Parameters.AddWithValue("user_id", userId);
                await clear.ExecuteNonQueryAsync(cancellationToken);
            }
            foreach (var group in user.Groups)
            {
                await using var insertGroup = new NpgsqlCommand("""
                    INSERT INTO repository_user_external_groups(tenant_id, user_id, external_group_id, observed_at)
                    VALUES (@tenant_id, @user_id, @group_id, @seen_at)
                    """, connection, transaction);
                insertGroup.Parameters.AddWithValue("tenant_id", value.TenantId); insertGroup.Parameters.AddWithValue("user_id", userId);
                insertGroup.Parameters.AddWithValue("group_id", group); insertGroup.Parameters.AddWithValue("seen_at", startedAt);
                await insertGroup.ExecuteNonQueryAsync(cancellationToken); memberships++;
            }
        }
        if (value.IsComplete)
        {
            await using (var markMissing = new NpgsqlCommand("""
                UPDATE external_user_identities
                SET directory_missing_since = COALESCE(directory_missing_since, @seen_at)
                WHERE tenant_id = @tenant_id AND provider_id = @provider_id
                  AND (directory_last_seen_at IS NULL OR directory_last_seen_at < @seen_at)
                """, connection, transaction))
            {
                AddProvider(markMissing, value.TenantId, value.ProviderId); markMissing.Parameters.AddWithValue("seen_at", startedAt);
                await markMissing.ExecuteNonQueryAsync(cancellationToken);
            }
            if (policy.MissingUserAction == "Suspend")
            {
                await using var suspend = new NpgsqlCommand("""
                    UPDATE users account SET is_active = false, updated_at = now()
                    WHERE account.tenant_id = @tenant_id AND account.is_active
                      AND EXISTS (SELECT 1 FROM external_user_identities identity
                                  WHERE identity.tenant_id = account.tenant_id AND identity.user_id = account.user_id
                                    AND identity.provider_id = @provider_id
                                    AND identity.directory_missing_since <= @seen_at - make_interval(days => @grace))
                      AND NOT EXISTS (SELECT 1 FROM external_user_identities present
                                      WHERE present.tenant_id = account.tenant_id AND present.user_id = account.user_id
                                        AND present.directory_last_seen_at >= @seen_at)
                    RETURNING account.user_id
                    """, connection, transaction);
                AddProvider(suspend, value.TenantId, value.ProviderId); suspend.Parameters.AddWithValue("seen_at", startedAt);
                suspend.Parameters.AddWithValue("grace", policy.GracePeriodDays);
                await using var reader = await suspend.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var suspendedId = reader.GetGuid(0);
                    if (!suspendedIds.Contains(suspendedId)) suspendedIds.Add(suspendedId);
                }
            }
        }
        if (policy.ReleaseNamedSeat && suspendedIds.Count > 0)
        {
            await using var release = new NpgsqlCommand("""
                UPDATE named_seat_assignments SET released_at = @seen_at, release_reason = 'DirectoryUserSuspended'
                WHERE tenant_id = @tenant_id AND user_id = ANY(@user_ids) AND released_at IS NULL
                """, connection, transaction);
            release.Parameters.AddWithValue("tenant_id", value.TenantId); release.Parameters.AddWithValue("seen_at", startedAt);
            release.Parameters.AddWithValue("user_ids", suspendedIds.ToArray());
            await release.ExecuteNonQueryAsync(cancellationToken);
        }
        var groupCount = users.SelectMany(user => user.Groups).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var completedAt = DateTimeOffset.UtcNow;
        await using (var run = new NpgsqlCommand("""
            INSERT INTO directory_sync_runs
                (run_id, tenant_id, provider_id, source, status, is_complete, received_users,
                 created_users, updated_users, suspended_users, reactivated_users, group_memberships,
                 started_at, completed_at)
            VALUES (@run_id, @tenant_id, @provider_id, @source, 'Succeeded', @complete, @received,
                    @created, @updated, @suspended, @reactivated, @memberships, @started, @completed)
            """, connection, transaction))
        {
            AddProvider(run, value.TenantId, value.ProviderId); run.Parameters.AddWithValue("run_id", runId);
            run.Parameters.AddWithValue("source", Normalize(value.Source, 100, "Snapshot source")); run.Parameters.AddWithValue("complete", value.IsComplete);
            run.Parameters.AddWithValue("received", users.Count); run.Parameters.AddWithValue("created", created); run.Parameters.AddWithValue("updated", updated);
            run.Parameters.AddWithValue("suspended", suspendedIds.Count); run.Parameters.AddWithValue("reactivated", reactivated);
            run.Parameters.AddWithValue("memberships", memberships); run.Parameters.AddWithValue("started", startedAt); run.Parameters.AddWithValue("completed", completedAt);
            await run.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var policyUpdate = new NpgsqlCommand("""
            UPDATE directory_sync_policies SET last_sync_at = @completed, last_sync_status = 'Succeeded',
                last_user_count = @users, last_group_count = @groups, updated_at = now()
            WHERE tenant_id = @tenant_id AND provider_id = @provider_id
            """, connection, transaction))
        {
            AddProvider(policyUpdate, value.TenantId, value.ProviderId); policyUpdate.Parameters.AddWithValue("completed", completedAt);
            policyUpdate.Parameters.AddWithValue("users", users.Count); policyUpdate.Parameters.AddWithValue("groups", groupCount);
            await policyUpdate.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(runId, value.TenantId, value.ProviderId, value.Source, "Succeeded", value.IsComplete,
            users.Count, created, updated, suspendedIds.Count, reactivated, memberships, null, startedAt, completedAt);
    }

    public async ValueTask<IReadOnlyList<DirectorySyncRunRecord>> ListRunsAsync(
        string tenantId, string? providerId, int limit, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT run_id, tenant_id, provider_id, source, status, is_complete, received_users,
                   created_users, updated_users, suspended_users, reactivated_users,
                   group_memberships, failure_reason, started_at, completed_at
            FROM directory_sync_runs
            WHERE tenant_id = @tenant_id AND (@provider_id IS NULL OR provider_id = @provider_id)
            ORDER BY completed_at DESC LIMIT @limit
            """);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.Add("provider_id", NpgsqlDbType.Text).Value = (object?)providerId ?? DBNull.Value;
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        var values = new List<DirectorySyncRunRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetBoolean(5),
            reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10), reader.GetInt32(11),
            reader.IsDBNull(12) ? null : reader.GetString(12), reader.GetFieldValue<DateTimeOffset>(13), reader.GetFieldValue<DateTimeOffset>(14)));
        return values;
    }

    private static async ValueTask<DirectoryUser?> FindUserAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, string providerId, string subject, string email, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT account.user_id, account.is_active
            FROM users account
            LEFT JOIN external_user_identities identity
              ON identity.tenant_id = account.tenant_id AND identity.user_id = account.user_id
             AND identity.provider_id = @provider_id AND identity.provider_subject = @subject
            WHERE account.tenant_id = @tenant_id
              AND (identity.external_identity_id IS NOT NULL OR lower(account.email) = lower(@email))
            ORDER BY (identity.external_identity_id IS NOT NULL) DESC LIMIT 1 FOR UPDATE OF account
            """, connection, transaction);
        AddProvider(command, tenantId, providerId); command.Parameters.AddWithValue("subject", subject); command.Parameters.AddWithValue("email", email);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new(reader.GetGuid(0), reader.GetBoolean(1)) : null;
    }

    private static List<DirectorySnapshotUser> ValidateSnapshot(ApplyDirectorySnapshotCommand value)
    {
        if (value.Users.Count > 10000) throw new ArgumentException("A directory snapshot cannot contain more than 10,000 users.");
        var subjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var users = new List<DirectorySnapshotUser>();
        foreach (var item in value.Users)
        {
            var subject = Normalize(item.Subject, 500, "Directory subject"); var name = Normalize(item.DisplayName, 200, "Display name");
            var email = item.Email.Trim().ToLowerInvariant();
            if (!MailAddress.TryCreate(email, out _) || email.Length > 320) throw new ArgumentException($"Directory user '{subject}' has an invalid email address.");
            if (!subjects.Add(subject) || !emails.Add(email)) throw new ArgumentException("Directory snapshot subjects and email addresses must be unique.");
            var groups = item.Groups.Select(group => Normalize(group, 500, "Directory group")).Distinct(StringComparer.OrdinalIgnoreCase).Take(500).ToArray();
            users.Add(new(subject, name, email, item.IsEnabled, groups));
        }
        return users;
    }

    private static void ValidatePolicy(SaveDirectorySyncPolicyCommand value)
    {
        if (value.MissingUserAction is not ("Keep" or "Suspend")) throw new ArgumentException("Missing-user action must be Keep or Suspend.");
        if (value.GracePeriodDays is < 0 or > 90) throw new ArgumentException("Grace period must be between 0 and 90 days.");
    }
    private static string Normalize(string value, int max, string label)
    {
        var normalized = value.Trim(); if (normalized.Length is < 1 || normalized.Length > max) throw new ArgumentException($"{label} is required and cannot exceed {max} characters."); return normalized;
    }
    private static void AddProvider(NpgsqlCommand command, string tenantId, string providerId)
    { command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("provider_id", providerId); }
    private static void AddUser(NpgsqlCommand command, string tenantId, Guid userId, DirectorySnapshotUser user, bool active)
    { command.Parameters.AddWithValue("tenant_id", tenantId); command.Parameters.AddWithValue("user_id", userId); command.Parameters.AddWithValue("name", user.DisplayName); command.Parameters.AddWithValue("email", user.Email); command.Parameters.AddWithValue("active", active); }
    private static DirectorySyncPolicyRecord ReadPolicy(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.GetString(4), reader.GetInt32(5),
        reader.GetBoolean(6), reader.GetBoolean(7), reader.GetInt64(8), reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
        reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetInt32(11), reader.GetInt32(12), reader.GetString(13));
    private sealed record DirectoryPolicy(string MissingUserAction, int GracePeriodDays, bool ReactivateWhenFound, bool ReleaseNamedSeat);
    private sealed record DirectoryUser(Guid UserId, bool IsActive);
}
