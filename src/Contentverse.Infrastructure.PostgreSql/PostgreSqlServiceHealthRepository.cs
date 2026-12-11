using System.Diagnostics;
using Contentverse.Contracts.Services;
using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlServiceHealthRepository(NpgsqlDataSource dataSource)
    : IServiceHeartbeatWriter, IVendorServiceHealthRepository
{
    public async ValueTask WriteAsync(
        ServiceHeartbeat heartbeat,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO service_instance_heartbeats (
                service_key, instance_id, display_name, category, version,
                environment, machine_name, status, started_at, last_heartbeat_at)
            VALUES (
                @service_key, @instance_id, @display_name, @category, @version,
                @environment, @machine_name, @status, @started_at, @at)
            ON CONFLICT (service_key, instance_id) DO UPDATE
            SET display_name = EXCLUDED.display_name,
                category = EXCLUDED.category,
                version = EXCLUDED.version,
                environment = EXCLUDED.environment,
                machine_name = EXCLUDED.machine_name,
                status = EXCLUDED.status,
                started_at = EXCLUDED.started_at,
                last_heartbeat_at = EXCLUDED.last_heartbeat_at;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("service_key", heartbeat.ServiceKey);
        command.Parameters.AddWithValue("instance_id", heartbeat.InstanceId);
        command.Parameters.AddWithValue("display_name", heartbeat.DisplayName);
        command.Parameters.AddWithValue("category", heartbeat.Category);
        command.Parameters.AddWithValue("version", heartbeat.Version);
        command.Parameters.AddWithValue("environment", heartbeat.Environment);
        command.Parameters.AddWithValue("machine_name", heartbeat.MachineName);
        command.Parameters.AddWithValue("status", heartbeat.Status);
        command.Parameters.AddWithValue("started_at", heartbeat.StartedAt);
        command.Parameters.AddWithValue("at", heartbeat.At);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<(IReadOnlyList<VendorServiceHealth> Services, IReadOnlyList<VendorQueueHealth> Queues, long DatabaseResponseMilliseconds)> GetAsync(
        IReadOnlyList<VendorServiceDefinition> expectedServices,
        DateTimeOffset at,
        TimeSpan heartbeatTolerance,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        const string heartbeatSql = """
            SELECT service_key, instance_id, version, status, started_at, last_heartbeat_at
            FROM service_instance_heartbeats
            WHERE last_heartbeat_at >= @history_since
            ORDER BY service_key, last_heartbeat_at DESC;
            """;
        var heartbeats = new List<HeartbeatRow>();
        await using (var command = dataSource.CreateCommand(heartbeatSql))
        {
            command.Parameters.AddWithValue("history_since", at.AddDays(-7));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                heartbeats.Add(new(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5)));
        }

        const string queueSql = """
            SELECT 'documents', 'Document processing',
                   count(*) FILTER (WHERE status = 'Queued'),
                   count(*) FILTER (WHERE status = 'Processing'),
                   count(*) FILTER (WHERE status IN ('Failed', 'DeadLettered')),
                   min(created_at) FILTER (WHERE status = 'Queued')
            FROM document_processing_jobs
            UNION ALL
            SELECT 'notifications', 'Notifications',
                   count(*) FILTER (WHERE status IN ('Queued', 'RetryScheduled')),
                   count(*) FILTER (WHERE status = 'Processing'),
                   count(*) FILTER (WHERE status = 'DeadLettered'),
                   min(created_at) FILTER (WHERE status IN ('Queued', 'RetryScheduled'))
            FROM email_notification_jobs
            UNION ALL
            SELECT 'workflow', 'Workflow automation',
                   count(*) FILTER (WHERE status IN ('Pending', 'Failed')),
                   count(*) FILTER (WHERE status = 'Processing'),
                   count(*) FILTER (WHERE status = 'Failed'),
                   min(created_at) FILTER (WHERE status IN ('Pending', 'Failed'))
            FROM workflow_task_sla_actions
            UNION ALL
            SELECT 'integrations', 'Integration execution',
                   count(*) FILTER (WHERE status = 'RetryScheduled'),
                   count(*) FILTER (WHERE status = 'Processing'),
                   count(*) FILTER (WHERE status IN ('PartiallySucceeded', 'DeadLettered')),
                   min(created_at) FILTER (WHERE status = 'RetryScheduled')
            FROM integration_executions
            UNION ALL
            SELECT 'capture', 'Capture processing',
                   count(*) FILTER (WHERE status IN ('Open', 'Queued')),
                   count(*) FILTER (WHERE status = 'Processing'),
                   count(*) FILTER (WHERE status IN ('NeedsReview', 'Failed')),
                   min(created_at) FILTER (WHERE status IN ('Open', 'Queued'))
            FROM capture_sessions;
            """;
        var queues = new List<VendorQueueHealth>();
        await using (var command = dataSource.CreateCommand(queueSql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var pending = reader.GetInt64(2);
                var processing = reader.GetInt64(3);
                var failed = reader.GetInt64(4);
                DateTimeOffset? oldest = reader.IsDBNull(5)
                    ? null
                    : reader.GetFieldValue<DateTimeOffset>(5);
                queues.Add(new(
                    reader.GetString(0), reader.GetString(1), QueueStatus(pending, failed, oldest, at),
                    pending, processing, failed, oldest));
            }
        }
        stopwatch.Stop();

        var services = expectedServices.Select(definition =>
        {
            var rows = heartbeats.Where(value => value.ServiceKey == definition.ServiceKey).ToArray();
            var active = rows.Where(value => value.Status == "Healthy" && value.LastHeartbeatAt >= at - heartbeatTolerance).ToArray();
            var latest = rows.FirstOrDefault();
            var status = active.Length > 0
                ? VendorServiceStatus.Healthy
                : latest is null
                    ? VendorServiceStatus.Unknown
                    : latest.Status == "Stopped"
                        ? VendorServiceStatus.Stopped
                        : VendorServiceStatus.Down;
            var detail = status switch
            {
                VendorServiceStatus.Healthy => $"{active.Length} active instance{(active.Length == 1 ? "" : "s")}",
                VendorServiceStatus.Unknown => "No heartbeat has been recorded in the last 7 days.",
                VendorServiceStatus.Stopped => "The most recent instance stopped gracefully.",
                _ => "The most recent heartbeat is stale."
            };
            return new VendorServiceHealth(
                definition.ServiceKey, definition.DisplayName, definition.Category, status,
                active.Length, rows.Length, rows.Select(value => value.Version).Distinct().Order().ToArray(),
                latest?.LastHeartbeatAt,
                active.Length == 0 ? null : active.Min(value => value.StartedAt),
                detail);
        }).ToArray();
        return (services, queues, stopwatch.ElapsedMilliseconds);
    }

    private static VendorServiceStatus QueueStatus(long pending, long failed, DateTimeOffset? oldest, DateTimeOffset at)
    {
        if (failed > 10 || oldest < at.AddHours(-1)) return VendorServiceStatus.Down;
        if (failed > 0 || pending > 100 || oldest < at.AddMinutes(-10)) return VendorServiceStatus.Degraded;
        return VendorServiceStatus.Healthy;
    }

    private sealed record HeartbeatRow(
        string ServiceKey,
        string InstanceId,
        string Version,
        string Status,
        DateTimeOffset StartedAt,
        DateTimeOffset LastHeartbeatAt);
}
