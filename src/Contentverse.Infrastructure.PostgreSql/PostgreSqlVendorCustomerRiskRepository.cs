using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorCustomerRiskRepository(NpgsqlDataSource dataSource)
    : IVendorCustomerRiskRepository
{
    private const string RiskProjection = """
        WITH raw_feature_activity AS (
            SELECT audit.tenant_id, audit.occurred_at,
                   CASE
                       WHEN audit.entity_type = 'Feature' AND audit.entity_id IS NOT NULL THEN audit.entity_id
                       WHEN audit.action = 'viewer.routed' THEN NULLIF(audit.metadata_json ->> 'requiredFeature', '')
                       WHEN audit.action LIKE 'document.%' OR audit.action LIKE 'document_version.%'
                         OR audit.action LIKE 'document_content_%' OR audit.action LIKE 'repository_%'
                         THEN 'repository.documents'
                       ELSE NULL
                   END AS feature_code
            FROM audit_events audit
            WHERE audit.succeeded AND audit.occurred_at >= @previous_since
        ), feature_activity AS (
            SELECT activity.tenant_id, activity.occurred_at, activity.feature_code
            FROM raw_feature_activity activity
            JOIN features feature ON feature.feature_code = activity.feature_code
            WHERE activity.feature_code IS NOT NULL
        ), current_entitlements AS (
            SELECT DISTINCT entitlement.tenant_id, entitlement.feature_code
            FROM tenant_entitlements entitlement
            WHERE entitlement.starts_at <= @at
              AND (entitlement.expires_at IS NULL OR entitlement.expires_at > @at)
        ), feature_metrics AS (
            SELECT entitlement.tenant_id,
                   count(*)::integer AS entitled_features,
                   count(*) FILTER (WHERE usage.activity_30_days > 0)::integer AS active_features,
                   COALESCE(sum(usage.activity_30_days), 0)::bigint AS activity_30_days,
                   COALESCE(sum(usage.activity_previous_30_days), 0)::bigint AS activity_previous_30_days
            FROM current_entitlements entitlement
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE activity.occurred_at >= @active_since)::bigint AS activity_30_days,
                       count(*) FILTER (WHERE activity.occurred_at < @active_since)::bigint AS activity_previous_30_days
                FROM feature_activity activity
                WHERE activity.tenant_id = entitlement.tenant_id
                  AND activity.feature_code = entitlement.feature_code
            ) usage ON true
            GROUP BY entitlement.tenant_id
        ), membership_metrics AS (
            SELECT membership.tenant_id,
                   count(*) FILTER (WHERE membership.status IN ('Active','Suspended') AND membership.content_role IS NOT NULL)::integer AS assigned_seats
            FROM saas_memberships membership GROUP BY membership.tenant_id
        ), activity_metrics AS (
            SELECT audit.tenant_id,
                   count(DISTINCT audit.user_id) FILTER (WHERE audit.occurred_at >= @active_since AND audit.user_id IS NOT NULL)::integer AS active_users,
                   max(audit.occurred_at) AS last_activity_at
            FROM audit_events audit WHERE audit.succeeded GROUP BY audit.tenant_id
        ), operation_metrics AS (
            SELECT issue.tenant_id, count(*)::integer AS issue_count
            FROM (
                SELECT tenant_id FROM document_processing_jobs WHERE status IN ('Failed','DeadLettered')
                UNION ALL SELECT tenant_id FROM workflow_instances WHERE status = 'Failed'
                UNION ALL SELECT tenant_id FROM capture_sessions WHERE status IN ('Failed','NeedsReview')
                UNION ALL SELECT tenant_id FROM integration_executions WHERE status IN ('RetryScheduled','DeadLettered','PartiallySucceeded')
            ) issue GROUP BY issue.tenant_id
        ), incident_metrics AS (
            SELECT COALESCE(affected.value ->> 'TenantId', affected.value ->> 'tenantId') AS tenant_id,
                   count(DISTINCT incident.incident_id)::integer AS incident_count
            FROM vendor_incidents incident
            CROSS JOIN LATERAL jsonb_array_elements(incident.affected_customers_json) affected(value)
            WHERE incident.opened_at >= @incident_since
            GROUP BY 1
        ), customer_metrics AS (
            SELECT tenant.tenant_id, tenant.display_name, subscription.plan_code, plan.display_name AS plan_name,
                   COALESCE(subscription.status, 'Setup') AS subscription_status,
                   COALESCE(subscription.purchased_seats, 0)::integer AS purchased_seats,
                   COALESCE(membership.assigned_seats, 0)::integer AS assigned_seats,
                   COALESCE(activity.active_users, 0)::integer AS active_users,
                   COALESCE(feature.entitled_features, 0)::integer AS entitled_features,
                   COALESCE(feature.active_features, 0)::integer AS active_features,
                   COALESCE(feature.activity_30_days, 0)::bigint AS activity_30_days,
                   COALESCE(feature.activity_previous_30_days, 0)::bigint AS activity_previous_30_days,
                   CASE WHEN COALESCE(feature.entitled_features, 0) = 0 THEN 0
                        ELSE round(100.0 * feature.active_features / feature.entitled_features, 1) END AS adoption_percent,
                   CASE WHEN COALESCE(feature.activity_previous_30_days, 0) = 0
                        THEN CASE WHEN COALESCE(feature.activity_30_days, 0) > 0 THEN 100 ELSE 0 END
                        ELSE round(100.0 * (feature.activity_30_days - feature.activity_previous_30_days) / feature.activity_previous_30_days, 1) END AS activity_trend,
                   COALESCE(operation.issue_count, 0)::integer AS operational_issues,
                   COALESCE(incident.incident_count, 0)::integer AS incident_count,
                   COALESCE(activity.last_activity_at, tenant.updated_at, tenant.created_at) AS last_activity_at,
                   subscription.current_period_ends_at,
                   COALESCE(subscription.cancel_at_period_end, false) AS cancel_at_period_end,
                   tenant.status AS tenant_status
            FROM tenants tenant
            LEFT JOIN saas_subscriptions subscription ON subscription.tenant_id = tenant.tenant_id
            LEFT JOIN product_plans plan ON plan.plan_code = subscription.plan_code
            LEFT JOIN membership_metrics membership ON membership.tenant_id = tenant.tenant_id
            LEFT JOIN activity_metrics activity ON activity.tenant_id = tenant.tenant_id
            LEFT JOIN feature_metrics feature ON feature.tenant_id = tenant.tenant_id
            LEFT JOIN operation_metrics operation ON operation.tenant_id = tenant.tenant_id
            LEFT JOIN incident_metrics incident ON incident.tenant_id = tenant.tenant_id
            WHERE tenant.deployment_mode = 'Saas' AND tenant.status <> 'Deleted'
        ), scored AS (
            SELECT customer_metrics.*,
                   LEAST(100,
                       CASE WHEN tenant_status <> 'Active' THEN 60 ELSE 0 END
                     + CASE WHEN subscription_status IN ('PastDue','Suspended','Cancelled') THEN 50 ELSE 0 END
                     + CASE WHEN cancel_at_period_end THEN 25 ELSE 0 END
                     + CASE WHEN subscription_status = 'Trialing' AND current_period_ends_at <= @trial_soon THEN 20 ELSE 0 END
                     + CASE WHEN last_activity_at < @inactive_30 THEN 35 WHEN last_activity_at < @inactive_14 THEN 20 WHEN last_activity_at < @inactive_7 THEN 10 ELSE 0 END
                     + CASE WHEN entitled_features > 0 AND active_features = 0 THEN 25 WHEN adoption_percent < 25 AND entitled_features > 0 THEN 20 WHEN adoption_percent < 50 AND entitled_features > 0 THEN 10 ELSE 0 END
                     + CASE WHEN activity_previous_30_days > 0 AND activity_trend <= -50 THEN 15 WHEN activity_previous_30_days > 0 AND activity_trend <= -25 THEN 8 ELSE 0 END
                     + CASE WHEN purchased_seats > 0 AND assigned_seats::numeric / purchased_seats >= .95 THEN 15 WHEN purchased_seats > 0 AND assigned_seats::numeric / purchased_seats >= .85 THEN 8 ELSE 0 END
                     + CASE WHEN operational_issues >= 5 THEN 25 WHEN operational_issues > 0 THEN 10 ELSE 0 END
                     + CASE WHEN incident_count >= 3 THEN 15 WHEN incident_count > 0 THEN 5 ELSE 0 END
                   )::integer AS risk_score
            FROM customer_metrics
        ), risks AS (
            SELECT scored.*,
                   CASE WHEN risk_score >= 50 THEN 'Critical' WHEN risk_score >= 25 THEN 'Attention' ELSE 'Healthy' END AS risk_level
            FROM scored
        )
        """;

    public async ValueTask<VendorCustomerRiskPage> SearchAsync(
        string? query, VendorCustomerRiskLevel? level, string? subscriptionStatus, string? planCode,
        VendorCustomerRiskCategory? category, int page, int pageSize, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        await CaptureSnapshotAsync(at, cancellationToken);

        const string filters = """
            WHERE (@query = '' OR display_name ILIKE '%' || @query || '%' OR tenant_id ILIKE '%' || @query || '%')
              AND (@level = '' OR risk_level = @level)
              AND (@subscription = '' OR subscription_status = @subscription)
              AND (@plan = '' OR plan_code = @plan)
              AND (@category = ''
                OR (@category = 'Subscription' AND (tenant_status <> 'Active' OR subscription_status IN ('PastDue','Suspended','Cancelled') OR cancel_at_period_end OR (subscription_status = 'Trialing' AND current_period_ends_at <= @trial_soon)))
                OR (@category = 'Engagement' AND last_activity_at < @inactive_7)
                OR (@category = 'Adoption' AND (entitled_features > 0 AND (adoption_percent < 50 OR (activity_previous_30_days > 0 AND activity_trend <= -25))))
                OR (@category = 'Capacity' AND purchased_seats > 0 AND assigned_seats::numeric / purchased_seats >= .85)
                OR (@category = 'Operations' AND (operational_issues > 0 OR incident_count > 0)))
            """;
        var totalsSql = RiskProjection + "\n" + """
            SELECT count(*)::integer,
                   count(*) FILTER (WHERE risk_level = 'Healthy')::integer,
                   count(*) FILTER (WHERE risk_level = 'Attention')::integer,
                   count(*) FILTER (WHERE risk_level = 'Critical')::integer,
                   count(*) FILTER (WHERE last_activity_at < @inactive_14)::integer,
                   count(*) FILTER (WHERE entitled_features > 0 AND adoption_percent < 50)::integer,
                   count(*) FILTER (WHERE purchased_seats > 0 AND assigned_seats::numeric / purchased_seats >= .85)::integer,
                   count(*) FILTER (WHERE subscription_status = 'Trialing' AND current_period_ends_at <= @trial_soon)::integer,
                   COALESCE(round(avg(risk_score), 1), 0)
            FROM risks;
            """;
        var plansSql = RiskProjection + "\n" + """
            SELECT plan_code, COALESCE(plan_name, plan_code) FROM risks
            WHERE plan_code IS NOT NULL GROUP BY plan_code, plan_name ORDER BY 2;
            """;
        var customersSql = RiskProjection + "\n" + $$"""
            SELECT risks.*, count(*) OVER()::integer FROM risks
            {{filters}}
            ORDER BY risk_score DESC, last_activity_at, display_name
            OFFSET @offset LIMIT @limit;
            """;
        const string trendSql = """
            SELECT snapshot_day, count(*) FILTER (WHERE risk_level = 'Healthy')::integer,
                   count(*) FILTER (WHERE risk_level = 'Attention')::integer,
                   count(*) FILTER (WHERE risk_level = 'Critical')::integer,
                   round(avg(risk_score), 1)
            FROM vendor_customer_risk_snapshots
            WHERE snapshot_day >= @snapshot_since
            GROUP BY snapshot_day ORDER BY snapshot_day;
            """;
        var sql = totalsSql + "\n" + plansSql + "\n" + customersSql + "\n" + trendSql;
        await using var command = dataSource.CreateCommand(sql);
        AddParameters(command, at);
        command.Parameters.AddWithValue("query", query?.Trim() ?? "");
        command.Parameters.AddWithValue("level", level?.ToString() ?? "");
        command.Parameters.AddWithValue("subscription", subscriptionStatus?.Trim() ?? "");
        command.Parameters.AddWithValue("plan", planCode?.Trim() ?? "");
        command.Parameters.AddWithValue("category", category?.ToString() ?? "");
        command.Parameters.AddWithValue("offset", (page - 1) * pageSize);
        command.Parameters.AddWithValue("limit", pageSize);
        command.Parameters.AddWithValue("snapshot_since", DateOnly.FromDateTime(at.UtcDateTime.Date.AddDays(-29)));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var totals = new VendorCustomerRiskTotals(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
            reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7), reader.GetDecimal(8));

        await reader.NextResultAsync(cancellationToken);
        var plans = new List<VendorCustomerRiskPlan>();
        while (await reader.ReadAsync(cancellationToken)) plans.Add(new(reader.GetString(0), reader.GetString(1)));

        await reader.NextResultAsync(cancellationToken);
        var items = new List<VendorCustomerRiskSummary>();
        var total = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            var raw = ReadRaw(reader);
            items.Add(ToSummary(raw, at));
            total = reader.GetInt32(22);
        }

        await reader.NextResultAsync(cancellationToken);
        var trend = new List<VendorCustomerRiskTrendPoint>();
        while (await reader.ReadAsync(cancellationToken))
            trend.Add(new(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetDecimal(4)));
        return new(totals, items, trend, plans, total, page, pageSize, at);
    }

    private async ValueTask CaptureSnapshotAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        var sql = RiskProjection + "\n" + """
            INSERT INTO vendor_customer_risk_snapshots (snapshot_day, tenant_id, risk_score, risk_level, captured_at)
            SELECT @snapshot_day, tenant_id, risk_score, risk_level, @at FROM risks
            ON CONFLICT (snapshot_day, tenant_id) DO UPDATE SET
                risk_score = EXCLUDED.risk_score, risk_level = EXCLUDED.risk_level, captured_at = EXCLUDED.captured_at;
            DELETE FROM vendor_customer_risk_snapshots WHERE snapshot_day < @retention_day;
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddParameters(command, at);
        command.Parameters.AddWithValue("snapshot_day", DateOnly.FromDateTime(at.UtcDateTime.Date));
        command.Parameters.AddWithValue("retention_day", DateOnly.FromDateTime(at.UtcDateTime.Date.AddDays(-90)));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static RawRisk ReadRaw(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetInt32(5), reader.GetInt32(6),
        reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt64(10), reader.GetInt64(11),
        reader.GetDecimal(12), reader.GetDecimal(13), reader.GetInt32(14), reader.GetInt32(15),
        reader.GetFieldValue<DateTimeOffset>(16), reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
        reader.GetBoolean(18), reader.GetString(19), reader.GetInt32(20), Enum.Parse<VendorCustomerRiskLevel>(reader.GetString(21)));

    private static VendorCustomerRiskSummary ToSummary(RawRisk value, DateTimeOffset at)
    {
        var reasons = new List<VendorCustomerRiskReason>();
        void Add(string code, VendorCustomerRiskCategory category, int points, string message) => reasons.Add(new(code, category, points, message));
        if (value.TenantStatus != "Active") Add("tenant-inactive", VendorCustomerRiskCategory.Subscription, 60, $"Organization status is {value.TenantStatus}.");
        if (value.SubscriptionStatus is "PastDue" or "Suspended" or "Cancelled") Add("subscription-condition", VendorCustomerRiskCategory.Subscription, 50, $"Subscription is {Split(value.SubscriptionStatus)}.");
        if (value.CancelAtPeriodEnd) Add("cancellation-scheduled", VendorCustomerRiskCategory.Subscription, 25, "Subscription is scheduled to cancel at period end.");
        if (value.SubscriptionStatus == "Trialing" && value.CurrentPeriodEndsAt <= at.AddDays(7)) Add("trial-expiring", VendorCustomerRiskCategory.Subscription, 20, $"Trial ends {RelativeFuture(value.CurrentPeriodEndsAt, at)}.");
        var inactiveDays = Math.Max(0, (int)(at - value.LastActivityAt).TotalDays);
        if (inactiveDays >= 30) Add("inactive-30", VendorCustomerRiskCategory.Engagement, 35, $"No recorded activity for {inactiveDays} days.");
        else if (inactiveDays >= 14) Add("inactive-14", VendorCustomerRiskCategory.Engagement, 20, $"No recorded activity for {inactiveDays} days.");
        else if (inactiveDays >= 7) Add("inactive-7", VendorCustomerRiskCategory.Engagement, 10, $"No recorded activity for {inactiveDays} days.");
        if (value.EntitledFeatures > 0 && value.ActiveFeatures == 0) Add("features-unused", VendorCustomerRiskCategory.Adoption, 25, $"None of {value.EntitledFeatures} entitled features were used in 30 days.");
        else if (value.EntitledFeatures > 0 && value.AdoptionPercent < 25) Add("adoption-low", VendorCustomerRiskCategory.Adoption, 20, $"Feature adoption is only {value.AdoptionPercent}%.");
        else if (value.EntitledFeatures > 0 && value.AdoptionPercent < 50) Add("adoption-moderate", VendorCustomerRiskCategory.Adoption, 10, $"Feature adoption is {value.AdoptionPercent}%.");
        if (value.PreviousActivity > 0 && value.ActivityTrend <= -50) Add("usage-declining-high", VendorCustomerRiskCategory.Adoption, 15, $"Feature activity declined {Math.Abs(value.ActivityTrend)}%.");
        else if (value.PreviousActivity > 0 && value.ActivityTrend <= -25) Add("usage-declining", VendorCustomerRiskCategory.Adoption, 8, $"Feature activity declined {Math.Abs(value.ActivityTrend)}%.");
        var seatPercent = value.PurchasedSeats == 0 ? 0 : 100m * value.AssignedSeats / value.PurchasedSeats;
        if (seatPercent >= 95) Add("seat-pressure-high", VendorCustomerRiskCategory.Capacity, 15, $"Seat capacity is {Math.Round(seatPercent)}% utilized.");
        else if (seatPercent >= 85) Add("seat-pressure", VendorCustomerRiskCategory.Capacity, 8, $"Seat capacity is {Math.Round(seatPercent)}% utilized.");
        if (value.OperationalIssues >= 5) Add("operations-high", VendorCustomerRiskCategory.Operations, 25, $"{value.OperationalIssues} unresolved processing exceptions require attention.");
        else if (value.OperationalIssues > 0) Add("operations", VendorCustomerRiskCategory.Operations, 10, $"{value.OperationalIssues} unresolved processing exceptions.");
        if (value.IncidentCount >= 3) Add("incidents-repeated", VendorCustomerRiskCategory.Operations, 15, $"Affected by {value.IncidentCount} incidents in 30 days.");
        else if (value.IncidentCount > 0) Add("incidents", VendorCustomerRiskCategory.Operations, 5, $"Affected by {value.IncidentCount} incident in 30 days.");
        return new(value.TenantId, value.DisplayName, value.PlanCode, value.PlanName, value.SubscriptionStatus,
            value.RiskScore, value.RiskLevel, reasons, value.PurchasedSeats, value.AssignedSeats, value.ActiveUsers,
            value.EntitledFeatures, value.ActiveFeatures, value.AdoptionPercent, value.ActivityTrend,
            value.OperationalIssues, value.IncidentCount, value.LastActivityAt, value.CurrentPeriodEndsAt);
    }

    private static void AddParameters(NpgsqlCommand command, DateTimeOffset at)
    {
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("active_since", at.AddDays(-30));
        command.Parameters.AddWithValue("previous_since", at.AddDays(-60));
        command.Parameters.AddWithValue("incident_since", at.AddDays(-30));
        command.Parameters.AddWithValue("trial_soon", at.AddDays(7));
        command.Parameters.AddWithValue("inactive_7", at.AddDays(-7));
        command.Parameters.AddWithValue("inactive_14", at.AddDays(-14));
        command.Parameters.AddWithValue("inactive_30", at.AddDays(-30));
    }

    private static string Split(string value) => value.Replace("PastDue", "past due").ToLowerInvariant();
    private static string RelativeFuture(DateTimeOffset? value, DateTimeOffset at) => value is null ? "soon" : $"in {Math.Max(0, (int)Math.Ceiling((value.Value - at).TotalDays))} days";

    private sealed record RawRisk(string TenantId, string DisplayName, string? PlanCode, string? PlanName,
        string SubscriptionStatus, int PurchasedSeats, int AssignedSeats, int ActiveUsers, int EntitledFeatures,
        int ActiveFeatures, long CurrentActivity, long PreviousActivity, decimal AdoptionPercent, decimal ActivityTrend,
        int OperationalIssues, int IncidentCount, DateTimeOffset LastActivityAt, DateTimeOffset? CurrentPeriodEndsAt,
        bool CancelAtPeriodEnd, string TenantStatus, int RiskScore, VendorCustomerRiskLevel RiskLevel);
}
