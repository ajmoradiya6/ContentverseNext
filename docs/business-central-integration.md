# Microsoft Dynamics 365 Business Central accounting integration

Business Central is a server-side accounting connector. Contentverse owns the governed invoice and approval evidence; Business Central owns the posted purchase invoice and all payment execution. No desktop agent is required.

## Workflow

1. An administrator configures the Microsoft Entra tenant, Business Central environment and company, public Contentverse URL, accepted approval outcomes, and synchronization interval.
2. The managed secret contains an Entra application `clientId` and `clientSecret`. Authentication uses the Business Central `.default` scope with the client-credentials grant.
3. A user selects a live Business Central vendor and posting-enabled G/L account from the existing document work panel.
4. Contentverse accepts the request only when the document workflow is completed with a configured approved final outcome.
5. The worker creates a v2.0 purchase invoice, creates its Account line, adds a Comment line containing the governed Contentverse link and stable request marker, and calls `Microsoft.NAV.post`.
6. Contentverse periodically reads the purchase-invoice status and normalizes Draft/In Review/Open, Paid, Canceled, and Corrective into its accounting ledger.

Contentverse never collects bank details, requests payment-processing permissions, or creates a payment. Failed publication uses the shared exponential retry policy and moves to Needs attention after five attempts. Status-read retries are independent and preserve the posted external invoice ID.

Migration `0076_business_central_accounting_postgresql.sql` creates the tenant-scoped, document-version-pinned ledger, leases, retries, approval evidence, remote identifiers, and normalized status fields.
