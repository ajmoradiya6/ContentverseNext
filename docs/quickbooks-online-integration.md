# QuickBooks Online approved-bill integration

## Recovery safety increment (2026-09-10)

The first submission carries a stable `requestid` based on the bill-link ID. Subsequent publication
attempts only search for the existing bill; they do not repeat creation. One bounded query inspects
up to 1,000 bills for the exact stored Contentverse marker, vendor, amount, date and invoice number.
Missing/ambiguous matches require review, never imply that it is safe to create another bill.
Missing monetary fields no longer imply Paid. A connection updated after the request was created
is conservatively rejected until its company binding can be reviewed.

This is not cancellation, automatic payment, or full provider reconciliation. Existing accounting
links expose `QuickBooksResultUncertain` / `QuickBooksBillResultUncertain` errors when review is
needed. OAuth token rotation, recovery controls and real sandbox verification remain pending.
The existing REST request/response shapes are unchanged. No database migration is needed.

Intuit reference: [Request IDs for idempotent operations](https://developer.intuit.com/app/developer/qbo/docs/learn/learn-basic-field-definitions#request-id).

QuickBooks Online is a server-side accounting integration. Contentverse remains the governed document and approval system; QuickBooks remains the accounting and payment system. No desktop agent is required.

## Scope

- An active connection uses OAuth 2.0 with only `com.intuit.quickbooks.accounting`.
- A completed Contentverse workflow with a configured approved final outcome is mandatory.
- The user selects a live QuickBooks vendor and expense account, then supplies invoice number, amount, dates, and an optional memo.
- The durable worker creates a QuickBooks `Bill` with a governed Contentverse link and records its QuickBooks ID and sync token.
- The worker periodically reads the bill and normalizes its balance as Open, Partially paid, Paid, or Voided.
- Contentverse does not request `com.intuit.quickbooks.payment`, collect bank/card details, or execute a payment.

The managed secret contains `clientId`, `clientSecret`, and `refreshToken`. An optional `webhookVerifierToken` is reserved for webhook acceleration. Polling remains the authoritative reconciliation path.

Migration `0075_quickbooks_online_accounting_postgresql.sql` creates the tenant-scoped, version-pinned ledger with idempotency, leases, retries, status history fields, and external identifiers.

## Configuration

Choose production or sandbox, enter the numeric QuickBooks company (`realmId`), public HTTPS Contentverse URL, synchronization interval, and accepted workflow outcomes. The public URL is inserted into the Bill private note; document bytes remain governed in Contentverse.

Failed submissions retry with the shared exponential policy and move to Needs attention after five attempts. Status-read failures retain the published bill and retry independently.
