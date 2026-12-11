# Power Automate integration

ContentverseNext delivers governed document, Capture, workflow, and task events to a customer-controlled Power Automate **When an HTTP request is received** trigger. The provider uses the existing integration connection registry, execution ledger, retry policy, dead-letter state, audit trail, and activity UI.

## Managed credential

The Power Automate callback URL commonly contains a Shared Access Signature. Store the callback URL and signing material only in the central secret provider:

```json
{
  "webhookUrl": "https://tenant.environment.api.powerplatform.com/.../invoke?...",
  "signatureSecret": "at-least-32-random-characters",
  "actionSecret": "a-separate-at-least-32-character-secret"
}
```

`actionSecret` is optional and falls back to `signatureSecret`, but separate values are recommended. Neither value nor the callback URL is copied into integration settings, API responses, event payloads, or audit metadata.

The API and worker accept callback hosts only from `PowerAutomate:AllowedHosts` and `PowerAutomateWorker:AllowedHosts`. The default current Power Platform callback pattern is `*.api.powerplatform.com`; add exact customer-controlled gateway hosts explicitly when required.

## Signed events

Each event uses a CloudEvents-inspired JSON envelope and these headers:

- `X-Contentverse-Delivery`: unique delivery attempt ID;
- `X-Contentverse-Event`: selected audit event type;
- `X-Contentverse-Timestamp`: Unix timestamp;
- `X-Contentverse-Signature`: `sha256=` followed by HMAC-SHA256 over `timestamp + "." + raw request body`.

Power Automate should reject stale timestamps and compare the signature before processing governed metadata. Contentverse advances its ordered audit cursor only after a successful `2xx` response. Failed delivery stops the page, preserves the last successful cursor, schedules exponential retry, and becomes Needs Attention after the existing terminal threshold. Event IDs provide duplicate suppression across retries.

## Governed actions

Enabled actions use:

```text
POST /api/integrations/power-automate/{tenantId}/{connectionId}/actions/{action}
Authorization: Bearer {actionSecret}
Content-Type: application/json

{"documentId":"DOCUMENT_GUID"}
```

Available actions are:

- `get-document-status`: returns current status, classification, version, and metadata;
- `start-workflow`: starts the document's assigned workflow using the integration service identity;
- `create-document-link`: returns a Contentverse document URL when `contentverseBaseUri` is configured.

Direct document-byte export is intentionally outside this phase. Every accepted or rejected action authentication attempt is audited without recording the supplied secret.
