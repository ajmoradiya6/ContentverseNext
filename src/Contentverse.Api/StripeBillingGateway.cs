using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Licensing;
using Stripe;
using Stripe.Checkout;

namespace Contentverse.Api;

internal sealed class StripeBillingGateway(IConfiguration configuration)
{
    private const string Provider = "stripe";

    public bool CheckoutConfigured =>
        !string.IsNullOrWhiteSpace(configuration["Billing:Stripe:SecretKey"]);

    public async ValueTask<BillingCheckoutSession> CreateCheckoutAsync(
        BillingPrice price,
        string tenantId,
        string tenantName,
        string email,
        int seats,
        CancellationToken cancellationToken)
    {
        var secretKey = configuration["Billing:Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(secretKey))
        {
            throw new BillingNotConfiguredException(
                "Stripe Checkout is not configured. Set Billing__Stripe__SecretKey.");
        }

        var webBaseUrl = configuration["Saas:WebBaseUrl"]?.TrimEnd('/')
            ?? throw new BillingNotConfiguredException("Saas:WebBaseUrl is required.");
        var client = new StripeClient(secretKey);
        var service = new SessionService(client);
        var metadata = new Dictionary<string, string>
        {
            ["contentverse_tenant_id"] = tenantId,
            ["contentverse_plan_code"] = price.PlanCode
        };
        var session = await service.CreateAsync(
            new SessionCreateOptions
            {
                Mode = "subscription",
                CustomerEmail = email,
                ClientReferenceId = tenantId,
                SuccessUrl = $"{webBaseUrl}/administration/billing?checkout=success&session_id={{CHECKOUT_SESSION_ID}}",
                CancelUrl = $"{webBaseUrl}/administration/billing?checkout=cancelled",
                Metadata = metadata,
                SubscriptionData = new SessionSubscriptionDataOptions
                {
                    Description = $"{tenantName} Contentverse subscription",
                    Metadata = metadata
                },
                LineItems =
                [
                    new SessionLineItemOptions
                    {
                        Price = price.PriceId,
                        Quantity = seats
                    }
                ]
            },
            cancellationToken: cancellationToken);

        return new BillingCheckoutSession(session.Id, session.Url, session.ExpiresAt);
    }

    public async ValueTask<BillingPortalSession> CreatePortalAsync(
        string customerId,
        CancellationToken cancellationToken)
    {
        var client = CreateClient();
        var webBaseUrl = GetWebBaseUrl();
        var service = new Stripe.BillingPortal.SessionService(client);
        var session = await service.CreateAsync(
            new Stripe.BillingPortal.SessionCreateOptions
            {
                Customer = customerId,
                ReturnUrl = $"{webBaseUrl}/administration/billing"
            },
            cancellationToken: cancellationToken);
        return new BillingPortalSession(session.Url);
    }

    public async ValueTask<IReadOnlyList<BillingInvoiceSummary>> ListInvoicesAsync(
        string customerId,
        string subscriptionId,
        CancellationToken cancellationToken)
    {
        var service = new InvoiceService(CreateClient());
        var invoices = await service.ListAsync(
            new InvoiceListOptions
            {
                Customer = customerId,
                Subscription = subscriptionId,
                Limit = 24
            },
            cancellationToken: cancellationToken);
        return invoices.Data.Select(invoice => new BillingInvoiceSummary(
            invoice.Id,
            invoice.Number,
            invoice.Status,
            invoice.Currency,
            invoice.AmountDue,
            invoice.AmountPaid,
            ToDateTimeOffset(invoice.Created),
            ToDateTimeOffset(invoice.PeriodStart),
            ToDateTimeOffset(invoice.PeriodEnd),
            invoice.HostedInvoiceUrl,
            invoice.InvoicePdf)).ToArray();
    }

    public async ValueTask<BillingSeatChangePreview> PreviewSeatIncreaseAsync(
        string tenantId,
        string subscriptionId,
        int currentSeats,
        int requestedSeats,
        CancellationToken cancellationToken)
    {
        var client = CreateClient();
        var subscription = await GetOwnedSubscriptionAsync(
            client, tenantId, subscriptionId, cancellationToken);
        var item = GetLicensedItem(subscription);
        var service = new InvoiceService(client);
        var preview = await service.CreatePreviewAsync(
            new InvoiceCreatePreviewOptions
            {
                Customer = subscription.CustomerId,
                Subscription = subscription.Id,
                SubscriptionDetails = new InvoiceSubscriptionDetailsOptions
                {
                    ProrationBehavior = "always_invoice",
                    Items =
                    [
                        new InvoiceSubscriptionDetailsItemOptions
                        {
                            Id = item.Id,
                            Quantity = requestedSeats
                        }
                    ]
                }
            },
            cancellationToken: cancellationToken);
        return new BillingSeatChangePreview(
            currentSeats,
            requestedSeats,
            preview.Currency,
            preview.AmountDue,
            subscription.Items.Data
                .Select(value => value.CurrentPeriodEnd)
                .Where(value => value != default)
                .Select(ToDateTimeOffset)
                .Cast<DateTimeOffset?>()
                .FirstOrDefault());
    }

    public async ValueTask<BillingSeatChangeResult> IncreaseSeatsAsync(
        string tenantId,
        string subscriptionId,
        int requestedSeats,
        CancellationToken cancellationToken)
    {
        var client = CreateClient();
        var subscription = await GetOwnedSubscriptionAsync(
            client, tenantId, subscriptionId, cancellationToken);
        var item = GetLicensedItem(subscription);
        var updated = await new SubscriptionService(client).UpdateAsync(
            subscription.Id,
            new SubscriptionUpdateOptions
            {
                PaymentBehavior = "pending_if_incomplete",
                ProrationBehavior = "always_invoice",
                Items =
                [
                    new SubscriptionItemOptions
                    {
                        Id = item.Id,
                        Quantity = requestedSeats
                    }
                ]
            },
            cancellationToken: cancellationToken);
        return new BillingSeatChangeResult(
            updated.Id,
            requestedSeats,
            updated.Status);
    }

    public BillingProviderEvent ParseWebhook(string payload, string signature)
    {
        var webhookSecret = configuration["Billing:Stripe:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(webhookSecret))
        {
            throw new BillingNotConfiguredException(
                "Stripe webhooks are not configured. Set Billing__Stripe__WebhookSecret.");
        }

        var stripeEvent = EventUtility.ConstructEvent(payload, signature, webhookSecret);
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var occurredAt = DateTimeOffset.FromUnixTimeSeconds(
            root.GetProperty("created").GetInt64());
        ProviderSubscriptionUpdate? update = null;

        if (stripeEvent.Type is "customer.subscription.created"
            or "customer.subscription.updated"
            or "customer.subscription.deleted")
        {
            update = ParseSubscription(
                root.GetProperty("data").GetProperty("object"),
                occurredAt);
        }

        return new BillingProviderEvent(
            Provider,
            stripeEvent.Id,
            stripeEvent.Type,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant(),
            occurredAt,
            update);
    }

    private static ProviderSubscriptionUpdate ParseSubscription(
        JsonElement subscription,
        DateTimeOffset occurredAt)
    {
        var metadata = subscription.GetProperty("metadata");
        var tenantId = metadata.TryGetProperty("contentverse_tenant_id", out var tenant)
            ? tenant.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException(
                "Stripe subscription is missing contentverse_tenant_id metadata.");
        }

        var item = subscription.GetProperty("items").GetProperty("data")[0];
        var periodStart = ReadUnixTimestamp(item, "current_period_start")
            ?? ReadUnixTimestamp(subscription, "current_period_start")
            ?? occurredAt;
        var periodEnd = ReadUnixTimestamp(item, "current_period_end")
            ?? ReadUnixTimestamp(subscription, "current_period_end");
        var status = subscription.GetProperty("status").GetString() switch
        {
            "active" => SaasSubscriptionStatus.Active,
            "trialing" => SaasSubscriptionStatus.Trialing,
            "past_due" => SaasSubscriptionStatus.PastDue,
            "unpaid" or "paused" => SaasSubscriptionStatus.Suspended,
            "canceled" or "incomplete_expired" => SaasSubscriptionStatus.Cancelled,
            "incomplete" => SaasSubscriptionStatus.PastDue,
            _ => SaasSubscriptionStatus.Suspended
        };
        return new ProviderSubscriptionUpdate(
            tenantId,
            subscription.GetProperty("customer").GetString()!,
            subscription.GetProperty("id").GetString()!,
            item.GetProperty("price").GetProperty("id").GetString()!,
            checked((int)(item.GetProperty("quantity").GetInt64())),
            status,
            periodStart,
            periodEnd,
            subscription.TryGetProperty("cancel_at_period_end", out var cancel)
                && cancel.GetBoolean(),
            occurredAt);
    }

    private static DateTimeOffset? ReadUnixTimestamp(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var timestamp)
            || timestamp.ValueKind is JsonValueKind.Null)
        {
            return null;
        }
        return DateTimeOffset.FromUnixTimeSeconds(timestamp.GetInt64());
    }

    private StripeClient CreateClient()
    {
        var secretKey = configuration["Billing:Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(secretKey))
        {
            throw new BillingNotConfiguredException(
                "Stripe billing is not configured. Set Billing__Stripe__SecretKey.");
        }
        return new StripeClient(secretKey);
    }

    private string GetWebBaseUrl() =>
        configuration["Saas:WebBaseUrl"]?.TrimEnd('/')
        ?? throw new BillingNotConfiguredException("Saas:WebBaseUrl is required.");

    private static async ValueTask<Subscription> GetOwnedSubscriptionAsync(
        StripeClient client,
        string tenantId,
        string subscriptionId,
        CancellationToken cancellationToken)
    {
        var subscription = await new SubscriptionService(client).GetAsync(
            subscriptionId,
            cancellationToken: cancellationToken);
        if (!subscription.Metadata.TryGetValue("contentverse_tenant_id", out var owner)
            || !string.Equals(owner, tenantId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The Stripe subscription does not belong to this Contentverse organization.");
        }
        return subscription;
    }

    private static SubscriptionItem GetLicensedItem(Subscription subscription) =>
        subscription.Items.Data.SingleOrDefault()
        ?? throw new InvalidOperationException(
            "The Stripe subscription does not contain exactly one licensed item.");

    private static DateTimeOffset ToDateTimeOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

internal sealed class BillingNotConfiguredException(string message)
    : InvalidOperationException(message);
