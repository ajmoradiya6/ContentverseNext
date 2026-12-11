# Adobe Acrobat Sign external signatures

Adobe Acrobat Sign is an available external-signature provider. It uses the same durable, tenant-scoped agreement ledger as DocuSign while preserving provider-specific OAuth, webhook, and REST behavior.

## Managed credential

Store this JSON only in the configured secret provider:

```json
{
  "clientId": "ACROBAT_SIGN_APPLICATION_ID",
  "clientSecret": "ACROBAT_SIGN_CLIENT_SECRET",
  "refreshToken": "ACROBAT_SIGN_REFRESH_TOKEN"
}
```

The integration connection stores only the regional API base URL and status polling interval. The API host must be an HTTPS `adobesign.com` or `echosign.com` host. Request the Acrobat Sign scopes required to create and read agreements, upload transient documents, and read agreement artifacts.

Refresh tokens are exchanged at `{apiBaseUri}/oauth/v2/refresh`. Acrobat Sign refresh tokens must be exercised before their inactivity expiry, which the active polling worker naturally does when agreements are processed.

## Webhook

Configure Acrobat Sign agreement events to use:

```text
GET/POST /api/integrations/adobe-sign/webhook/{connectionId}
```

The endpoint validates `X-AdobeSign-ClientId` against the managed credential and echoes it in the response, as required by Acrobat Sign for URL verification and event acknowledgement. Polling remains authoritative, so temporary webhook delivery failures do not prevent completion processing.
POST bodies are limited to 1 MiB before buffering or parsing.

## Agreement lifecycle

1. A user selects an active Adobe Acrobat Sign connection in the document work panel.
2. Contentverse pins the current governed PDF version, signer order, workflow context, and an idempotent request ID.
   The repository proves the PDF, Workflow instance, and work item belong to that
   same tenant and Document before creating the agreement ledger.
3. The integration worker uploads a transient PDF and creates an `IN_PROCESS` Acrobat Sign agreement.
4. Webhook events and scheduled polling update the local agreement status.
5. When the agreement is signed or approved, the worker downloads the combined signed PDF and audit trail.
6. Contentverse creates a new governed document version, preserves classification metadata, stores the audit trail as evidence, and records the return in the audit trail.

Failed remote operations use the shared exponential retry policy. Exhausted requests move to `NeedsAttention` without losing the source-version or provider identifiers.
The authorized Document list API returns only reader-safe status and immutable
version linkage; signer addresses, messages, managed connection and
provider-envelope identifiers, and detailed errors remain private.
Envelope/request, sent, status, failure, and returned state changes commit with
their value-safe audit records. Repeated status polling is audit-idempotent,
terminal states do not regress, and raw provider response bodies are never logged
or persisted.

## Database

Migration `0071_adobe_acrobat_sign_postgresql.sql` extends the external-signature provider constraint to include `adobe-sign`. Existing DocuSign records and behavior are unchanged.
