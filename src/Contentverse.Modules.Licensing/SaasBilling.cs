namespace Contentverse.Modules.Licensing;

public sealed record BillingPrice(
    string Provider,
    string PlanCode,
    string ProductId,
    string PriceId,
    string Currency,
    long UnitAmountMinor,
    string BillingInterval);

public sealed record SaasBillingOverview(
    SaasSubscriptionSummary Subscription,
    BillingPrice? Price,
    string? ExternalCustomerId,
    string? ExternalSubscriptionId,
    bool CancelAtPeriodEnd,
    bool CheckoutConfigured);

public sealed record BillingCheckoutSession(
    string SessionId,
    string CheckoutUrl,
    DateTimeOffset? ExpiresAt);

public sealed record BillingPortalSession(string PortalUrl);

public sealed record BillingInvoiceSummary(
    string InvoiceId,
    string? InvoiceNumber,
    string Status,
    string Currency,
    long AmountDueMinor,
    long AmountPaidMinor,
    DateTimeOffset CreatedAt,
    DateTimeOffset PeriodStartsAt,
    DateTimeOffset PeriodEndsAt,
    string? HostedInvoiceUrl,
    string? InvoicePdfUrl);

public sealed record BillingSeatChangePreview(
    int CurrentSeats,
    int RequestedSeats,
    string Currency,
    long AmountDueMinor,
    DateTimeOffset? NextRenewalAt);

public sealed record BillingSeatChangeResult(
    string SubscriptionId,
    int RequestedSeats,
    string ProviderStatus);

public sealed record BillingSeatChangeValidation(
    bool IsValid,
    string? ErrorCode = null,
    string? Message = null);

public static class SaasBillingRules
{
    public static BillingSeatChangeValidation ValidateSeatIncrease(
        int currentSeats,
        int requestedSeats)
    {
        if (requestedSeats is < 1 or > 10_000)
        {
            return new(
                false,
                "InvalidSeatQuantity",
                "Seat quantity must be between 1 and 10,000.");
        }

        if (requestedSeats <= currentSeats)
        {
            return new(
                false,
                "SeatIncreaseRequired",
                "Use Manage billing to schedule seat reductions at renewal.");
        }

        return new(true);
    }
}

public sealed record ProviderSubscriptionUpdate(
    string TenantId,
    string CustomerId,
    string SubscriptionId,
    string PriceId,
    int PurchasedSeats,
    SaasSubscriptionStatus Status,
    DateTimeOffset CurrentPeriodStartsAt,
    DateTimeOffset? CurrentPeriodEndsAt,
    bool CancelAtPeriodEnd,
    DateTimeOffset ProviderUpdatedAt);

public sealed record BillingProviderEvent(
    string Provider,
    string EventId,
    string EventType,
    string PayloadSha256,
    DateTimeOffset OccurredAt,
    ProviderSubscriptionUpdate? Subscription);

public interface ISaasBillingRepository
{
    ValueTask<BillingPrice?> FindPriceAsync(
        string provider,
        string planCode,
        CancellationToken cancellationToken = default);

    ValueTask<SaasBillingOverview?> GetOverviewAsync(
        string tenantId,
        bool checkoutConfigured,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask RecordCheckoutAsync(
        string tenantId,
        string planCode,
        Guid initiatedByUserId,
        BillingCheckoutSession session,
        int requestedSeats,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<bool> ApplyProviderEventAsync(
        BillingProviderEvent providerEvent,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken = default);
}
