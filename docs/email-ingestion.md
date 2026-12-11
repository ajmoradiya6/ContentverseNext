# Microsoft 365 and Gmail ingestion

The mailbox connectors monitor an approved Microsoft 365 folder or Gmail label and send original EML messages and supported file attachments through the normal encrypted Capture pipeline. They do not create documents directly or bypass Document Type, workflow, duplicate, retention, review, or audit controls.

## Connection settings

- `mailbox`: Microsoft 365 mailbox address.
- `folderId`: Graph mail folder ID or well-known name such as `inbox`.
- `captureProfileId`: enabled Capture Profile used for every accepted attachment.
- `intervalMinutes`: schedule from 5 to 10,080 minutes.
- `maximumMessagesPerRun`: 1 to 100 Graph messages per page.
- `includeInlineAttachments`: false by default.

The managed secret reference must resolve to an environment-backed JSON value containing `tenantId`, `clientId`, and `clientSecret`. The Entra application requires administrator-approved Microsoft Graph application permissions appropriate for reading the configured mailbox. Credentials and Graph continuation links are never written to settings, execution items, or audit metadata.

## Runtime behavior

The worker uses Microsoft Graph delta queries, durable continuation cursors, leased polling, exponential retry, five-attempt needs-attention handling, and item-level fingerprints. PDF, JPEG, PNG, and TIFF file attachments up to 64 MB are downloaded from fixed Microsoft HTTPS hosts, encrypted immediately, committed as Email Capture sessions, and queued for Batch Scan Import. Inline images are ignored unless explicitly enabled.

Administrators can test the mailbox, request an immediate run, and inspect delivery activity through the existing Integrations surface. A real tenant credential and mailbox are required for an end-to-end provider test.

Original-message capture preserves the provider's RFC/MIME content as message/rfc822 with an EML
filename. Attachment capture remains independently selectable.

## Gmail / Google Workspace

Gmail connections use a mailbox address and a system or custom label ID such as INBOX. The managed
secret contains clientId, clientSecret, and refreshToken for an OAuth grant with Gmail read-only
access. Initial discovery is paged by label. Later runs use the durable Gmail history ID, recover from an
expired history cursor with an idempotent label scan, and retain the same retry, lease, audit, fingerprint,
Capture Profile, and size controls as Microsoft 365.

Gmail raw messages are RFC 2822/MIME and Microsoft Graph exposes MIME with the message value endpoint,
so EML is the canonical preservation format for both providers. Outlook MSG remains recognized by the
document format catalog for uploaded legacy files, but mailbox ingestion does not synthesize MSG files.
