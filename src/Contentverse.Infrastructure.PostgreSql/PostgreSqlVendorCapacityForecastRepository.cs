using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorCapacityForecastRepository(NpgsqlDataSource dataSource)
    : IVendorCapacityForecastRepository
{
    private const string Projection = """
        WITH capacity_metrics AS (
            SELECT tenant.tenant_id, tenant.display_name, subscription.plan_code,
                   plan.display_name AS plan_name, subscription.purchased_seats,
                   COALESCE(member.assigned_seats, 0)::integer AS assigned_seats,
                   COALESCE(member.joined_30, 0)::integer - COALESCE(member.removed_30, 0)::integer AS net_seat_growth_30,
                   COALESCE(member.joined_previous, 0)::integer - COALESCE(member.removed_previous, 0)::integer AS net_seat_growth_previous,
                   COALESCE(document.document_count, 0)::bigint AS document_count,
                   COALESCE(document.added_30, 0)::bigint AS documents_added_30,
                   COALESCE(document.added_previous, 0)::bigint AS documents_added_previous,
                   COALESCE(storage.storage_bytes, 0)::bigint AS storage_bytes,
                   COALESCE(storage.added_30, 0)::bigint AS storage_added_30,
                   COALESCE(storage.added_previous, 0)::bigint AS storage_added_previous,
                   tenant.created_at
            FROM tenants tenant
            JOIN saas_subscriptions subscription ON subscription.tenant_id = tenant.tenant_id
             AND subscription.status IN ('Active','Trialing','PastDue')
            LEFT JOIN product_plans plan ON plan.plan_code = subscription.plan_code
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE status IN ('Active','Suspended') AND content_role IS NOT NULL)::integer AS assigned_seats,
                       count(*) FILTER (WHERE content_role IS NOT NULL AND joined_at >= @active_since)::integer AS joined_30,
                       count(*) FILTER (WHERE content_role IS NOT NULL AND joined_at >= @previous_since AND joined_at < @active_since)::integer AS joined_previous,
                       count(*) FILTER (WHERE content_role IS NOT NULL AND removed_at >= @active_since)::integer AS removed_30,
                       count(*) FILTER (WHERE content_role IS NOT NULL AND removed_at >= @previous_since AND removed_at < @active_since)::integer AS removed_previous
                FROM saas_memberships WHERE tenant_id = tenant.tenant_id
            ) member ON true
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE status <> 'Deleted')::bigint AS document_count,
                       count(*) FILTER (WHERE status <> 'Deleted' AND created_at >= @active_since)::bigint AS added_30,
                       count(*) FILTER (WHERE status <> 'Deleted' AND created_at >= @previous_since AND created_at < @active_since)::bigint AS added_previous
                FROM documents WHERE tenant_id = tenant.tenant_id
            ) document ON true
            LEFT JOIN LATERAL (
                SELECT COALESCE(sum(plaintext_size_bytes) FILTER (WHERE status = 'Available'), 0)::bigint AS storage_bytes,
                       COALESCE(sum(plaintext_size_bytes) FILTER (WHERE status = 'Available' AND created_at >= @active_since), 0)::bigint AS added_30,
                       COALESCE(sum(plaintext_size_bytes) FILTER (WHERE status = 'Available' AND created_at >= @previous_since AND created_at < @active_since), 0)::bigint AS added_previous
                FROM storage_objects WHERE tenant_id = tenant.tenant_id
            ) storage ON true
            WHERE tenant.deployment_mode = 'Saas' AND tenant.status = 'Active'
        ), forecast_base AS (
            SELECT capacity_metrics.*,
                   CASE WHEN purchased_seats = 0 THEN 0 ELSE round(100.0 * assigned_seats / purchased_seats, 1) END AS seat_utilization,
                   CASE WHEN purchased_seats <= assigned_seats THEN 0
                        WHEN net_seat_growth_30 > 0 THEN ceil(30.0 * (purchased_seats - assigned_seats) / net_seat_growth_30)::integer
                        ELSE NULL END AS seat_capacity_days,
                   GREATEST(0, ceil(assigned_seats + GREATEST(net_seat_growth_30, 0) * 1.0))::integer AS seats_30,
                   GREATEST(0, ceil(assigned_seats + GREATEST(net_seat_growth_30, 0) * 2.0))::integer AS seats_60,
                   GREATEST(0, ceil(assigned_seats + GREATEST(net_seat_growth_30, 0) * 3.0))::integer AS seats_90,
                   GREATEST(document_count, document_count + GREATEST(documents_added_30, 0) * 3)::bigint AS documents_90,
                   GREATEST(storage_bytes, storage_bytes + GREATEST(storage_added_30, 0) * 3)::bigint AS storage_90
            FROM capacity_metrics
        ), forecasts AS (
            SELECT forecast_base.*,
                   CASE WHEN purchased_seats >= 5 AND seat_utilization < 40 AND net_seat_growth_30 <= 0 THEN 'Underutilized'
                        WHEN seat_utilization >= 85 OR seat_capacity_days <= 90 THEN 'SeatExpansion'
                        WHEN storage_added_30 >= 1073741824 AND storage_added_30 >= storage_bytes * .20 THEN 'StorageGrowth'
                        WHEN net_seat_growth_30 > 0 OR documents_added_30 >= 20 THEN 'GrowthReview'
                        ELSE 'Monitor' END AS opportunity_type,
                   CASE WHEN seat_utilization >= 100 OR seat_capacity_days <= 14 THEN 'Immediate'
                        WHEN seat_capacity_days <= 30 THEN 'Within30Days'
                        WHEN seat_capacity_days <= 60 THEN 'Within60Days'
                        WHEN seat_capacity_days <= 90 THEN 'Within90Days'
                        ELSE 'Monitor' END AS urgency,
                   CASE WHEN created_at <= @history_90 AND (net_seat_growth_previous <> 0 OR documents_added_previous > 0 OR storage_added_previous > 0) THEN 'High'
                        WHEN created_at <= @history_30 THEN 'Medium' ELSE 'Low' END AS confidence,
                   LEAST(100, round(
                       LEAST(seat_utilization, 100) * .45
                     + CASE WHEN seat_capacity_days <= 14 THEN 30 WHEN seat_capacity_days <= 30 THEN 24 WHEN seat_capacity_days <= 60 THEN 18 WHEN seat_capacity_days <= 90 THEN 12 ELSE 0 END
                     + CASE WHEN net_seat_growth_30 > 0 THEN 10 ELSE 0 END
                     + CASE WHEN documents_added_30 >= 20 THEN 8 ELSE 0 END
                     + CASE WHEN storage_added_30 >= 1073741824 THEN 7 ELSE 0 END
                   ))::integer AS opportunity_score
            FROM forecast_base
        )
        """;

    public async ValueTask<VendorCapacityForecastPage> SearchAsync(
        string? query, VendorExpansionOpportunityType? opportunity, VendorCapacityUrgency? urgency,
        VendorForecastConfidence? confidence, string? planCode, int page, int pageSize,
        DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        await CaptureSnapshotAsync(at, cancellationToken);
        var totals = await ReadTotalsAsync(at, cancellationToken);
        var plans = await ReadPlansAsync(at, cancellationToken);
        var (customers, total) = await ReadCustomersAsync(query, opportunity, urgency, confidence, planCode, page, pageSize, at, cancellationToken);
        return new(totals, customers, plans, total, page, pageSize, at);
    }

    private async ValueTask<VendorCapacityTotals> ReadTotalsAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT count(*)::integer,
                   count(*) FILTER (WHERE urgency = 'Immediate')::integer,
                   count(*) FILTER (WHERE urgency IN ('Immediate','Within30Days','Within60Days','Within90Days'))::integer,
                   count(*) FILTER (WHERE opportunity_type = 'Underutilized')::integer,
                   COALESCE(sum(purchased_seats), 0)::integer, COALESCE(sum(assigned_seats), 0)::integer,
                   COALESCE(sum(document_count), 0)::bigint, COALESCE(sum(storage_bytes), 0)::bigint,
                   COALESCE(sum(seats_30), 0)::integer, COALESCE(sum(seats_60), 0)::integer, COALESCE(sum(seats_90), 0)::integer,
                   COALESCE(sum(document_count + GREATEST(documents_added_30, 0)), 0)::bigint,
                   COALESCE(sum(document_count + GREATEST(documents_added_30, 0) * 2), 0)::bigint,
                   COALESCE(sum(documents_90), 0)::bigint,
                   COALESCE(sum(storage_bytes + GREATEST(storage_added_30, 0)), 0)::bigint,
                   COALESCE(sum(storage_bytes + GREATEST(storage_added_30, 0) * 2), 0)::bigint,
                   COALESCE(sum(storage_90), 0)::bigint
            FROM forecasts;
            """);
        AddPeriod(command, at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4),
            reader.GetInt32(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10),
            reader.GetInt64(11), reader.GetInt64(12), reader.GetInt64(13), reader.GetInt64(14), reader.GetInt64(15), reader.GetInt64(16));
    }

    private async ValueTask<IReadOnlyList<VendorCapacityPlan>> ReadPlansAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT plan_code, COALESCE(plan_name, plan_code) FROM forecasts
            WHERE plan_code IS NOT NULL GROUP BY plan_code, plan_name ORDER BY 2;
            """);
        AddPeriod(command, at);
        var values = new List<VendorCapacityPlan>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(reader.GetString(0), reader.GetString(1)));
        return values;
    }

    private async ValueTask<(IReadOnlyList<VendorCapacityCustomerForecast>, int)> ReadCustomersAsync(
        string? query, VendorExpansionOpportunityType? opportunity, VendorCapacityUrgency? urgency,
        VendorForecastConfidence? confidence, string? planCode, int page, int pageSize,
        DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            SELECT forecasts.*, count(*) OVER()::integer FROM forecasts
            WHERE (@query = '' OR display_name ILIKE '%' || @query || '%' OR tenant_id ILIKE '%' || @query || '%')
              AND (@opportunity = '' OR opportunity_type = @opportunity)
              AND (@urgency = '' OR urgency = @urgency)
              AND (@confidence = '' OR confidence = @confidence)
              AND (@plan = '' OR plan_code = @plan)
            ORDER BY CASE urgency WHEN 'Immediate' THEN 0 WHEN 'Within30Days' THEN 1 WHEN 'Within60Days' THEN 2 WHEN 'Within90Days' THEN 3 ELSE 4 END,
                     opportunity_score DESC, display_name
            OFFSET @offset LIMIT @limit;
            """);
        AddPeriod(command, at);
        command.Parameters.AddWithValue("query", query?.Trim() ?? "");
        command.Parameters.AddWithValue("opportunity", opportunity?.ToString() ?? "");
        command.Parameters.AddWithValue("urgency", urgency?.ToString() ?? "");
        command.Parameters.AddWithValue("confidence", confidence?.ToString() ?? "");
        command.Parameters.AddWithValue("plan", planCode?.Trim() ?? "");
        command.Parameters.AddWithValue("offset", (page - 1) * pageSize);
        command.Parameters.AddWithValue("limit", pageSize);
        var values = new List<VendorCapacityCustomerForecast>();
        var total = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var raw = ReadRaw(reader);
            values.Add(ToForecast(raw));
            total = reader.GetInt32(26);
        }
        return (values, total);
    }

    private async ValueTask CaptureSnapshotAsync(DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Projection + "\n" + """
            INSERT INTO vendor_capacity_snapshots (snapshot_day, tenant_id, purchased_seats, assigned_seats, document_count, storage_bytes, captured_at)
            SELECT @day, tenant_id, purchased_seats, assigned_seats, document_count, storage_bytes, @at FROM forecasts
            ON CONFLICT (snapshot_day, tenant_id) DO UPDATE SET purchased_seats = EXCLUDED.purchased_seats,
                assigned_seats = EXCLUDED.assigned_seats, document_count = EXCLUDED.document_count,
                storage_bytes = EXCLUDED.storage_bytes, captured_at = EXCLUDED.captured_at;
            DELETE FROM vendor_capacity_snapshots WHERE snapshot_day < @retention;
            """);
        AddPeriod(command, at);
        command.Parameters.AddWithValue("day", DateOnly.FromDateTime(at.UtcDateTime.Date));
        command.Parameters.AddWithValue("retention", DateOnly.FromDateTime(at.UtcDateTime.Date.AddDays(-365)));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static RawForecast ReadRaw(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt64(8), reader.GetInt64(9), reader.GetInt64(11), reader.GetInt64(12),
        reader.GetDecimal(15), reader.IsDBNull(16) ? null : reader.GetInt32(16), reader.GetInt32(17), reader.GetInt32(18), reader.GetInt32(19),
        reader.GetInt64(20), reader.GetInt64(21), Enum.Parse<VendorExpansionOpportunityType>(reader.GetString(22)),
        Enum.Parse<VendorCapacityUrgency>(reader.GetString(23)), Enum.Parse<VendorForecastConfidence>(reader.GetString(24)), reader.GetInt32(25));

    private static VendorCapacityCustomerForecast ToForecast(RawForecast value)
    {
        var reasons = new List<VendorCapacityReason>();
        if (value.SeatUtilization >= 85) reasons.Add(new("seat-utilization", $"{value.AssignedSeats} of {value.PurchasedSeats} seats are assigned ({value.SeatUtilization}%)."));
        if (value.CapacityDays is not null and <= 90) reasons.Add(new("seat-forecast", value.CapacityDays == 0 ? "Purchased seat capacity is already fully assigned." : $"Current membership growth may reach seat capacity in approximately {value.CapacityDays} days."));
        if (value.NetSeatGrowth > 0) reasons.Add(new("member-growth", $"Net assigned membership grew by {value.NetSeatGrowth} during the last 30 days."));
        if (value.DocumentsAdded30 > 0) reasons.Add(new("document-growth", $"{value.DocumentsAdded30} documents were added during the last 30 days."));
        if (value.StorageAdded30 > 0) reasons.Add(new("storage-growth", $"Storage increased by {FormatBytes(value.StorageAdded30)} during the last 30 days."));
        if (value.Opportunity == VendorExpansionOpportunityType.Underutilized) reasons.Add(new("unused-capacity", $"Only {value.SeatUtilization}% of purchased seats are assigned with no recent net growth."));
        if (reasons.Count == 0) reasons.Add(new("stable-capacity", "No near-term capacity pressure is projected from the available history."));
        return new(value.TenantId, value.DisplayName, value.PlanCode, value.PlanName, value.PurchasedSeats, value.AssignedSeats,
            value.SeatUtilization, value.NetSeatGrowth, value.CapacityDays, value.DocumentCount, value.DocumentsAdded30,
            value.StorageBytes, value.StorageAdded30, value.Seats30, value.Seats60, value.Seats90, value.Documents90, value.Storage90,
            value.Opportunity, value.Urgency, value.Confidence, value.Score, reasons);
    }

    private static void AddPeriod(NpgsqlCommand command, DateTimeOffset at)
    {
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("active_since", at.AddDays(-30));
        command.Parameters.AddWithValue("previous_since", at.AddDays(-60));
        command.Parameters.AddWithValue("history_30", at.AddDays(-30));
        command.Parameters.AddWithValue("history_90", at.AddDays(-90));
    }

    private static string FormatBytes(long value) => value >= 1L << 30 ? $"{value / (double)(1L << 30):0.#} GB" : value >= 1L << 20 ? $"{value / (double)(1L << 20):0.#} MB" : $"{value / 1024d:0.#} KB";

    private sealed record RawForecast(string TenantId, string DisplayName, string? PlanCode, string? PlanName,
        int PurchasedSeats, int AssignedSeats, int NetSeatGrowth, long DocumentCount, long DocumentsAdded30,
        long StorageBytes, long StorageAdded30, decimal SeatUtilization, int? CapacityDays, int Seats30, int Seats60,
        int Seats90, long Documents90, long Storage90, VendorExpansionOpportunityType Opportunity,
        VendorCapacityUrgency Urgency, VendorForecastConfidence Confidence, int Score);
}
