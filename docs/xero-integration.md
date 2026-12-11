# Xero approved-bill integration

## Scope

The Xero connector is a server-side customer accounting integration. Contentverse remains the governed document and approval system; Xero remains the accounting and payment system. No desktop agent is required.

1. A Contentverse document completes a configured approved workflow outcome.
2. An authorized user selects a live Xero supplier/contact and expense account.
3. The durable integration worker creates an authorized `ACCPAY` bill with the Contentverse request marker and governed document URL.
4. The worker periodically reads the Xero invoice and normalizes Draft, Submitted, Authorized, Partially Paid, Paid, Deleted and Voided states into Contentverse history.

Contentverse does not create Xero payments, request `accounting.payments`, or collect banking information.

## Connection model

This phase uses a Xero Custom Connection. Xero Custom Connections are OAuth 2.0 client-credentials integrations connected to exactly one Xero organisation. They are a premium Xero capability outside the free demo-company development path. They avoid rotating refresh tokens and do not require a `xero-tenant-id` request header.

Configure and authorize the Custom Connection with the current granular scopes:

- `accounting.invoices` to create and read accounts-payable invoices
- `accounting.contacts.read` to select suppliers
- `accounting.settings.read` to select expense accounts and confirm the organisation

The managed secret must contain:

```json
{
  "clientId": "XERO_CUSTOM_CONNECTION_CLIENT_ID",
  "clientSecret": "XERO_CUSTOM_CONNECTION_CLIENT_SECRET"
}
```

The connection settings contain only the public HTTPS Contentverse URL, synchronization interval, approved workflow outcomes and Xero line-amount treatment (`Inclusive`, `Exclusive`, or `NoTax`).

## Processing and recovery

Migration `0078_xero_accounting_postgresql.sql` creates `xero_bill_links`, a tenant-scoped, document-version-pinned durable ledger. A unique Contentverse reference plus Xero's idempotency key protects retries from intentional duplicate creation. Creation failures retry with backoff and eventually move to Needs attention. Status-read failures retain the published bill and retry independently. All submission and state changes are auditable.

## API surface

- `GET /api/integrations/xero/references` returns contacts or eligible expense accounts.
- `POST /api/documents/{documentId}/accounting-links/xero` validates approval and queues an authorized Xero bill.
- `GET /api/documents/{documentId}/accounting-links` includes Xero bill and payment-state history.
- The standard integration connection test requests a token and reads the connected Xero organisation.

Live Xero validation should cover organisation permissions, tax configuration, account mapping, lock dates, currencies, invoice numbering and any organisation-specific validation rules.
