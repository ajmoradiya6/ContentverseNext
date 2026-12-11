using Contentverse.Modules.Licensing;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorAdministrationRepository(NpgsqlDataSource dataSource)
    : IVendorAdministrationRepository
{
    private const string CustomerProjection = """
        WITH customer_metrics AS (
            SELECT tenant.tenant_id,
                   tenant.display_name,
                   tenant.status AS tenant_status,
                   subscription.plan_code,
                   plan.display_name AS plan_name,
                   COALESCE(subscription.status, 'Setup') AS subscription_status,
                   COALESCE(subscription.purchased_seats, 0)::integer AS purchased_seats,
                   COALESCE(member_stats.assigned_seats, 0)::integer AS assigned_seats,
                   COALESCE(invitation_stats.pending_seats, 0)::integer AS pending_seats,
                   COALESCE(activity_stats.active_users, 0)::integer AS active_users_30_days,
                   COALESCE(room_stats.room_count, 0)::integer AS room_count,
                   COALESCE(document_stats.document_count, 0)::bigint AS document_count,
                   COALESCE(storage_stats.storage_bytes, 0)::bigint AS storage_bytes,
                   (COALESCE(job_stats.issue_count, 0)
                    + COALESCE(workflow_stats.issue_count, 0)
                    + COALESCE(capture_stats.issue_count, 0)
                    + COALESCE(integration_stats.issue_count, 0))::integer AS operational_issue_count,
                   tenant.created_at,
                   GREATEST(
                       tenant.updated_at,
                       COALESCE(activity_stats.last_activity_at, tenant.updated_at),
                       COALESCE(document_stats.last_activity_at, tenant.updated_at),
                       COALESCE(member_stats.last_activity_at, tenant.updated_at)) AS last_activity_at
            FROM tenants tenant
            LEFT JOIN saas_subscriptions subscription ON subscription.tenant_id = tenant.tenant_id
            LEFT JOIN product_plans plan ON plan.plan_code = subscription.plan_code
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (
                           WHERE membership.content_role IS NOT NULL
                             AND membership.status IN ('Active', 'Suspended'))::integer AS assigned_seats,
                       max(membership.updated_at) AS last_activity_at
                FROM saas_memberships membership
                WHERE membership.tenant_id = tenant.tenant_id
            ) member_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (
                           WHERE invitation.content_role IS NOT NULL
                             AND invitation.status = 'Pending'
                             AND invitation.expires_at > @at)::integer AS pending_seats
                FROM saas_member_invitations invitation
                WHERE invitation.tenant_id = tenant.tenant_id
            ) invitation_stats ON true
            LEFT JOIN LATERAL (
                SELECT (SELECT count(DISTINCT membership.user_id)::integer
                        FROM saas_memberships membership
                        JOIN audit_events member_activity
                          ON member_activity.tenant_id = membership.tenant_id
                         AND member_activity.user_id = membership.user_id::text
                         AND member_activity.succeeded
                         AND member_activity.occurred_at >= @active_since
                        WHERE membership.tenant_id = tenant.tenant_id
                          AND membership.status = 'Active') AS active_users,
                       (SELECT max(audit.occurred_at)
                        FROM audit_events audit
                        WHERE audit.tenant_id = tenant.tenant_id
                          AND audit.succeeded) AS last_activity_at
            ) activity_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE room.status = 'Active')::integer AS room_count
                FROM rooms room
                WHERE room.tenant_id = tenant.tenant_id
            ) room_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE document.status <> 'Deleted')::bigint AS document_count,
                       max(document.updated_at) AS last_activity_at
                FROM documents document
                WHERE document.tenant_id = tenant.tenant_id
            ) document_stats ON true
            LEFT JOIN LATERAL (
                SELECT COALESCE(sum(storage.plaintext_size_bytes)
                       FILTER (WHERE storage.status = 'Available'), 0)::bigint AS storage_bytes
                FROM storage_objects storage
                WHERE storage.tenant_id = tenant.tenant_id
            ) storage_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE job.status IN ('Failed', 'DeadLettered'))::integer AS issue_count
                FROM document_processing_jobs job
                WHERE job.tenant_id = tenant.tenant_id
            ) job_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE workflow.status = 'Failed')::integer AS issue_count
                FROM workflow_instances workflow
                WHERE workflow.tenant_id = tenant.tenant_id
            ) workflow_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE capture.status IN ('Failed', 'NeedsReview'))::integer AS issue_count
                FROM capture_sessions capture
                WHERE capture.tenant_id = tenant.tenant_id
            ) capture_stats ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (
                           WHERE execution.status IN ('RetryScheduled', 'DeadLettered', 'PartiallySucceeded'))::integer AS issue_count
                FROM integration_executions execution
                WHERE execution.tenant_id = tenant.tenant_id
            ) integration_stats ON true
            WHERE tenant.deployment_mode = 'Saas'
        ), customers AS (
            SELECT customer_metrics.*,
                   CASE
                       WHEN tenant_status <> 'Active'
                         OR subscription_status IN ('PastDue', 'Suspended')
                         OR operational_issue_count >= 5 THEN 'Critical'
                       WHEN operational_issue_count > 0
                         OR last_activity_at < @inactive_since
                         OR (purchased_seats > 0 AND assigned_seats::numeric / purchased_seats >= 0.90)
                         THEN 'Attention'
                       ELSE 'Healthy'
                   END AS health
            FROM customer_metrics
        )
        """;

    public async ValueTask<VendorDashboard> GetDashboardAsync(
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var parameters = Parameters(at);
        var totalsSql = CustomerProjection + """
            SELECT count(*)::integer,
                   count(*) FILTER (WHERE subscription_status = 'Active')::integer,
                   count(*) FILTER (WHERE subscription_status = 'Trialing')::integer,
                   count(*) FILTER (WHERE subscription_status = 'PastDue')::integer,
                   count(*) FILTER (WHERE health = 'Critical')::integer,
                   count(*) FILTER (WHERE health = 'Attention')::integer,
                   COALESCE(sum(purchased_seats), 0)::integer,
                   COALESCE(sum(assigned_seats), 0)::integer,
                   COALESCE(sum(active_users_30_days), 0)::integer,
                   COALESCE(sum(document_count), 0)::bigint,
                   COALESCE(sum(storage_bytes), 0)::bigint,
                   COALESCE(sum(operational_issue_count), 0)::integer
            FROM customers;
            """;
        await using var totalsCommand = dataSource.CreateCommand(totalsSql);
        Add(totalsCommand, parameters);
        await using var totalsReader = await totalsCommand.ExecuteReaderAsync(cancellationToken);
        await totalsReader.ReadAsync(cancellationToken);
        var totals = new VendorDashboardTotals(
            totalsReader.GetInt32(0), totalsReader.GetInt32(1), totalsReader.GetInt32(2),
            totalsReader.GetInt32(3), totalsReader.GetInt32(4), totalsReader.GetInt32(5),
            totalsReader.GetInt32(6), totalsReader.GetInt32(7), totalsReader.GetInt32(8),
            totalsReader.GetInt64(9), totalsReader.GetInt64(10), totalsReader.GetInt32(11));
        await totalsReader.CloseAsync();

        var attention = await ReadCustomersAsync(
            CustomerProjection + """
                SELECT * FROM customers
                WHERE health <> 'Healthy'
                ORDER BY CASE health WHEN 'Critical' THEN 0 ELSE 1 END,
                         operational_issue_count DESC, last_activity_at
                LIMIT 8;
                """, parameters, cancellationToken);
        var recent = await ReadCustomersAsync(
            CustomerProjection + """
                SELECT * FROM customers
                ORDER BY last_activity_at DESC, display_name
                LIMIT 8;
                """, parameters, cancellationToken);
        return new VendorDashboard(totals, attention, recent, at);
    }

    public async ValueTask<VendorCustomerPage> SearchCustomersAsync(
        string? query,
        string? subscriptionStatus,
        VendorCustomerHealth? health,
        int page,
        int pageSize,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        const string filter = """
            WHERE (@query = '' OR display_name ILIKE '%' || @query || '%' OR tenant_id ILIKE '%' || @query || '%')
              AND (@status = '' OR subscription_status = @status)
              AND (@health = '' OR health = @health)
            """;
        var sql = CustomerProjection + $"""
            SELECT customers.*, count(*) OVER()::integer AS total_count
            FROM customers
            {filter}
            ORDER BY display_name, tenant_id
            OFFSET @offset LIMIT @limit;
            """;
        await using var command = dataSource.CreateCommand(sql);
        Add(command, Parameters(at));
        command.Parameters.AddWithValue("query", query?.Trim() ?? string.Empty);
        command.Parameters.AddWithValue("status", subscriptionStatus?.Trim() ?? string.Empty);
        command.Parameters.AddWithValue("health", health?.ToString() ?? string.Empty);
        command.Parameters.AddWithValue("offset", (page - 1) * pageSize);
        command.Parameters.AddWithValue("limit", pageSize);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<VendorCustomerSummary>();
        var total = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadCustomer(reader));
            total = reader.GetInt32(17);
        }
        return new VendorCustomerPage(items, total, page, pageSize);
    }

    public async ValueTask<VendorCustomerDetail?> FindCustomerAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var parameters = Parameters(at);
        parameters["tenant_id"] = tenantId;
        var customers = await ReadCustomersAsync(
            CustomerProjection + "SELECT * FROM customers WHERE tenant_id = @tenant_id LIMIT 1;",
            parameters,
            cancellationToken);
        var customer = customers.SingleOrDefault();
        if (customer is null) return null;

        const string featureSql = """
            WITH feature_activity AS (
                SELECT audit.occurred_at,
                       CASE
                           WHEN audit.entity_type = 'Feature' AND audit.entity_id IS NOT NULL THEN audit.entity_id
                           WHEN audit.action = 'viewer.routed' THEN NULLIF(audit.metadata_json ->> 'requiredFeature', '')
                           WHEN audit.action LIKE 'document.%'
                             OR audit.action LIKE 'document_version.%'
                             OR audit.action LIKE 'document_content_%'
                             OR audit.action LIKE 'repository_%' THEN 'repository.documents'
                           ELSE NULL
                       END AS feature_code
                FROM audit_events audit
                WHERE audit.tenant_id = @tenant_id AND audit.succeeded AND audit.occurred_at >= @previous_since
            )
            SELECT feature.feature_code, feature.display_name,
                   entitlement.feature_code IS NOT NULL AS entitled,
                   count(activity.feature_code) FILTER (WHERE activity.occurred_at >= @active_since)::bigint,
                   count(activity.feature_code) FILTER (WHERE activity.occurred_at < @active_since)::bigint,
                   CASE WHEN count(activity.feature_code) FILTER (WHERE activity.occurred_at < @active_since) = 0
                        THEN CASE WHEN count(activity.feature_code) FILTER (WHERE activity.occurred_at >= @active_since) > 0 THEN 100 ELSE 0 END
                        ELSE round(100.0 *
                            (count(activity.feature_code) FILTER (WHERE activity.occurred_at >= @active_since)
                             - count(activity.feature_code) FILTER (WHERE activity.occurred_at < @active_since))
                            / count(activity.feature_code) FILTER (WHERE activity.occurred_at < @active_since), 1) END,
                   max(activity.occurred_at)
            FROM features feature
            LEFT JOIN tenant_entitlements entitlement
              ON entitlement.tenant_id = @tenant_id
             AND entitlement.feature_code = feature.feature_code
             AND entitlement.starts_at <= @at
             AND (entitlement.expires_at IS NULL OR entitlement.expires_at > @at)
            LEFT JOIN feature_activity activity ON activity.feature_code = feature.feature_code
            WHERE entitlement.feature_code IS NOT NULL
            GROUP BY feature.feature_code, feature.display_name, entitlement.feature_code
            ORDER BY feature.display_name;
            """;
        await using var featureCommand = dataSource.CreateCommand(featureSql);
        featureCommand.Parameters.AddWithValue("tenant_id", tenantId);
        featureCommand.Parameters.AddWithValue("at", at);
        featureCommand.Parameters.AddWithValue("active_since", at.AddDays(-30));
        featureCommand.Parameters.AddWithValue("previous_since", at.AddDays(-60));
        await using var featureReader = await featureCommand.ExecuteReaderAsync(cancellationToken);
        var features = new List<VendorFeatureSummary>();
        while (await featureReader.ReadAsync(cancellationToken))
        {
            features.Add(new(
                featureReader.GetString(0), featureReader.GetString(1), featureReader.GetBoolean(2),
                featureReader.GetInt64(3), featureReader.GetInt64(4), featureReader.GetDecimal(5),
                featureReader.IsDBNull(6) ? null : featureReader.GetFieldValue<DateTimeOffset>(6)));
        }
        await featureReader.CloseAsync();

        var operations = await ReadOperationalBreakdownAsync(tenantId, cancellationToken);
        const string billingSql = """
            SELECT current_period_starts_at, current_period_ends_at,
                   external_customer_id, external_subscription_id, cancel_at_period_end
            FROM saas_subscriptions WHERE tenant_id = @tenant_id;
            """;
        await using var billingCommand = dataSource.CreateCommand(billingSql);
        billingCommand.Parameters.AddWithValue("tenant_id", tenantId);
        await using var billingReader = await billingCommand.ExecuteReaderAsync(cancellationToken);
        DateTimeOffset? periodStart = null;
        DateTimeOffset? periodEnd = null;
        string? customerId = null;
        string? subscriptionId = null;
        var cancelAtPeriodEnd = false;
        if (await billingReader.ReadAsync(cancellationToken))
        {
            periodStart = billingReader.GetFieldValue<DateTimeOffset>(0);
            periodEnd = billingReader.IsDBNull(1) ? null : billingReader.GetFieldValue<DateTimeOffset>(1);
            customerId = billingReader.IsDBNull(2) ? null : billingReader.GetString(2);
            subscriptionId = billingReader.IsDBNull(3) ? null : billingReader.GetString(3);
            cancelAtPeriodEnd = billingReader.GetBoolean(4);
        }
        var activeFeatures = features.Count(value => value.ActivityCount30Days > 0);
        var activity = features.Sum(value => value.ActivityCount30Days);
        var previousActivity = features.Sum(value => value.ActivityCountPrevious30Days);
        var adoption = new VendorCustomerAdoptionSummary(features.Count, activeFeatures,
            features.Count - activeFeatures, features.Count == 0 ? 0 : Math.Round(100m * activeFeatures / features.Count, 1),
            activity, previousActivity, Trend(activity, previousActivity));
        return new(customer, features, adoption, operations, periodStart, periodEnd, customerId, subscriptionId, cancelAtPeriodEnd);
    }

    public async ValueTask<VendorPlatformHealth> GetPlatformHealthAsync(
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var dashboard = await GetDashboardAsync(at, cancellationToken);
        var affected = dashboard.RequiringAttention.Take(20).ToArray();
        var operations = await ReadOperationalBreakdownAsync(null, cancellationToken);
        return new(
            dashboard.Totals.TotalCustomers
                - dashboard.Totals.CustomersRequiringAttention
                - dashboard.Totals.CriticalCustomers,
            dashboard.Totals.CustomersRequiringAttention,
            dashboard.Totals.CriticalCustomers,
            operations.FailedDocumentJobs,
            operations.FailedWorkflows,
            operations.CaptureExceptions,
            operations.IntegrationExceptions,
            operations.OldestOutstandingAt,
            affected,
            at);
    }

    public async ValueTask RecordAccessAsync(
        string vendorSubject,
        string vendorDisplayName,
        string action,
        string? tenantId,
        string? correlationId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO vendor_administration_audit (
                vendor_audit_id, vendor_subject, vendor_display_name, action,
                tenant_id, correlation_id, occurred_at)
            VALUES (@id, @subject, @name, @action, @tenant_id, @correlation_id, @at);
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("subject", vendorSubject);
        command.Parameters.AddWithValue("name", vendorDisplayName);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Text) { Value = (object?)tenantId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Text) { Value = (object?)correlationId ?? DBNull.Value });
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<VendorOperationalBreakdown> ReadOperationalBreakdownAsync(
        string? tenantId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
              (SELECT count(*)::integer FROM document_processing_jobs
               WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id) AND status IN ('Failed', 'DeadLettered')),
              (SELECT count(*)::integer FROM workflow_instances
               WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id) AND status = 'Failed'),
              (SELECT count(*)::integer FROM capture_sessions
               WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id) AND status IN ('Failed', 'NeedsReview')),
              (SELECT count(*)::integer FROM integration_executions
               WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id)
                 AND status IN ('RetryScheduled', 'DeadLettered', 'PartiallySucceeded')),
              (SELECT min(value) FROM (VALUES
                 ((SELECT min(created_at) FROM document_processing_jobs
                   WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id) AND status IN ('Failed', 'DeadLettered'))),
                 ((SELECT min(updated_at) FROM workflow_instances
                   WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id) AND status = 'Failed')),
                 ((SELECT min(updated_at) FROM capture_sessions
                   WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id) AND status IN ('Failed', 'NeedsReview'))),
                 ((SELECT min(started_at) FROM integration_executions
                   WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id)
                     AND status IN ('RetryScheduled', 'DeadLettered', 'PartiallySucceeded')))
               ) dates(value));
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Text) { Value = (object?)tenantId ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));
    }

    private async ValueTask<IReadOnlyList<VendorCustomerSummary>> ReadCustomersAsync(
        string sql,
        IReadOnlyDictionary<string, object> parameters,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(sql);
        Add(command, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<VendorCustomerSummary>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadCustomer(reader));
        return values;
    }

    private static VendorCustomerSummary ReadCustomer(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetString(5), reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8),
        reader.GetInt32(9), reader.GetInt32(10), reader.GetInt64(11), reader.GetInt64(12),
        reader.GetInt32(13), Enum.Parse<VendorCustomerHealth>(reader.GetString(16), true),
        reader.GetFieldValue<DateTimeOffset>(14), reader.GetFieldValue<DateTimeOffset>(15));

    private static Dictionary<string, object> Parameters(DateTimeOffset at) => new()
    {
        ["at"] = at,
        ["active_since"] = at.AddDays(-30),
        ["inactive_since"] = at.AddDays(-30)
    };

    private static decimal Trend(long current, long previous) => previous == 0
        ? current > 0 ? 100 : 0
        : Math.Round(100m * (current - previous) / previous, 1);

    private static void Add(NpgsqlCommand command, IReadOnlyDictionary<string, object> parameters)
    {
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Key, parameter.Value);
    }
}
