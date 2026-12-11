using System.Text.Json;
using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorIncidentRepository(NpgsqlDataSource dataSource) : IVendorIncidentRepository
{
    public async ValueTask<IReadOnlyList<VendorIncidentNotification>> EvaluateAsync(
        VendorServiceHealthSnapshot snapshot,
        DateTimeOffset at,
        TimeSpan recoveryWindow,
        CancellationToken cancellationToken = default)
    {
        var notifications = new List<VendorIncidentNotification>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_try_advisory_xact_lock(hashtext('contentverse:vendor-incident-monitor'));", connection, transaction))
        {
            if (!Convert.ToBoolean(await command.ExecuteScalarAsync(cancellationToken)))
            {
                await transaction.RollbackAsync(cancellationToken);
                return notifications;
            }
        }

        var signals = Signals(snapshot).ToArray();
        var maintenance = await ReadActiveMaintenanceAsync(connection, transaction, at, cancellationToken);
        foreach (var signal in signals)
        {
            await InsertObservationAsync(connection, transaction, signal, at, cancellationToken);
            var current = await FindOpenAsync(connection, transaction, signal, cancellationToken);
            if (signal.Status == VendorServiceStatus.Healthy)
            {
                if (current is null) continue;
                if (current.HealthySince is null)
                {
                    await MarkRecoveryObservedAsync(connection, transaction, current, at, cancellationToken);
                    continue;
                }
                if (current.HealthySince > at - recoveryWindow) continue;
                var resolvedGeneration = current.Generation + 1;
                await ResolveAsync(connection, transaction, current, resolvedGeneration, at, cancellationToken);
                notifications.Add(new(current.IncidentId, VendorIncidentNotificationKind.Resolved, resolvedGeneration,
                    current.Severity, $"Resolved: {current.Title}",
                    $"{current.DisplayName} remained healthy for {Math.Max(1, (int)recoveryWindow.TotalSeconds)} seconds and was resolved automatically.", at));
                continue;
            }

            if (maintenance.Any(window => window.Matches(signal))) continue;
            var severity = Severity(signal);
            if (current is null)
            {
                var affected = await ReadAffectedCustomersAsync(connection, transaction, signal, cancellationToken);
                var incidentId = Guid.NewGuid();
                var title = Title(signal, severity);
                await OpenAsync(connection, transaction, incidentId, signal, severity, title, affected, at, cancellationToken);
                notifications.Add(new(incidentId, VendorIncidentNotificationKind.Opened, 1, severity, title, signal.Detail, at));
                continue;
            }

            var generationChanged = current.Severity != severity;
            var generation = generationChanged ? current.Generation + 1 : current.Generation;
            await UpdateOpenAsync(connection, transaction, current, signal, severity, generation, generationChanged, at, cancellationToken);
            if (generationChanged)
                notifications.Add(new(current.IncidentId, VendorIncidentNotificationKind.SeverityChanged, generation,
                    severity, Title(signal, severity), signal.Detail, at));
        }

        await using (var cleanup = new NpgsqlCommand(
            "DELETE FROM vendor_health_observations WHERE observed_at < @cutoff;", connection, transaction))
        {
            cleanup.Parameters.AddWithValue("cutoff", at.AddDays(-90));
            await cleanup.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return notifications;
    }

    public async ValueTask<VendorIncidentPage> SearchAsync(
        string? query, VendorIncidentStatus? status, VendorIncidentSeverity? severity,
        int page, int pageSize, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var filter = "WHERE (@query = '' OR title ILIKE '%' || @query || '%' OR display_name ILIKE '%' || @query || '%' OR source_key ILIKE '%' || @query || '%') AND (@status = '' OR status = @status) AND (@severity = '' OR severity = @severity)";
        var total = 0;
        var items = new List<VendorIncidentSummary>();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand($"SELECT count(*) FROM vendor_incidents {filter};", connection))
        {
            AddFilters(command, query, status, severity);
            total = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        }
        await using (var command = new NpgsqlCommand($$"""
            SELECT incident_id, source_type, source_key, display_name, title, detail, severity, status,
                   affected_customer_count, opened_at, last_observed_at, resolved_at
            FROM vendor_incidents {{filter}}
            ORDER BY CASE status WHEN 'Open' THEN 0 ELSE 1 END,
                     CASE severity WHEN 'Critical' THEN 0 WHEN 'High' THEN 1 WHEN 'Warning' THEN 2 ELSE 3 END,
                     opened_at DESC
            LIMIT @take OFFSET @skip;
            """, connection))
        {
            AddFilters(command, query, status, severity);
            command.Parameters.AddWithValue("take", pageSize);
            command.Parameters.AddWithValue("skip", (page - 1) * pageSize);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) items.Add(ReadSummary(reader));
        }

        var counts = new int[4];
        await using (var command = new NpgsqlCommand("""
            SELECT count(*) FILTER (WHERE status = 'Open'),
                   count(*) FILTER (WHERE status = 'Open' AND severity = 'Critical'),
                   count(*) FILTER (WHERE status = 'Open' AND severity = 'High'),
                   count(*) FILTER (WHERE status = 'Resolved' AND resolved_at >= @since)
            FROM vendor_incidents;
            """, connection))
        {
            command.Parameters.AddWithValue("since", at.AddDays(-30));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            for (var i = 0; i < counts.Length; i++) counts[i] = Convert.ToInt32(reader.GetInt64(i));
        }
        var uptime = await ReadUptimeAsync(connection, at, cancellationToken);
        return new(items, page, pageSize, total, counts[0], counts[1], counts[2], counts[3], uptime);
    }

    public async ValueTask<VendorIncidentDetail?> FindAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        VendorIncidentSummary? incident;
        IReadOnlyList<VendorAffectedCustomer> customers;
        await using (var command = new NpgsqlCommand("""
            SELECT incident_id, source_type, source_key, display_name, title, detail, severity, status,
                   affected_customer_count, opened_at, last_observed_at, resolved_at, affected_customers_json::text
            FROM vendor_incidents WHERE incident_id = @id;
            """, connection))
        {
            command.Parameters.AddWithValue("id", incidentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            incident = ReadSummary(reader);
            customers = JsonSerializer.Deserialize<VendorAffectedCustomer[]>(reader.GetString(12)) ?? [];
        }
        var events = new List<VendorIncidentEvent>();
        await using (var command = new NpgsqlCommand("""
            SELECT event_id, kind, severity, detail, occurred_at
            FROM vendor_incident_events WHERE incident_id = @id ORDER BY occurred_at;
            """, connection))
        {
            command.Parameters.AddWithValue("id", incidentId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                events.Add(new(reader.GetGuid(0), Enum.Parse<VendorIncidentEventKind>(reader.GetString(1)),
                    Enum.Parse<VendorIncidentSeverity>(reader.GetString(2)), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }
        return new(incident, customers, events);
    }

    public async ValueTask<IReadOnlyList<VendorMaintenanceWindow>> ListMaintenanceAsync(
        DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var values = new List<VendorMaintenanceWindow>();
        await using var command = dataSource.CreateCommand("""
            SELECT maintenance_window_id, name, reason, source_type, source_key, starts_at, ends_at,
                   created_by, created_at, cancelled_at, cancelled_by
            FROM vendor_maintenance_windows WHERE ends_at >= @since
            ORDER BY starts_at;
            """);
        command.Parameters.AddWithValue("since", at.AddDays(-7));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadMaintenance(reader));
        return values;
    }

    public async ValueTask<VendorMaintenanceWindow> CreateMaintenanceAsync(
        CreateVendorMaintenanceWindow request, string createdBy, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 240) throw new ArgumentException("Maintenance name is required and cannot exceed 240 characters.");
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000) throw new ArgumentException("Maintenance reason is required and cannot exceed 1,000 characters.");
        if (request.EndsAt <= request.StartsAt || request.EndsAt - request.StartsAt > TimeSpan.FromDays(14)) throw new ArgumentException("Maintenance must end after it starts and cannot exceed 14 days.");
        if (request.EndsAt <= at) throw new ArgumentException("Maintenance must end in the future.");
        var value = new VendorMaintenanceWindow(Guid.NewGuid(), request.Name.Trim(), request.Reason.Trim(), request.SourceType,
            string.IsNullOrWhiteSpace(request.SourceKey) ? null : request.SourceKey.Trim(), request.StartsAt, request.EndsAt,
            createdBy, at, null, null);
        await using var command = dataSource.CreateCommand("""
            INSERT INTO vendor_maintenance_windows (maintenance_window_id, name, reason, source_type, source_key,
                starts_at, ends_at, created_by, created_at)
            VALUES (@id, @name, @reason, @source_type, @source_key, @starts_at, @ends_at, @created_by, @created_at);
            """);
        AddMaintenanceParameters(command, value);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return value;
    }

    public async ValueTask<bool> CancelMaintenanceAsync(
        Guid maintenanceWindowId, string cancelledBy, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE vendor_maintenance_windows SET cancelled_at = @at, cancelled_by = @by
            WHERE maintenance_window_id = @id AND cancelled_at IS NULL AND ends_at > @at;
            """);
        command.Parameters.AddWithValue("id", maintenanceWindowId);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("by", cancelledBy);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static IEnumerable<HealthSignal> Signals(VendorServiceHealthSnapshot snapshot)
    {
        foreach (var value in snapshot.Services) yield return new(VendorIncidentSourceType.Service, value.ServiceKey, value.DisplayName, value.Status, value.Detail);
        foreach (var value in snapshot.Dependencies) yield return new(VendorIncidentSourceType.Dependency, value.DependencyKey, value.DisplayName, value.Status, value.Detail);
        foreach (var value in snapshot.Queues)
            yield return new(VendorIncidentSourceType.Queue, value.QueueKey, value.DisplayName, value.Status,
                $"Pending: {value.PendingCount}; processing: {value.ProcessingCount}; failed: {value.FailedCount}." +
                (value.OldestPendingAt is null ? "" : $" Oldest pending: {value.OldestPendingAt:u}."));
    }

    private static VendorIncidentSeverity Severity(HealthSignal signal) => (signal.SourceType, signal.Status) switch
    {
        (VendorIncidentSourceType.Dependency, VendorServiceStatus.Down) => VendorIncidentSeverity.Critical,
        (VendorIncidentSourceType.Service, VendorServiceStatus.Down) => VendorIncidentSeverity.Critical,
        (_, VendorServiceStatus.Down) => VendorIncidentSeverity.High,
        (_, VendorServiceStatus.Unknown or VendorServiceStatus.Stopped) => VendorIncidentSeverity.High,
        (VendorIncidentSourceType.Dependency, VendorServiceStatus.Degraded) => VendorIncidentSeverity.High,
        _ => VendorIncidentSeverity.Warning
    };

    private static string Title(HealthSignal signal, VendorIncidentSeverity severity) =>
        $"{severity}: {signal.DisplayName} is {signal.Status.ToString().ToLowerInvariant()}";

    private static async ValueTask InsertObservationAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        HealthSignal signal, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO vendor_health_observations (source_type, source_key, display_name, status, detail, observed_at)
            VALUES (@type, @key, @name, @status, @detail, @at);
            """, connection, transaction);
        AddSignalParameters(command, signal);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<OpenIncident?> FindOpenAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        HealthSignal signal, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT incident_id, title, display_name, severity, healthy_since, notification_generation
            FROM vendor_incidents WHERE fingerprint = @fingerprint AND status = 'Open' FOR UPDATE;
            """, connection, transaction);
        command.Parameters.AddWithValue("fingerprint", signal.Fingerprint);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                Enum.Parse<VendorIncidentSeverity>(reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4), reader.GetInt32(5))
            : null;
    }

    private static async ValueTask OpenAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id,
        HealthSignal signal, VendorIncidentSeverity severity, string title, AffectedResult affected,
        DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO vendor_incidents (incident_id, fingerprint, source_type, source_key, display_name, title,
                detail, severity, status, affected_customer_count, affected_customers_json, opened_at, last_observed_at)
            VALUES (@id, @fingerprint, @type, @key, @name, @title, @detail, @severity, 'Open', @affected_count,
                CAST(@affected_json AS jsonb), @at, @at);
            INSERT INTO vendor_incident_events (event_id, incident_id, kind, severity, detail, occurred_at)
            VALUES (@event_id, @id, 'Opened', @severity, @detail, @at);
            """, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("event_id", Guid.NewGuid());
        AddSignalParameters(command, signal);
        command.Parameters.AddWithValue("fingerprint", signal.Fingerprint);
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("severity", severity.ToString());
        command.Parameters.AddWithValue("affected_count", affected.Total);
        command.Parameters.AddWithValue("affected_json", JsonSerializer.Serialize(affected.Customers));
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask UpdateOpenAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        OpenIncident current, HealthSignal signal, VendorIncidentSeverity severity, int generation,
        bool severityChanged, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var sql = severityChanged ? """
            UPDATE vendor_incidents SET title = @title, detail = @detail, severity = @severity,
                last_observed_at = @at, healthy_since = NULL, notification_generation = @generation WHERE incident_id = @id;
            INSERT INTO vendor_incident_events (event_id, incident_id, kind, severity, detail, occurred_at)
            VALUES (@event_id, @id, 'SeverityChanged', @severity, @detail, @at);
            """ : """
            UPDATE vendor_incidents SET detail = @detail, last_observed_at = @at, healthy_since = NULL WHERE incident_id = @id;
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", current.IncidentId);
        command.Parameters.AddWithValue("detail", signal.Detail);
        command.Parameters.AddWithValue("at", at);
        if (severityChanged)
        {
            command.Parameters.AddWithValue("event_id", Guid.NewGuid());
            command.Parameters.AddWithValue("title", Title(signal, severity));
            command.Parameters.AddWithValue("severity", severity.ToString());
            command.Parameters.AddWithValue("generation", generation);
        }
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask MarkRecoveryObservedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        OpenIncident current, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE vendor_incidents SET healthy_since = @at, last_observed_at = @at WHERE incident_id = @id;
            INSERT INTO vendor_incident_events (event_id, incident_id, kind, severity, detail, occurred_at)
            VALUES (@event_id, @id, 'RecoveryObserved', @severity, 'A healthy signal was observed; automatic recovery validation started.', @at);
            """, connection, transaction);
        command.Parameters.AddWithValue("id", current.IncidentId);
        command.Parameters.AddWithValue("event_id", Guid.NewGuid());
        command.Parameters.AddWithValue("severity", current.Severity.ToString());
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ResolveAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        OpenIncident current, int generation, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE vendor_incidents SET status = 'Resolved', resolved_at = @at, last_observed_at = @at,
                notification_generation = @generation WHERE incident_id = @id;
            INSERT INTO vendor_incident_events (event_id, incident_id, kind, severity, detail, occurred_at)
            VALUES (@event_id, @id, 'AutoResolved', @severity, 'Health remained stable through the automatic recovery window.', @at);
            """, connection, transaction);
        command.Parameters.AddWithValue("id", current.IncidentId);
        command.Parameters.AddWithValue("event_id", Guid.NewGuid());
        command.Parameters.AddWithValue("severity", current.Severity.ToString());
        command.Parameters.AddWithValue("generation", generation);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<AffectedResult> ReadAffectedCustomersAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, HealthSignal signal, CancellationToken cancellationToken)
    {
        var predicate = signal.SourceType != VendorIncidentSourceType.Queue
            ? "JOIN saas_subscriptions s ON s.tenant_id = t.tenant_id WHERE t.status = 'Active' AND s.status IN ('Trialing','Active','PastDue')"
            : signal.SourceKey switch
            {
                "documents" => "JOIN document_processing_jobs q ON q.tenant_id = t.tenant_id WHERE q.status IN ('Queued','Processing','Failed','DeadLettered')",
                "notifications" => "JOIN email_notification_jobs q ON q.tenant_id = t.tenant_id WHERE q.status IN ('Queued','RetryScheduled','Processing','DeadLettered')",
                "workflow" => "JOIN workflow_task_sla_actions q ON q.tenant_id = t.tenant_id WHERE q.status IN ('Pending','Processing','Failed')",
                "integrations" => "JOIN integration_executions q ON q.tenant_id = t.tenant_id WHERE q.status IN ('RetryScheduled','Processing','PartiallySucceeded','DeadLettered')",
                "capture" => "JOIN capture_sessions q ON q.tenant_id = t.tenant_id WHERE q.status IN ('Open','Queued','Processing','NeedsReview','Failed')",
                _ => "WHERE false"
            };
        var values = new List<VendorAffectedCustomer>();
        var total = 0;
        await using var command = new NpgsqlCommand($$"""
            SELECT tenant_id, display_name, count(*) OVER()
            FROM (SELECT DISTINCT t.tenant_id, t.display_name FROM tenants t {{predicate}}) affected
            ORDER BY display_name LIMIT 25;
            """, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new(reader.GetString(0), reader.GetString(1)));
            total = Convert.ToInt32(reader.GetInt64(2));
        }
        return new(total, values);
    }

    private static async ValueTask<IReadOnlyList<MaintenanceMatch>> ReadActiveMaintenanceAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var values = new List<MaintenanceMatch>();
        await using var command = new NpgsqlCommand("""
            SELECT source_type, source_key FROM vendor_maintenance_windows
            WHERE cancelled_at IS NULL AND starts_at <= @at AND ends_at > @at;
            """, connection, transaction);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.IsDBNull(0) ? null : Enum.Parse<VendorIncidentSourceType>(reader.GetString(0)),
                reader.IsDBNull(1) ? null : reader.GetString(1)));
        return values;
    }

    private static async ValueTask<IReadOnlyList<VendorUptimePoint>> ReadUptimeAsync(
        NpgsqlConnection connection, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var values = new List<VendorUptimePoint>();
        await using var command = new NpgsqlCommand("""
            WITH samples AS (
                SELECT date_trunc('day', observed_at)::date AS day,
                       count(*) FILTER (WHERE status = 'Healthy') AS healthy,
                       count(*) AS total
                FROM vendor_health_observations WHERE observed_at >= @since GROUP BY 1
            ), incidents AS (
                SELECT date_trunc('day', opened_at)::date AS day, count(*) AS count
                FROM vendor_incidents WHERE opened_at >= @since GROUP BY 1
            )
            SELECT s.day, CASE WHEN s.total = 0 THEN 100 ELSE round(100.0 * s.healthy / s.total, 2) END,
                   s.healthy, s.total, COALESCE(i.count, 0)
            FROM samples s LEFT JOIN incidents i ON i.day = s.day ORDER BY s.day;
            """, connection);
        command.Parameters.AddWithValue("since", at.AddDays(-30));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetDecimal(1),
                Convert.ToInt32(reader.GetInt64(2)), Convert.ToInt32(reader.GetInt64(3)), Convert.ToInt32(reader.GetInt64(4))));
        return values;
    }

    private static VendorIncidentSummary ReadSummary(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), Enum.Parse<VendorIncidentSourceType>(reader.GetString(1)), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), Enum.Parse<VendorIncidentSeverity>(reader.GetString(6)),
        Enum.Parse<VendorIncidentStatus>(reader.GetString(7)), reader.GetInt32(8),
        reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10),
        reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11));

    private static VendorMaintenanceWindow ReadMaintenance(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
        reader.IsDBNull(3) ? null : Enum.Parse<VendorIncidentSourceType>(reader.GetString(3)),
        reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5),
        reader.GetFieldValue<DateTimeOffset>(6), reader.GetString(7), reader.GetFieldValue<DateTimeOffset>(8),
        reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetString(10));

    private static void AddFilters(NpgsqlCommand command, string? query, VendorIncidentStatus? status, VendorIncidentSeverity? severity)
    {
        command.Parameters.AddWithValue("query", query?.Trim() ?? "");
        command.Parameters.AddWithValue("status", status?.ToString() ?? "");
        command.Parameters.AddWithValue("severity", severity?.ToString() ?? "");
    }

    private static void AddSignalParameters(NpgsqlCommand command, HealthSignal signal)
    {
        command.Parameters.AddWithValue("type", signal.SourceType.ToString());
        command.Parameters.AddWithValue("key", signal.SourceKey);
        command.Parameters.AddWithValue("name", signal.DisplayName);
        command.Parameters.AddWithValue("status", signal.Status.ToString());
        command.Parameters.AddWithValue("detail", signal.Detail);
    }

    private static void AddMaintenanceParameters(NpgsqlCommand command, VendorMaintenanceWindow value)
    {
        command.Parameters.AddWithValue("id", value.MaintenanceWindowId);
        command.Parameters.AddWithValue("name", value.Name);
        command.Parameters.AddWithValue("reason", value.Reason);
        command.Parameters.AddWithValue("source_type", (object?)value.SourceType?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("source_key", (object?)value.SourceKey ?? DBNull.Value);
        command.Parameters.AddWithValue("starts_at", value.StartsAt);
        command.Parameters.AddWithValue("ends_at", value.EndsAt);
        command.Parameters.AddWithValue("created_by", value.CreatedBy);
        command.Parameters.AddWithValue("created_at", value.CreatedAt);
    }

    private sealed record HealthSignal(VendorIncidentSourceType SourceType, string SourceKey, string DisplayName,
        VendorServiceStatus Status, string Detail)
    {
        public string Fingerprint => $"{SourceType}:{SourceKey}";
    }
    private sealed record OpenIncident(Guid IncidentId, string Title, string DisplayName,
        VendorIncidentSeverity Severity, DateTimeOffset? HealthySince, int Generation);
    private sealed record AffectedResult(int Total, IReadOnlyList<VendorAffectedCustomer> Customers);
    private sealed record MaintenanceMatch(VendorIncidentSourceType? SourceType, string? SourceKey)
    {
        public bool Matches(HealthSignal signal) =>
            SourceType is null || (SourceType == signal.SourceType && (SourceKey is null || SourceKey == signal.SourceKey));
    }
}
