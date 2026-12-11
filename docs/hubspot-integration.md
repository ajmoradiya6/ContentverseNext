# HubSpot native governed-document integration

HubSpot is an available CRM integration for surfacing governed Contentverse documents on companies, contacts, deals, and tickets. Contentverse remains the document system of record and governance engine; HubSpot remains the CRM. This phase does not copy document bytes into HubSpot by default.

## Managed OAuth credential

Store this JSON only in the configured secret provider:

```json
{
  "clientId": "HUBSPOT_PUBLIC_APP_CLIENT_ID",
  "clientSecret": "HUBSPOT_PUBLIC_APP_CLIENT_SECRET",
  "refreshToken": "HUBSPOT_INSTALLATION_REFRESH_TOKEN"
}
```

The HubSpot public app must be installed through OAuth and granted the scopes required to create CRM notes and access each enabled target object: companies, contacts, deals, and tickets. Access tokens are refreshed through `/oauth/v3/token`; tokens are never stored in integration settings or browser state.

## Connection settings

- API base URL: `https://api.hubapi.com` by default.
- CRM API version: a versioned value such as `2026-03`.
- Contentverse base URL: the public HTTPS origin used for governed document links.
- HubSpot account ID (`portalId`): routes signed calls from the shared public app to the correct tenant connection.
- App card: exposes governed name, pinned version, workflow status, and an authenticated open action in HubSpot.
- Workflow status synchronization: updates the associated HubSpot note when Contentverse workflow state changes.
- Deal/Ticket automation: optionally starts the document's assigned manual workflow when configured HubSpot properties change.

Only approved HubSpot API hosts are accepted. The Contentverse URL must be public HTTPS and cannot be localhost or a literal IP address.

## Link lifecycle

1. A user searches the live HubSpot CRM from the existing Contentverse document panel and selects a Company, Contact, Deal, or Ticket.
2. Contentverse pins the document version and records the current workflow status.
3. The integration worker refreshes the HubSpot OAuth token and creates a CRM note containing the governed Contentverse link, document/version identifiers, and workflow status.
4. The returned HubSpot note ID is persisted before association, allowing association retries without normally creating a duplicate note.
5. The worker associates the note with the selected CRM record using HubSpot's default association endpoint.
6. Completion or failure is written to the durable link ledger and Contentverse audit trail.

## Native HubSpot app card

The HubSpot developer-platform 2026.03 project is in `integrations/hubspot-app`. Its UI extension calls the signed card endpoint:

`GET /api/integrations/hubspot/card?recordType=Deal&recordId=123`

HubSpot automatically appends the signed `portalId`. Contentverse resolves exactly one active tenant connection for that account, then validates the v3 request signature and five-minute timestamp window using its OAuth client secret. The card source contains no credentials or tenant connection IDs. Before uploading the project, replace the documented host placeholders; see the project README.

## Deal and Ticket workflow triggers

Configure HubSpot to POST `deal.propertyChange` and `ticket.propertyChange` events to:

`POST /api/integrations/hubspot/webhook`

The default internal properties are `dealstage` and `hs_pipeline_stage`. They are tenant-configurable. Contentverse verifies the v3 HMAC signature over the method, complete request URI, raw body, and timestamp, rejects requests outside the replay window, and inserts accepted events into an idempotent durable ledger. The worker starts an assigned manual workflow only for documents already governed and associated with that CRM record.

Webhook bodies are limited to 1 MiB both at the ASP.NET request boundary and by
the streaming application reader. Declared, chunked, or inaccurately declared
oversized bodies are rejected before JSON parsing or HMAC source construction.

Webhook-event completion and retry are tenant-, worker-, attempt-, and
unexpired-lease-bound. If processing outlives its lease, the delayed handler
cannot overwrite the attempt subsequently claimed by another worker.

## Status synchronization

Published links are leased for periodic status checks. When workflow status or the current node changes, Contentverse patches the existing HubSpot note instead of creating a duplicate. Failures are retried independently from initial publication and are audited.

Retries use the shared exponential policy. Exhausted requests move to `NeedsAttention` while preserving the HubSpot note ID, CRM record context, and source document version.

## Database

Migration `0072_hubspot_document_links_postgresql.sql` creates the tenant-scoped link ledger. Migration `0073_hubspot_native_automation_postgresql.sql` adds status-sync scheduling and the idempotent, leased webhook-event ledger.

## Explicitly optional

Copying a completed PDF back into HubSpot Files remains off by default. It should only be enabled after tenant retention, deletion, malware-scanning, duplicate-content, and data-residency policy is selected. The native card and notes do not require that duplicate copy.
