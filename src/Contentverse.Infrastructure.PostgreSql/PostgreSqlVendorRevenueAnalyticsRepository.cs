using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorRevenueAnalyticsRepository(NpgsqlDataSource dataSource)
    : IVendorRevenueAnalyticsRepository
{
    private const string Projection = """
        WITH revenue_customers AS (
            SELECT tenant.tenant_id, tenant.display_name, subscription.plan_code,
                   COALESCE(plan.display_name, subscription.plan_code) AS plan_name,
                   subscription.status AS subscription_status,
                   subscription.purchased_seats,
                   COALESCE(members.assigned_seats, 0)::integer AS assigned_seats,
                   upper(price.currency) AS currency, price.unit_amount_minor, price.billing_interval,
                   CASE WHEN price.unit_amount_minor IS NULL THEN NULL
                        WHEN price.billing_interval = 'year' THEN round(price.unit_amount_minor::numeric * subscription.purchased_seats / 12)::bigint
                        ELSE (price.unit_amount_minor * subscription.purchased_seats)::bigint END AS projected_mrr_minor,
                   subscription.current_period_starts_at, subscription.current_period_ends_at,
                   subscription.cancel_at_period_end, subscription.external_customer_id, subscription.external_subscription_id,
                   CASE WHEN price.unit_amount_minor IS NULL THEN 'Unpriced'
                        WHEN subscription.status = 'Cancelled' THEN 'Cancelled'
                        WHEN subscription.status = 'Suspended' THEN 'Suspended'
                        WHEN subscription.status = 'PastDue' THEN 'PastDue'
                        WHEN subscription.cancel_at_period_end THEN 'Cancelling'
                        WHEN subscription.status = 'Trialing' THEN 'Trialing'
                        ELSE 'Active' END AS revenue_state
            FROM saas_subscriptions subscription
            JOIN tenants tenant ON tenant.tenant_id = subscription.tenant_id
             AND tenant.deployment_mode = 'Saas' AND tenant.status <> 'Deleted'
            LEFT JOIN product_plans plan ON plan.plan_code = subscription.plan_code
            LEFT JOIN billing_provider_prices price ON price.plan_code = subscription.plan_code
             AND price.provider = COALESCE(subscription.billing_provider, 'stripe') AND price.is_active
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE membership.status IN ('Active','Suspended') AND membership.content_role IS NOT NULL)::integer AS assigned_seats
                FROM saas_memberships membership WHERE membership.tenant_id = subscription.tenant_id
            ) members ON true
        )
        """;

    public async ValueTask<VendorRevenuePage> SearchAsync(
        string? currency, string? query, VendorRevenueCustomerState? state, string? planCode,
        int page, int pageSize, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        await CaptureSnapshotAsync(at, cancellationToken);
        var currencies = await ReadCurrenciesAsync(cancellationToken);
        var selectedCurrency = NormalizeCurrency(currency, currencies);
        var totals = await ReadTotalsAsync(selectedCurrency, cancellationToken);
        var plans = await ReadPlansAsync(selectedCurrency, cancellationToken);
        var (customers, total) = await ReadCustomersAsync(selectedCurrency, query, state, planCode, page, pageSize, cancellationToken);
        var trend = await ReadTrendAsync(selectedCurrency, at, cancellationToken);
        return new(totals, currencies, plans, trend, customers, total, page, pageSize, at);
    }

    private async ValueTask<IReadOnlyList<VendorRevenueCurrencySummary>> ReadCurrenciesAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT currency, count(*)::integer,
                   COALESCE(sum(projected_mrr_minor) FILTER (WHERE subscription_status IN ('Active','PastDue')), 0)::bigint
            FROM revenue_customers WHERE currency IS NOT NULL
            GROUP BY currency ORDER BY 3 DESC, currency;
            """);
        var values = new List<VendorRevenueCurrencySummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var mrr = reader.GetInt64(2);
            values.Add(new(reader.GetString(0), reader.GetInt32(1), mrr, checked(mrr * 12)));
        }
        return values;
    }

    private async ValueTask<VendorRevenueTotals> ReadTotalsAsync(string currency, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT COALESCE(sum(projected_mrr_minor) FILTER (WHERE currency = @currency AND subscription_status IN ('Active','PastDue')), 0)::bigint,
                   COALESCE(sum(projected_mrr_minor) FILTER (WHERE currency = @currency AND subscription_status IN ('Active','PastDue') AND (subscription_status = 'PastDue' OR cancel_at_period_end)), 0)::bigint,
                   count(*) FILTER (WHERE subscription_status = 'Active' AND NOT cancel_at_period_end AND currency = @currency)::integer,
                   count(*) FILTER (WHERE subscription_status = 'Trialing' AND currency = @currency)::integer,
                   count(*) FILTER (WHERE subscription_status = 'PastDue' AND currency = @currency)::integer,
                   count(*) FILTER (WHERE cancel_at_period_end AND subscription_status IN ('Active','PastDue') AND currency = @currency)::integer,
                   count(*) FILTER (WHERE currency IS NULL)::integer,
                   COALESCE(sum(purchased_seats) FILTER (WHERE currency = @currency AND subscription_status IN ('Active','PastDue','Trialing')), 0)::integer
            FROM revenue_customers;
            """);
        command.Parameters.AddWithValue("currency", currency);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var mrr = reader.GetInt64(0);
        return new(currency, mrr, checked(mrr * 12), reader.GetInt64(1), reader.GetInt32(2), reader.GetInt32(3),
            reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7));
    }

    private async ValueTask<IReadOnlyList<VendorRevenuePlanSummary>> ReadPlansAsync(string currency, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT plan_code, plan_name, count(*)::integer, COALESCE(sum(purchased_seats), 0)::integer,
                   COALESCE(sum(projected_mrr_minor) FILTER (WHERE subscription_status IN ('Active','PastDue')), 0)::bigint,
                   CASE WHEN COALESCE(sum(sum(projected_mrr_minor) FILTER (WHERE subscription_status IN ('Active','PastDue'))) OVER(), 0) = 0 THEN 0
                        ELSE round(100.0 * COALESCE(sum(projected_mrr_minor) FILTER (WHERE subscription_status IN ('Active','PastDue')), 0)
                             / sum(sum(projected_mrr_minor) FILTER (WHERE subscription_status IN ('Active','PastDue'))) OVER(), 1) END
            FROM revenue_customers WHERE currency = @currency
            GROUP BY plan_code, plan_name ORDER BY 5 DESC, plan_name;
            """);
        command.Parameters.AddWithValue("currency", currency);
        var values = new List<VendorRevenuePlanSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt64(4), reader.GetDecimal(5)));
        return values;
    }

    private async ValueTask<(IReadOnlyList<VendorRevenueCustomer>, int)> ReadCustomersAsync(
        string currency, string? query, VendorRevenueCustomerState? state, string? planCode,
        int page, int pageSize, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT revenue_customers.*, count(*) OVER()::integer
            FROM revenue_customers
            WHERE (currency = @currency OR currency IS NULL)
              AND (@query = '' OR display_name ILIKE '%' || @query || '%' OR tenant_id ILIKE '%' || @query || '%')
              AND (@state = '' OR revenue_state = @state)
              AND (@plan = '' OR plan_code = @plan)
            ORDER BY CASE revenue_state WHEN 'PastDue' THEN 0 WHEN 'Cancelling' THEN 1 WHEN 'Unpriced' THEN 2
                      WHEN 'Trialing' THEN 3 WHEN 'Active' THEN 4 ELSE 5 END,
                     projected_mrr_minor DESC NULLS LAST, display_name
            OFFSET @offset LIMIT @limit;
            """);
        command.Parameters.AddWithValue("currency", currency);
        command.Parameters.AddWithValue("query", query?.Trim() ?? "");
        command.Parameters.AddWithValue("state", state?.ToString() ?? "");
        command.Parameters.AddWithValue("plan", planCode?.Trim() ?? "");
        command.Parameters.AddWithValue("offset", (page - 1) * pageSize);
        command.Parameters.AddWithValue("limit", pageSize);
        var values = new List<VendorRevenueCustomer>();
        var total = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                Enum.Parse<VendorRevenueCustomerState>(reader.GetString(16)), reader.GetInt32(5), reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetInt64(8),
                reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetInt64(10),
                reader.GetFieldValue<DateTimeOffset>(11), reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetBoolean(13), reader.IsDBNull(14) ? null : reader.GetString(14), reader.IsDBNull(15) ? null : reader.GetString(15)));
            total = reader.GetInt32(17);
        }
        return (values, total);
    }

    private async ValueTask<IReadOnlyList<VendorRevenueTrendPoint>> ReadTrendAsync(
        string currency, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT snapshot_day, COALESCE(sum(projected_mrr_minor), 0)::bigint,
                   COALESCE(sum(revenue_at_risk_mrr_minor), 0)::bigint,
                   count(*) FILTER (WHERE subscription_status IN ('Active','PastDue'))::integer,
                   count(*) FILTER (WHERE subscription_status = 'Trialing')::integer
            FROM vendor_revenue_snapshots
            WHERE currency = @currency AND snapshot_day >= @since
            GROUP BY snapshot_day ORDER BY snapshot_day;
            """);
        command.Parameters.AddWithValue("currency", currency);
        command.Parameters.AddWithValue("since", DateOnly.FromDateTime(at.UtcDateTime.Date.AddDays(-29)));
        var values = new List<VendorRevenueTrendPoint>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(DateOnly.FromDateTime(reader.GetDateTime(0)), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt32(3), reader.GetInt32(4)));
        return values;
    }

    private async ValueTask CaptureSnapshotAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            INSERT INTO vendor_revenue_snapshots (snapshot_day, currency, tenant_id, projected_mrr_minor,
                revenue_at_risk_mrr_minor, subscription_status, captured_at)
            SELECT @day, currency, tenant_id,
                   CASE WHEN subscription_status IN ('Active','PastDue') THEN projected_mrr_minor ELSE 0 END,
                   CASE WHEN subscription_status IN ('Active','PastDue') AND (subscription_status = 'PastDue' OR cancel_at_period_end) THEN projected_mrr_minor ELSE 0 END,
                   subscription_status, @at
            FROM revenue_customers WHERE currency IS NOT NULL
            ON CONFLICT (snapshot_day, currency, tenant_id) DO UPDATE SET
                projected_mrr_minor = EXCLUDED.projected_mrr_minor,
                revenue_at_risk_mrr_minor = EXCLUDED.revenue_at_risk_mrr_minor,
                subscription_status = EXCLUDED.subscription_status, captured_at = EXCLUDED.captured_at;
            DELETE FROM vendor_revenue_snapshots WHERE snapshot_day < @retention;
            """);
        command.Parameters.AddWithValue("day", DateOnly.FromDateTime(at.UtcDateTime.Date));
        command.Parameters.AddWithValue("retention", DateOnly.FromDateTime(at.UtcDateTime.Date.AddDays(-365)));
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string NormalizeCurrency(string? currency, IReadOnlyList<VendorRevenueCurrencySummary> currencies)
    {
        var requested = currency?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(requested) && currencies.Any(value => value.Currency == requested)) return requested;
        return currencies.FirstOrDefault()?.Currency ?? "USD";
    }
}
