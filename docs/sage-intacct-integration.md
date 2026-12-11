# Sage Intacct approved-bill integration

Contentverse sends workflow-approved supplier invoices to Sage Intacct as submitted AP bills. Customers execute payments in Sage Intacct; Contentverse synchronizes the resulting open, partially paid, paid, reversed, or voided state. No desktop agent or payment initiation is included.

## Prerequisites

- Active Sage Intacct Web Services subscription and developer sender ID.
- The customer company authorizes that sender ID.
- A least-privilege Web Services user can read vendors and GL accounts, create/read AP bills, and access the configured entity/location.
- Managed secret JSON containing `senderId`, `senderPassword`, `userId`, and `userPassword`.

The connection stores the company ID, optional entity ID, required AP posting location, public HTTPS Contentverse URL, synchronization interval, and approved workflow outcomes. Credentials never enter connection settings.

## Runtime behavior

The connector posts XML 3.0 requests to `https://api.intacct.com/ia/xml/xmlgw.phtml`. It queries active vendors and income-statement GL accounts, creates a submitted `APBILL` with a governed Contentverse link and unique external marker, then periodically reads `STATE`, `TOTALDUE`, and transaction total. The marker and document-version uniqueness protect retries from duplicate creation.

Migration `0079_sage_intacct_accounting_postgresql.sql` provides the tenant-scoped durable queue, leases, retry state, external identifiers and payment-status history. Submission and state transitions are audited.

Live validation must cover the customer’s sender authorization, Web Services role, entity/location rules, AP approval configuration, currencies, taxes, dimensions, required custom fields, posting periods and bill numbering.
