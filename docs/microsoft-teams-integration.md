# Microsoft Teams integration

Contentverse Next exposes its existing Documents and My Tasks experiences as Microsoft Teams personal tabs and sends limited workflow cards to one administrator-approved Teams Workflow destination. It does not introduce a separate visual language or desktop agent.

## Connection

The connection stores a Team ID, channel ID, public HTTPS Contentverse URL, selected workflow event types, delivery interval, and batch limit. The managed secret contains `tenantId`, `clientId`, `clientSecret`, and `workflowWebhookUrl`.

Microsoft Graph application authentication is used only for read-only Team/channel discovery and connection validation. Normal channel-message creation through Graph requires delegated permissions; app-only posting is reserved for migration. Outbound notifications therefore use the supported Teams Workflow webhook selected by the administrator.

## Data boundary

Cards contain only a Contentverse deep link, a generic workflow activity label, and timestamp. They never contain document bytes, document names, metadata values, extracted text, comments, credentials, or task decisions. Opening the link still requires Contentverse authentication, tenant membership, room access, and document permission.

## Delivery behavior

The integration reuses the durable integration execution ledger, leased connection scheduling, audit cursor, item idempotency, retry backoff, and needs-attention behavior. A user can also explicitly queue a governed document link from the existing document Work panel. Automatic events are limited to the configured workflow event set.

No database migration is required because Teams uses the existing integration registry, execution ledger, and audit trail.
