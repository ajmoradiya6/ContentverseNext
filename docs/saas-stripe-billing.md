# SaaS Stripe billing

Contentverse uses Stripe-hosted Checkout for the initial SaaS subscription.
Purchased seat capacity is updated only by a verified Stripe webhook.

## Local configuration

Set secrets in the terminal that starts `Contentverse.Api`. Do not add them to
`appsettings.json`, source control, browser code, or PostgreSQL.

```powershell
$env:Billing__Stripe__SecretKey='sk_test_...'
$env:Billing__Stripe__WebhookSecret='whsec_...'
```

The local Stripe catalog mapping is:

- Plan: `contentverse-saas`
- Product: `prod_UwMsSUED0TWrXu`
- Price: `price_1TwU8UHzzv0t2w2H1BbXXzd5`
- Unit price: USD 10 per user per month

Catalog mappings are deployment data in `billing_provider_prices`. They are not
hardcoded into application logic or database migrations.

## Local webhook

Install and authenticate the Stripe CLI, then forward sandbox events:

```powershell
stripe login
stripe listen --forward-to http://localhost:5038/api/billing/stripe/webhook
```

Copy the `whsec_...` value printed by `stripe listen` into
`Billing__Stripe__WebhookSecret`, then restart the API.

## Test workflow

1. Sign in as a SaaS tenant administrator.
2. Open `Administration > Subscription & Billing`.
3. Choose the number of users and select `Continue to secure checkout`.
4. In Stripe Checkout use test card `4242 4242 4242 4242`, any future expiry,
   any CVC, and any postal code.
5. After returning to Contentverse, refresh the billing page.
6. Confirm purchased capacity changed under both `Subscription & Billing` and
   `Members & Access`.

The success redirect does not grant seats. The
`customer.subscription.created` or `customer.subscription.updated` webhook is
what updates capacity. Replayed webhook event IDs are ignored.
The webhook accepts at most 1 MiB of UTF-8 payload. The hosting request limit and
streaming application reader both enforce that ceiling before Stripe signature
verification or JSON parsing, including for chunked requests.

## Production requirements

- Store Stripe secrets in the hosting platform secret manager.
- Use an HTTPS webhook endpoint.
- Register only the required subscription and invoice event types.
- Rotate webhook secrets and API keys through controlled deployment.
- Keep Stripe live and test catalog mappings separate by environment.
