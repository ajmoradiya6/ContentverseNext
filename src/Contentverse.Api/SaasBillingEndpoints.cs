using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;
using Microsoft.AspNetCore.Mvc;
using Stripe;

namespace Contentverse.Api;

internal static class SaasBillingEndpoints
{
    private const int MaximumWebhookBytes = 1_048_576;

    public static void MapSaasBillingEndpoints(
        this WebApplication app,
        IConfiguration configuration)
    {
        var admin = app.MapGroup("/admin/saas/billing")
            .RequireAuthorizationIfKeycloak(configuration);

        admin.MapGet("/", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasBillingRepository repository,
            StripeBillingGateway stripe,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var resolved = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, ct);
            if (resolved.User is null) return resolved.Error!;
            var overview = await repository.GetOverviewAsync(
                tenant.Current.TenantId, stripe.CheckoutConfigured, clock.UtcNow, ct);
            return overview is null ? Results.NotFound() : Results.Ok(overview);
        });

        admin.MapPost("/checkout", async (
            CreateBillingCheckoutRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ITenantRepository tenants,
            ISaasBillingRepository repository,
            StripeBillingGateway stripe,
            IAuditTrail audit,
            ISystemClock clock,
            ILogger<StripeBillingGateway> logger,
            CancellationToken ct) =>
        {
            if (request.Seats is < 1 or > 10_000)
            {
                return Results.BadRequest(new
                {
                    error = "InvalidSeatQuantity",
                    message = "Seat quantity must be between 1 and 10,000."
                });
            }
            var resolved = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, ct);
            if (resolved.User is null) return resolved.Error!;
            var now = clock.UtcNow;
            var overview = await repository.GetOverviewAsync(
                tenant.Current.TenantId, stripe.CheckoutConfigured, now, ct);
            if (overview is null) return Results.NotFound();
            if (overview.Price is null)
            {
                return Results.Json(new
                {
                    error = "BillingPriceNotConfigured",
                    message = $"No active Stripe price is mapped to plan '{overview.Subscription.PlanCode}'."
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            if (overview.ExternalSubscriptionId is not null)
            {
                return Results.Conflict(new
                {
                    error = "SubscriptionAlreadyExists",
                    message = "This organization already has a Stripe subscription."
                });
            }

            var storedTenant = await tenants.FindByIdAsync(tenant.Current.TenantId, ct)
                ?? throw new InvalidOperationException("The tenant does not exist.");
            BillingCheckoutSession session;
            try
            {
                session = await stripe.CreateCheckoutAsync(
                    overview.Price,
                    tenant.Current.TenantId,
                    storedTenant.DisplayName,
                    resolved.User.Email,
                    request.Seats,
                    ct);
            }
            catch (StripeException exception)
            {
                logger.LogError(
                    exception,
                    "Stripe Checkout creation failed for tenant {TenantId}, plan {PlanCode}, and price {PriceId}.",
                    tenant.Current.TenantId,
                    overview.Subscription.PlanCode,
                    overview.Price.PriceId);
                return Results.Json(new
                {
                    error = "StripeCheckoutFailed",
                    message = "Stripe could not create the checkout session. Verify the configured Stripe account and price."
                }, statusCode: StatusCodes.Status502BadGateway);
            }
            await repository.RecordCheckoutAsync(
                tenant.Current.TenantId,
                overview.Subscription.PlanCode,
                resolved.User.CanonicalUserId!.Value,
                session,
                request.Seats,
                now,
                ct);
            await audit.AppendAsync(
                new AuditEvent(
                    Guid.NewGuid(), tenant.Current.TenantId, resolved.User.UserId,
                    AuditAction.SaasCheckoutStarted, "BillingCheckout", session.SessionId,
                    true, null,
                    new Dictionary<string, string>
                    {
                        ["provider"] = "stripe",
                        ["seats"] = request.Seats.ToString(),
                        ["planCode"] = overview.Subscription.PlanCode
                    },
                    now),
                ct);
            return Results.Ok(session);
        });

        admin.MapGet("/invoices", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasBillingRepository repository,
            StripeBillingGateway stripe,
            ISystemClock clock,
            ILogger<StripeBillingGateway> logger,
            CancellationToken ct) =>
        {
            var resolved = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, ct);
            if (resolved.User is null) return resolved.Error!;
            var overview = await repository.GetOverviewAsync(
                tenant.Current.TenantId, stripe.CheckoutConfigured, clock.UtcNow, ct);
            if (overview is null) return Results.NotFound();
            if (overview.ExternalCustomerId is null
                || overview.ExternalSubscriptionId is null)
            {
                return Results.Ok(Array.Empty<BillingInvoiceSummary>());
            }
            try
            {
                return Results.Ok(await stripe.ListInvoicesAsync(
                    overview.ExternalCustomerId,
                    overview.ExternalSubscriptionId,
                    ct));
            }
            catch (StripeException exception)
            {
                logger.LogError(
                    exception,
                    "Stripe invoice retrieval failed for tenant {TenantId}.",
                    tenant.Current.TenantId);
                return Results.Json(new
                {
                    error = "StripeInvoicesUnavailable",
                    message = "Invoices could not be retrieved from Stripe."
                }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        admin.MapPost("/portal", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasBillingRepository repository,
            StripeBillingGateway stripe,
            IAuditTrail audit,
            ISystemClock clock,
            ILogger<StripeBillingGateway> logger,
            CancellationToken ct) =>
        {
            var resolved = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, ct);
            if (resolved.User is null) return resolved.Error!;
            var overview = await repository.GetOverviewAsync(
                tenant.Current.TenantId, stripe.CheckoutConfigured, clock.UtcNow, ct);
            if (overview?.ExternalCustomerId is null)
            {
                return Results.Conflict(new
                {
                    error = "BillingCustomerUnavailable",
                    message = "Complete the first subscription purchase before opening billing management."
                });
            }
            try
            {
                var session = await stripe.CreatePortalAsync(
                    overview.ExternalCustomerId, ct);
                await audit.AppendAsync(
                    new AuditEvent(
                        Guid.NewGuid(), tenant.Current.TenantId, resolved.User.UserId,
                        AuditAction.SaasBillingPortalOpened, "SaasSubscription",
                        overview.ExternalSubscriptionId ?? overview.ExternalCustomerId,
                        true, null,
                        new Dictionary<string, string> { ["provider"] = "stripe" },
                        clock.UtcNow),
                    ct);
                return Results.Ok(session);
            }
            catch (StripeException exception)
            {
                logger.LogError(
                    exception,
                    "Stripe portal creation failed for tenant {TenantId}.",
                    tenant.Current.TenantId);
                return Results.Json(new
                {
                    error = "StripePortalUnavailable",
                    message = "Billing management could not be opened. Verify the Stripe Customer Portal configuration."
                }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        admin.MapPost("/seats/preview", async (
            ChangeBillingSeatsRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasBillingRepository repository,
            StripeBillingGateway stripe,
            ISystemClock clock,
            ILogger<StripeBillingGateway> logger,
            CancellationToken ct) =>
        {
            var resolved = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, ct);
            if (resolved.User is null) return resolved.Error!;
            var overview = await repository.GetOverviewAsync(
                tenant.Current.TenantId, stripe.CheckoutConfigured, clock.UtcNow, ct);
            var validation = ValidateSeatIncrease(request.Seats, overview);
            if (validation is not null) return validation;
            try
            {
                return Results.Ok(await stripe.PreviewSeatIncreaseAsync(
                    tenant.Current.TenantId,
                    overview!.ExternalSubscriptionId!,
                    overview.Subscription.PurchasedSeats,
                    request.Seats,
                    ct));
            }
            catch (StripeException exception)
            {
                logger.LogError(
                    exception,
                    "Stripe seat preview failed for tenant {TenantId}.",
                    tenant.Current.TenantId);
                return Results.Json(new
                {
                    error = "StripeSeatPreviewFailed",
                    message = "Stripe could not calculate the seat-change charge."
                }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        admin.MapPost("/seats", async (
            ChangeBillingSeatsRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasBillingRepository repository,
            StripeBillingGateway stripe,
            IAuditTrail audit,
            ISystemClock clock,
            ILogger<StripeBillingGateway> logger,
            CancellationToken ct) =>
        {
            var resolved = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, ct);
            if (resolved.User is null) return resolved.Error!;
            var overview = await repository.GetOverviewAsync(
                tenant.Current.TenantId, stripe.CheckoutConfigured, clock.UtcNow, ct);
            var validation = ValidateSeatIncrease(request.Seats, overview);
            if (validation is not null) return validation;
            try
            {
                var result = await stripe.IncreaseSeatsAsync(
                    tenant.Current.TenantId,
                    overview!.ExternalSubscriptionId!,
                    request.Seats,
                    ct);
                await audit.AppendAsync(
                    new AuditEvent(
                        Guid.NewGuid(), tenant.Current.TenantId, resolved.User.UserId,
                        AuditAction.SaasSeatChangeRequested, "SaasSubscription",
                        result.SubscriptionId, true, null,
                        new Dictionary<string, string>
                        {
                            ["provider"] = "stripe",
                            ["previousSeats"] = overview.Subscription.PurchasedSeats.ToString(),
                            ["requestedSeats"] = request.Seats.ToString(),
                            ["providerStatus"] = result.ProviderStatus
                        },
                        clock.UtcNow),
                    ct);
                return Results.Accepted(
                    "/admin/saas/billing/",
                    result);
            }
            catch (StripeException exception)
            {
                logger.LogError(
                    exception,
                    "Stripe seat update failed for tenant {TenantId}.",
                    tenant.Current.TenantId);
                return Results.Json(new
                {
                    error = "StripeSeatUpdateFailed",
                    message = "The seat purchase could not be completed. No Contentverse capacity was changed."
                }, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        app.MapPost("/api/billing/stripe/webhook", async (
            HttpRequest request,
            StripeBillingGateway stripe,
            ISaasBillingRepository repository,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var payload = await BoundedRequestBodyReader.ReadUtf8Async(request, MaximumWebhookBytes, ct);
            if (payload is null)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (payload.Length == 0)
                return Results.BadRequest(new { error = "StripePayloadMissing" });
            if (!request.Headers.TryGetValue("Stripe-Signature", out var signature))
            {
                return Results.BadRequest(new { error = "StripeSignatureMissing" });
            }
            BillingProviderEvent providerEvent;
            try
            {
                providerEvent = stripe.ParseWebhook(payload, signature.ToString());
            }
            catch (StripeException)
            {
                return Results.BadRequest(new { error = "StripeSignatureInvalid" });
            }

            var processed = await repository.ApplyProviderEventAsync(
                providerEvent, clock.UtcNow, ct);
            if (processed && providerEvent.Subscription is { } subscription)
            {
                await audit.AppendAsync(
                    new AuditEvent(
                        Guid.NewGuid(), subscription.TenantId, null,
                        AuditAction.SaasSubscriptionChanged, "SaasSubscription",
                        subscription.SubscriptionId, true, null,
                        new Dictionary<string, string>
                        {
                            ["provider"] = providerEvent.Provider,
                            ["eventId"] = providerEvent.EventId,
                            ["eventType"] = providerEvent.EventType,
                            ["status"] = subscription.Status.ToString(),
                            ["seats"] = subscription.PurchasedSeats.ToString()
                        },
                        clock.UtcNow),
                    ct);
            }
            return Results.Ok(new { received = true, processed });
        }).WithMetadata(new RequestSizeLimitAttribute(MaximumWebhookBytes));
    }

    private static IResult? ValidateSeatIncrease(
        int requestedSeats,
        SaasBillingOverview? overview)
    {
        if (overview is null) return Results.NotFound();
        if (overview.ExternalSubscriptionId is null)
        {
            return Results.Conflict(new
            {
                error = "SubscriptionUnavailable",
                message = "Complete the first subscription purchase before changing seats."
            });
        }
        var validation = SaasBillingRules.ValidateSeatIncrease(
            overview.Subscription.PurchasedSeats,
            requestedSeats);
        if (!validation.IsValid)
        {
            return Results.BadRequest(new
            {
                error = validation.ErrorCode,
                message = validation.Message
            });
        }
        return null;
    }

    private sealed record CreateBillingCheckoutRequest(int Seats);
    private sealed record ChangeBillingSeatsRequest(int Seats);
}
