using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSaasBillingRepository(
    NpgsqlDataSource dataSource,
    ISaasAdministrationRepository administration) : ISaasBillingRepository
{
    public async ValueTask<BillingPrice?> FindPriceAsync(
        string provider,
        string planCode,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT provider, plan_code, external_product_id, external_price_id,
                   currency, unit_amount_minor, billing_interval
            FROM billing_provider_prices
            WHERE provider = @provider AND plan_code = @plan_code AND is_active
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("provider", provider);
        command.Parameters.AddWithValue("plan_code", planCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new BillingPrice(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetInt64(5),
                reader.GetString(6))
            : null;
    }

    public async ValueTask<SaasBillingOverview?> GetOverviewAsync(
        string tenantId,
        bool checkoutConfigured,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var subscription = await administration.GetSubscriptionAsync(
            tenantId, at, cancellationToken);
        if (subscription is null) return null;

        const string sql = """
            SELECT subscription.external_customer_id,
                   subscription.external_subscription_id,
                   subscription.cancel_at_period_end,
                   price.provider, price.plan_code, price.external_product_id,
                   price.external_price_id, price.currency, price.unit_amount_minor,
                   price.billing_interval
            FROM saas_subscriptions subscription
            LEFT JOIN billing_provider_prices price
              ON price.plan_code = subscription.plan_code
             AND price.provider = 'stripe'
             AND price.is_active
            WHERE subscription.tenant_id = @tenant_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        BillingPrice? price = reader.IsDBNull(3)
            ? null
            : new BillingPrice(
                reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.GetString(7), reader.GetInt64(8),
                reader.GetString(9));
        return new SaasBillingOverview(
            subscription,
            price,
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetBoolean(2),
            checkoutConfigured);
    }

    public async ValueTask RecordCheckoutAsync(
        string tenantId,
        string planCode,
        Guid initiatedByUserId,
        BillingCheckoutSession session,
        int requestedSeats,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO billing_checkout_sessions (
                checkout_session_id, tenant_id, provider, plan_code,
                requested_seats, initiated_by_user_id, status, expires_at,
                created_at, updated_at)
            VALUES (
                @session_id, @tenant_id, 'stripe', @plan_code,
                @requested_seats, @user_id, 'Open', @expires_at, @at, @at)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("session_id", session.SessionId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("plan_code", planCode);
        command.Parameters.AddWithValue("requested_seats", requestedSeats);
        command.Parameters.AddWithValue("user_id", initiatedByUserId);
        command.Parameters.AddWithValue("expires_at", (object?)session.ExpiresAt ?? DBNull.Value);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<bool> ApplyProviderEventAsync(
        BillingProviderEvent providerEvent,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string insertEvent = """
            INSERT INTO billing_provider_events (
                provider, event_id, event_type, tenant_id, payload_sha256,
                occurred_at, processed_at)
            VALUES (
                @provider, @event_id, @event_type, @tenant_id, @payload_sha256,
                @occurred_at, @processed_at)
            ON CONFLICT (provider, event_id) DO NOTHING
            """;
        await using (var command = new NpgsqlCommand(insertEvent, connection, transaction))
        {
            command.Parameters.AddWithValue("provider", providerEvent.Provider);
            command.Parameters.AddWithValue("event_id", providerEvent.EventId);
            command.Parameters.AddWithValue("event_type", providerEvent.EventType);
            command.Parameters.AddWithValue(
                "tenant_id", (object?)providerEvent.Subscription?.TenantId ?? DBNull.Value);
            command.Parameters.AddWithValue("payload_sha256", providerEvent.PayloadSha256);
            command.Parameters.AddWithValue("occurred_at", providerEvent.OccurredAt);
            command.Parameters.AddWithValue("processed_at", processedAt);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        if (providerEvent.Subscription is { } update)
        {
            const string updateSql = """
                UPDATE saas_subscriptions
                SET billing_provider = @provider,
                    external_customer_id = @customer_id,
                    external_subscription_id = @subscription_id,
                    external_price_id = @price_id,
                    purchased_seats = @seats,
                    status = @status,
                    current_period_starts_at = @period_start,
                    current_period_ends_at = @period_end,
                    cancel_at_period_end = @cancel_at_period_end,
                    billing_provider_updated_at = @provider_updated_at,
                    version = version + 1,
                    updated_at = @processed_at
                WHERE tenant_id = @tenant_id
                  AND EXISTS (
                      SELECT 1
                      FROM billing_provider_prices mapped_price
                      WHERE mapped_price.provider = @provider
                        AND mapped_price.plan_code = saas_subscriptions.plan_code
                        AND mapped_price.external_price_id = @price_id
                        AND mapped_price.is_active)
                  AND (billing_provider_updated_at IS NULL
                       OR billing_provider_updated_at <= @provider_updated_at)
                """;
            await using var command = new NpgsqlCommand(updateSql, connection, transaction);
            command.Parameters.AddWithValue("provider", providerEvent.Provider);
            command.Parameters.AddWithValue("customer_id", update.CustomerId);
            command.Parameters.AddWithValue("subscription_id", update.SubscriptionId);
            command.Parameters.AddWithValue("price_id", update.PriceId);
            command.Parameters.AddWithValue("seats", update.PurchasedSeats);
            command.Parameters.AddWithValue("status", update.Status.ToString());
            command.Parameters.AddWithValue("period_start", update.CurrentPeriodStartsAt);
            command.Parameters.AddWithValue("period_end", (object?)update.CurrentPeriodEndsAt ?? DBNull.Value);
            command.Parameters.AddWithValue("cancel_at_period_end", update.CancelAtPeriodEnd);
            command.Parameters.AddWithValue("provider_updated_at", update.ProviderUpdatedAt);
            command.Parameters.AddWithValue("processed_at", processedAt);
            command.Parameters.AddWithValue("tenant_id", update.TenantId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
