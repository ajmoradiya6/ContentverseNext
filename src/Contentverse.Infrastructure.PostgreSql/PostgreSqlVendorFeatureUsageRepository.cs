using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorFeatureUsageRepository(NpgsqlDataSource dataSource)
    : IVendorFeatureUsageRepository
{
    private const string ActivityCte = """
        WITH raw_feature_activity AS (
            SELECT audit.tenant_id, audit.user_id, audit.occurred_at,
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
            JOIN tenants tenant ON tenant.tenant_id = audit.tenant_id AND tenant.deployment_mode = 'Saas'
            WHERE audit.succeeded AND audit.occurred_at >= @previous_since
        ), feature_activity AS (
            SELECT activity.tenant_id, activity.user_id, activity.occurred_at, activity.feature_code
            FROM raw_feature_activity activity
            JOIN features feature ON feature.feature_code = activity.feature_code
            WHERE activity.feature_code IS NOT NULL
        ), current_entitlements AS (
            SELECT DISTINCT entitlement.tenant_id, entitlement.feature_code
            FROM tenant_entitlements entitlement
            JOIN tenants tenant ON tenant.tenant_id = entitlement.tenant_id
             AND tenant.deployment_mode = 'Saas' AND tenant.status <> 'Deleted'
            WHERE entitlement.starts_at <= @at
              AND (entitlement.expires_at IS NULL OR entitlement.expires_at > @at)
        ), customer_activity AS (
            SELECT entitlement.feature_code, entitlement.tenant_id,
                   count(activity.feature_code) FILTER (WHERE activity.occurred_at >= @active_since)::bigint AS activity_30_days,
                   count(activity.feature_code) FILTER (WHERE activity.occurred_at < @active_since)::bigint AS activity_previous_30_days,
                   count(DISTINCT activity.user_id) FILTER (WHERE activity.occurred_at >= @active_since AND activity.user_id IS NOT NULL)::integer AS active_users_30_days,
                   max(activity.occurred_at) AS last_used_at
            FROM current_entitlements entitlement
            LEFT JOIN feature_activity activity
              ON activity.tenant_id = entitlement.tenant_id
             AND activity.feature_code = entitlement.feature_code
            GROUP BY entitlement.feature_code, entitlement.tenant_id
        )
        """;

    private const string FeatureSelect = """
        SELECT feature.feature_code, feature.display_name, feature.description,
               count(customer.tenant_id)::integer AS entitled_customers,
               count(*) FILTER (WHERE customer.activity_30_days > 0)::integer AS active_customers,
               count(*) FILTER (WHERE customer.activity_previous_30_days > 0)::integer AS previous_active_customers,
               COALESCE(sum(customer.activity_30_days), 0)::bigint AS activity_30_days,
               COALESCE(sum(customer.activity_previous_30_days), 0)::bigint AS previous_activity,
               CASE WHEN count(customer.tenant_id) = 0 THEN 0
                    ELSE round(100.0 * count(*) FILTER (WHERE customer.activity_30_days > 0) / count(customer.tenant_id), 1) END AS adoption_percent,
               CASE WHEN COALESCE(sum(customer.activity_previous_30_days), 0) = 0
                    THEN CASE WHEN COALESCE(sum(customer.activity_30_days), 0) > 0 THEN 100 ELSE 0 END
                    ELSE round(100.0 * (sum(customer.activity_30_days) - sum(customer.activity_previous_30_days)) / sum(customer.activity_previous_30_days), 1) END AS trend_percent,
               max(customer.last_used_at) AS last_used_at
        FROM features feature
        LEFT JOIN customer_activity customer ON customer.feature_code = feature.feature_code
        """;

    public async ValueTask<VendorFeatureUsageDashboard> GetDashboardAsync(
        DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var features = new List<VendorFeatureUsageSummary>();
        await using (var command = dataSource.CreateCommand(ActivityCte + "\n" + FeatureSelect + "\n" + """
            GROUP BY feature.feature_code, feature.display_name, feature.description
            ORDER BY adoption_percent DESC, activity_30_days DESC, feature.display_name;
            """))
        {
            AddPeriod(command, at);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) features.Add(ReadFeature(reader));
        }

        var entitledAssignments = features.Sum(value => value.EntitledCustomers);
        var activeAssignments = features.Sum(value => value.ActiveCustomers30Days);
        var activeCustomers = 0;
        await using (var command = dataSource.CreateCommand(ActivityCte + "\n" + """
            SELECT count(DISTINCT tenant_id)::integer
            FROM customer_activity WHERE activity_30_days > 0;
            """))
        {
            AddPeriod(command, at);
            activeCustomers = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        }

        var trend = new List<VendorFeatureUsageTrendPoint>();
        await using (var command = dataSource.CreateCommand(ActivityCte + "\n" + """
            SELECT date_trunc('day', activity.occurred_at)::date,
                   count(*)::bigint,
                   count(DISTINCT activity.tenant_id)::integer
            FROM feature_activity activity
            JOIN current_entitlements entitlement
              ON entitlement.tenant_id = activity.tenant_id AND entitlement.feature_code = activity.feature_code
            WHERE activity.occurred_at >= @active_since
            GROUP BY 1 ORDER BY 1;
            """))
        {
            AddPeriod(command, at);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                trend.Add(new(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetInt64(1), reader.GetInt32(2)));
        }
        var adoption = entitledAssignments == 0 ? 0 : Math.Round(100m * activeAssignments / entitledAssignments, 1);
        return new(new(features.Count, entitledAssignments, activeAssignments,
            Math.Max(0, entitledAssignments - activeAssignments), adoption, activeCustomers), features, trend, at);
    }

    public async ValueTask<VendorFeatureCustomerPage?> GetFeatureAsync(
        string featureCode, string? query, VendorFeatureCustomerUsageStatus? status,
        int page, int pageSize, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        VendorFeatureUsageSummary? feature;
        await using (var command = dataSource.CreateCommand(ActivityCte + "\n" + FeatureSelect + "\n" + """
            WHERE feature.feature_code = @feature_code
            GROUP BY feature.feature_code, feature.display_name, feature.description;
            """))
        {
            AddPeriod(command, at);
            command.Parameters.AddWithValue("feature_code", featureCode);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            feature = await reader.ReadAsync(cancellationToken) ? ReadFeature(reader) : null;
        }
        if (feature is null) return null;

        var customers = new List<VendorFeatureCustomerUsage>();
        var total = 0;
        await using (var command = dataSource.CreateCommand(ActivityCte + "\n" + """
            , feature_customers AS (
                SELECT tenant.tenant_id, tenant.display_name, subscription.plan_code, plan.display_name AS plan_name,
                       COALESCE(subscription.purchased_seats, 0)::integer AS purchased_seats,
                       count(membership.*) FILTER (WHERE membership.status IN ('Active','Suspended') AND membership.content_role IS NOT NULL)::integer AS assigned_seats,
                       customer.activity_30_days, customer.activity_previous_30_days, customer.active_users_30_days,
                       customer.last_used_at,
                       CASE WHEN customer.activity_30_days = 0 THEN 'Unused'
                            WHEN customer.activity_previous_30_days > 0 AND customer.activity_30_days * 2 < customer.activity_previous_30_days THEN 'Declining'
                            ELSE 'Active' END AS usage_status,
                       CASE WHEN customer.activity_previous_30_days = 0
                            THEN CASE WHEN customer.activity_30_days > 0 THEN 100 ELSE 0 END
                            ELSE round(100.0 * (customer.activity_30_days - customer.activity_previous_30_days) / customer.activity_previous_30_days, 1) END AS trend_percent
                FROM customer_activity customer
                JOIN tenants tenant ON tenant.tenant_id = customer.tenant_id
                LEFT JOIN saas_subscriptions subscription ON subscription.tenant_id = tenant.tenant_id
                LEFT JOIN product_plans plan ON plan.plan_code = subscription.plan_code
                LEFT JOIN saas_memberships membership ON membership.tenant_id = tenant.tenant_id
                WHERE customer.feature_code = @feature_code
                GROUP BY tenant.tenant_id, tenant.display_name, subscription.plan_code, plan.display_name,
                         subscription.purchased_seats, customer.activity_30_days, customer.activity_previous_30_days,
                         customer.active_users_30_days, customer.last_used_at
            )
            SELECT feature_customers.*, count(*) OVER()::integer
            FROM feature_customers
            WHERE (@query = '' OR display_name ILIKE '%' || @query || '%' OR tenant_id ILIKE '%' || @query || '%')
              AND (@status = '' OR usage_status = @status)
            ORDER BY CASE usage_status WHEN 'Unused' THEN 0 WHEN 'Declining' THEN 1 ELSE 2 END,
                     activity_30_days DESC, display_name
            OFFSET @offset LIMIT @limit;
            """))
        {
            AddPeriod(command, at);
            command.Parameters.AddWithValue("feature_code", featureCode);
            command.Parameters.AddWithValue("query", query?.Trim() ?? "");
            command.Parameters.AddWithValue("status", status?.ToString() ?? "");
            command.Parameters.AddWithValue("offset", (page - 1) * pageSize);
            command.Parameters.AddWithValue("limit", pageSize);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                customers.Add(new(reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(8), reader.GetInt64(6), reader.GetInt64(7),
                    reader.GetDecimal(11), reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                    Enum.Parse<VendorFeatureCustomerUsageStatus>(reader.GetString(10))));
                total = reader.GetInt32(12);
            }
        }
        return new(feature, customers, total, page, pageSize);
    }

    private static VendorFeatureUsageSummary ReadFeature(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt64(6), reader.GetInt64(7),
        reader.GetDecimal(8), reader.GetDecimal(9), reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10));

    private static void AddPeriod(NpgsqlCommand command, DateTimeOffset at)
    {
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("active_since", at.AddDays(-30));
        command.Parameters.AddWithValue("previous_since", at.AddDays(-60));
    }
}
