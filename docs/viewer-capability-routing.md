# Viewer Capability Routing

## Product Behavior

Users request Contentverse operations such as view, annotate, redact, split, print, or export. They do not select a vendor viewer.

The routing service selects a provider from the operation, artifact media type, file extension, tenant/room configuration, provider availability, and paid entitlement:

- Syncfusion is preferred for lightweight PDF and supported Office operations.
- Leadtools is selected for broad-format documents, legacy page artifacts, comparison, and security-sensitive redaction behavior.
- Unsupported lightweight operations may fall back to Leadtools when capability fallback is enabled.
- Redaction and unlock-redaction fail closed. They are never downgraded to a provider without equivalent behavior.

Provider names do not appear in license features. Licenses contain product capabilities such as `viewer.annotations`, `viewer.redaction`, `viewer.export`, and `viewer.digital-signature`.

## Routing Order

1. Resolve the active user and tenant-scoped document manifest.
2. Select the requested or current original/page artifact.
3. Check the product entitlement before considering a provider.
4. Resolve room/tenant/deployment configuration.
5. Match provider capability against operation and format.
6. Persist the routing decision.
7. Append the compliance audit event.
8. Return the provider-neutral decision to the web client.

Every decision stores document/version/artifact IDs, operation, format, required feature, selected provider, reason, actor, and timestamp. It does not store document content.

## Endpoint

```http
POST /api/documents/{documentId}/viewer-route
Content-Type: application/json

{
  "operation": "View",
  "versionId": null,
  "artifactId": null,
  "deploymentId": null
}
```

An entitled operation returns `200`. A missing paid feature or unavailable secure provider returns `403` with a reason code.

## Configuration

- `viewer.pdf-mode`: `Automatic`, `Lightweight`, or `BroadFormat`.
- `viewer.office-mode`: `Automatic`, `Lightweight`, or `BroadFormat`.
- `viewer.default-engine`: compatibility default used for other formats.
- `viewer.automatic-engine-selection`: enables operation/format-based selection.
- `viewer.providers.leadtools-enabled`: deployment availability of the broad-format adapter.
- `viewer.providers.syncfusion-enabled`: deployment availability of the lightweight adapter.
- `viewer.capability-fallback-enabled`: allows semantics-preserving fallback.

Provider availability is configuration, not licensing. A customer may own a capability while a deployment provider is temporarily unavailable; the route must then fail clearly rather than bypass licensing or security.

## Worker Lifecycle

Document, PDF, Office, text-extraction, and batch-scanning workers now use the shared durable queue loop:

- Atomic dequeue with `FOR UPDATE SKIP LOCKED`.
- Five-minute processing lease.
- Expired leases are reclaimable after a worker crash.
- Attempt count increments on every lease.
- Processor exceptions become structured failed results.
- Completion clears the lease and records output/error data.
- Completion appends a compliance audit event.

The current processors remain explicit `NoOpDocumentJobProcessor` adapters. They mark jobs `Failed` with `ProcessorNotConfigured`; they never claim successful conversion.

## Vendor Adapter Boundary

The next adapter implementation must:

1. Resolve the source artifact through the tenant-scoped repository.
2. Stream and verify decrypted bytes from `IEncryptedObjectStore` into a private working directory or provider stream.
3. Invoke Leadtools or Syncfusion through a provider-specific implementation of `IDocumentJobProcessor`.
4. Store every output as a new encrypted object and document artifact.
5. Commit output metadata before returning success.
6. Delete private temporary files in `finally` blocks.
7. Emit timing, provider, operation, page count, and output-size metrics without filenames or content.

Leadtools XML can be accepted at the adapter boundary during migration, but the canonical annotation model should remain provider-neutral. XML is an import/export representation, not the database contract.
