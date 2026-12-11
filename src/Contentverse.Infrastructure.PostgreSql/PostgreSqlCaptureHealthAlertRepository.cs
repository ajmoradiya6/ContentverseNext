using Contentverse.Modules.Capture;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCaptureHealthAlertRepository(NpgsqlDataSource dataSource) : ICaptureHealthAlertRepository
{
    public async ValueTask<IReadOnlyList<CaptureHealthAlertEvent>> EvaluateAsync(
        DateTimeOffset evaluatedAt, TimeSpan reminderInterval, int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        if (reminderInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(reminderInterval));

        var snapshots = await ListSnapshotsAsync(limit, cancellationToken);
        var events = new List<CaptureHealthAlertEvent>();
        foreach (var snapshot in snapshots)
        {
            var alert = await EvaluateTenantAsync(snapshot, evaluatedAt, reminderInterval, cancellationToken);
            if (alert is not null) events.Add(alert);
        }
        return events;
    }

    private async ValueTask<IReadOnlyList<HealthSnapshot>> ListSnapshotsAsync(
        int limit, CancellationToken cancellationToken)
    {
        const string sql = """
            WITH relevant_tenants AS (
                SELECT tenant_id FROM capture_sessions
                UNION SELECT tenant_id FROM capture_watch_enrollments
                UNION SELECT tenant_id FROM capture_health_alert_state
            ), session_health AS (
                SELECT tenant_id,
                       count(*) FILTER (WHERE staging_cleanup_error IS NOT NULL AND staging_cleanup_completed_at IS NULL) AS cleanup_failures,
                       count(*) FILTER (WHERE status = 'Processing' AND updated_at < now() - interval '2 hours') AS stale_processing,
                       count(*) FILTER (WHERE status = 'Open' AND expires_at <= now()) AS overdue_open
                FROM capture_sessions GROUP BY tenant_id
            ), watch_health AS (
                SELECT tenant_id, count(*) FILTER (WHERE is_enabled AND last_error IS NOT NULL) AS watch_errors
                FROM capture_watch_enrollments GROUP BY tenant_id
            )
            SELECT tenant.tenant_id,
                   COALESCE(session.cleanup_failures, 0), COALESCE(session.stale_processing, 0),
                   COALESCE(session.overdue_open, 0), COALESCE(watch.watch_errors, 0)
            FROM relevant_tenants tenant
            JOIN tenants owner ON owner.tenant_id = tenant.tenant_id AND owner.status = 'Active'
            LEFT JOIN session_health session ON session.tenant_id = tenant.tenant_id
            LEFT JOIN watch_health watch ON watch.tenant_id = tenant.tenant_id
            LEFT JOIN capture_health_alert_state alert_state ON alert_state.tenant_id = tenant.tenant_id
            ORDER BY alert_state.last_evaluated_at NULLS FIRST, tenant.tenant_id LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<HealthSnapshot>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2),
                reader.GetInt64(3), reader.GetInt64(4)));
        return result;
    }

    private async ValueTask<CaptureHealthAlertEvent?> EvaluateTenantAsync(
        HealthSnapshot snapshot, DateTimeOffset evaluatedAt, TimeSpan reminderInterval,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string ensureSql = """
            INSERT INTO capture_health_alert_state (tenant_id, last_evaluated_at, updated_at)
            VALUES (@tenant_id, @evaluated_at, @evaluated_at)
            ON CONFLICT (tenant_id) DO NOTHING
            """;
        await using (var ensure = new NpgsqlCommand(ensureSql, connection, transaction))
        {
            ensure.Parameters.AddWithValue("tenant_id", snapshot.TenantId);
            ensure.Parameters.AddWithValue("evaluated_at", evaluatedAt);
            await ensure.ExecuteNonQueryAsync(cancellationToken);
        }

        const string stateSql = """
            SELECT is_active, fingerprint, generation, activated_at, last_notification_at
            FROM capture_health_alert_state WHERE tenant_id = @tenant_id FOR UPDATE
            """;
        AlertState state;
        await using (var stateCommand = new NpgsqlCommand(stateSql, connection, transaction))
        {
            stateCommand.Parameters.AddWithValue("tenant_id", snapshot.TenantId);
            await using var reader = await stateCommand.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            state = new(reader.GetBoolean(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));
        }

        var hasIssues = snapshot.Total > 0;
        var fingerprint = hasIssues ? snapshot.Fingerprint : null;
        CaptureHealthAlertKind? kind = !state.IsActive && hasIssues ? CaptureHealthAlertKind.Activated
            : state.IsActive && !hasIssues ? CaptureHealthAlertKind.Resolved
            : state.IsActive && !string.Equals(state.Fingerprint, fingerprint, StringComparison.Ordinal) ? CaptureHealthAlertKind.Updated
            : state.IsActive && evaluatedAt - (state.LastNotificationAt ?? state.ActivatedAt ?? DateTimeOffset.MinValue) >= reminderInterval
                ? CaptureHealthAlertKind.Reminder : null;
        var generation = state.Generation + (kind is null ? 0 : 1);
        var activatedAt = kind == CaptureHealthAlertKind.Activated ? evaluatedAt : state.ActivatedAt;

        const string updateSql = """
            UPDATE capture_health_alert_state
            SET is_active = @is_active, fingerprint = @fingerprint, generation = @generation,
                activated_at = @activated_at, last_evaluated_at = @evaluated_at,
                last_notification_at = CASE WHEN @emitted THEN @evaluated_at ELSE last_notification_at END,
                resolved_at = CASE WHEN @resolved THEN @evaluated_at WHEN @is_active THEN NULL ELSE resolved_at END,
                updated_at = @evaluated_at
            WHERE tenant_id = @tenant_id
            """;
        await using (var update = new NpgsqlCommand(updateSql, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant_id", snapshot.TenantId);
            update.Parameters.AddWithValue("is_active", hasIssues);
            update.Parameters.AddWithValue("fingerprint", (object?)fingerprint ?? DBNull.Value);
            update.Parameters.AddWithValue("generation", generation);
            update.Parameters.AddWithValue("activated_at", (object?)activatedAt ?? DBNull.Value);
            update.Parameters.AddWithValue("evaluated_at", evaluatedAt);
            update.Parameters.AddWithValue("emitted", kind is not null);
            update.Parameters.AddWithValue("resolved", kind == CaptureHealthAlertKind.Resolved);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        IReadOnlyList<string> recipients = [];
        if (kind is not null) recipients = await ListRecipientsAsync(connection, transaction, snapshot.TenantId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return kind is null ? null : new(snapshot.TenantId, kind.Value, generation,
            snapshot.CleanupFailures, snapshot.StaleProcessing, snapshot.OverdueOpen,
            snapshot.WatchErrors, activatedAt, evaluatedAt, recipients);
    }

    private static async ValueTask<IReadOnlyList<string>> ListRecipientsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT DISTINCT lower(trim(users.email))
            FROM saas_memberships membership
            JOIN users ON users.tenant_id = membership.tenant_id AND users.user_id = membership.user_id
            WHERE membership.tenant_id = @tenant_id AND membership.status = 'Active'
              AND membership.is_tenant_administrator AND users.is_active AND trim(users.email) <> ''
            ORDER BY lower(trim(users.email))
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var recipients = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) recipients.Add(reader.GetString(0));
        return recipients;
    }

    private sealed record HealthSnapshot(string TenantId, long CleanupFailures, long StaleProcessing,
        long OverdueOpen, long WatchErrors)
    {
        public long Total => CleanupFailures + StaleProcessing + OverdueOpen + WatchErrors;
        public string Fingerprint => $"cleanup:{CleanupFailures}|stale:{StaleProcessing}|overdue:{OverdueOpen}|watch:{WatchErrors}";
    }

    private sealed record AlertState(bool IsActive, string? Fingerprint, long Generation,
        DateTimeOffset? ActivatedAt, DateTimeOffset? LastNotificationAt);
}
