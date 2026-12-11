# Document Object Storage

## Decision

The new runtime does not create or read `all.zip`. PostgreSQL stores document, immutable version, artifact, object-integrity, and encryption metadata. Payload bytes are stored behind `IEncryptedObjectStore`.

The first provider is an encrypted filesystem implementation suitable for low-cost Linux and Windows on-premises deployments. S3 and MinIO will implement the same interface; database records and API contracts do not change when the provider changes.

## Legacy Findings

The SQL Server `Storage` table points a room to a shared ImageStore directory. A sampled 24-page document contained:

- `1.vw` through `24.vw`: viewer page payloads.
- `1.tw` through `24.tw`: thumbnails.
- `Pagesinfo.xml`: page metadata.
- `cripjed.txt`: legacy encryption marker.

CVWeb and ContentverseCore download, expand, modify, and recreate the complete archive for many open, annotation, export, and save operations. That amplifies I/O and makes a one-page operation proportional to the complete document size.

## New Model

- `documents`: stable business identity and current-version pointer.
- `document_versions`: immutable version/revision records.
- `document_content_items`: ordered logical files inside a compound document.
- `document_content_item_versions`: immutable versions of one logical file.
- `document_revision_content_items`: immutable snapshot of the item versions visible in a document revision.
- `document_artifacts`: independently addressable originals, pages, thumbnails, annotations, previews, text, redactions, signatures, and page metadata.
- `storage_objects`: object key, plaintext size/hash, ciphertext size, encryption algorithm, key ID, and lifecycle state.
- `storage_locations`: tenant-scoped filesystem or S3-compatible provider registration.

The ownership hierarchy is:

```text
Document
  -> Document revision
  -> Ordered content item (PDF, DOCX, image, email, or other supported file)
  -> Content-item version
  -> Immutable artifact
  -> Encrypted storage object
```

Adding or replacing one file creates one new content-item version and one lightweight
document-revision snapshot. It does not read, rewrite, or re-encrypt the other files.
Copying a document creates new metadata identities while referencing the same immutable
encrypted objects. Cross-room copy remains prohibited by repository policy.

An object key is opaque and contains no original filename:

```text
tenants/{tenant}/documents/{document-id}/versions/{version-id}/objects/{object-id}.cvobj
```

Private reusable signature and initials profiles use the same encrypted provider
with a separate user-owned classification:

```text
tenants/{tenant}/users/{user-id}/signature-profiles/{signature|initials}/{object-id}.cvobj
```

Only the authenticated profile owner can retrieve or apply these assets. Profile
images are never embedded in audit records; audit stores the non-secret SHA-256,
profile kind, workflow task, and target field when a profile is applied.

Original filenames are metadata only. They are validated and never used to choose a physical path.

## Encryption

Objects use chunked AES-256-GCM:

- A new random nonce prefix is generated for every object.
- Every chunk has an independent authentication tag.
- Tenant ID, object key, and chunk number are authenticated as associated data.
- SHA-256 is calculated over plaintext during upload and verified after decryption.
- Files are written to a temporary file, flushed, closed, and atomically renamed.
- Database metadata is committed only after every object write succeeds.
- Failed metadata commits trigger best-effort object cleanup; an orphan reconciler remains required for crash recovery.

The configured master key is never stored in PostgreSQL or application JSON. A tenant-specific key is derived using HMAC-SHA-256. Each object stores only its non-secret key ID, allowing old keys to remain readable during rotation.

Production key sources should be environment-mounted secrets for small on-prem installations and Vault, a cloud KMS, or an HSM-backed provider for SaaS. Do not place keys in property files, container images, source control, logs, or migration reports.

Example environment configuration:

```powershell
$env:Storage__Enabled='true'
$env:Storage__Provider='Filesystem'
$env:Storage__RootPath='D:\ContentverseData\objects'
$env:Storage__CurrentKeyId='customer-key-2026-01'
Set-Item -Path 'Env:Storage__EncryptionKeys__customer-key-2026-01' -Value '<base64-encoded-32-byte-key>'
```

Linux uses the same variables with `export` and a Linux path. Keep the database, object directory, and keys in separate backup/restore procedures. Losing the encryption key makes the corresponding objects unrecoverable.

## API

- `POST /api/documents` creates a document and first immutable version from multipart field `file`.
- `POST /api/documents/{documentId}/content-items` adds a new independently addressable file.
- `GET /api/documents/{documentId}/content-items?documentVersionId=...&take=40&afterOrdinal=...&afterId=...` lists current or historical files with keyset pagination.
- `GET /api/documents/{documentId}/content-items/{contentItemId}/thumbnail?documentVersionId=...` authorizes the same room/document boundary and always returns a revision-keyed 180x112 WebP: a content preview for images, PDF/Word/spreadsheets, video, text/XML/HTML, TIFF, MSG/EML, and ZIP, or a white extension card when content cannot be rendered.
- `GET /api/documents/{documentId}/artifacts/{artifactId}/archive-entries?skip=...&take=...` lists authorized ZIP central-directory metadata without extracting or executing entries.
- `POST /api/documents/{documentId}/versions?contentItemId=...` replaces one selected file with its next immutable version.
- `GET /api/documents/{documentId}?versionId=...` returns a manifest without downloading content.
- `GET /api/documents/{documentId}/artifacts/{artifactId}/content` streams and verifies one artifact.

Thumbnail objects use the same encrypted object-store contract as originals. The
`document_content_thumbnail_artifacts` table links exactly one artifact to an
immutable content-item version and rendering profile. The API reads that stored
artifact first; a cache miss queues a deterministic `GenerateThumbnail` job while
retaining the bounded on-demand response as a user-facing fallback. The document
worker retries transient failures three times, dead-letters repeated failures, and
deletes an encrypted target object whenever its database commit cannot complete.
Tenant administrators monitor this pipeline at Configuration > Thumbnail Processing.
`GET /admin/thumbnail-operations/health` reports tenant-scoped coverage, queue health,
dead letters, recent failures, and encrypted storage bytes. `POST
/admin/thumbnail-operations/backfill` performs an audited, bounded, idempotent scan of
active current files missing the current profile. Backfill jobs use priority 200 while
new uploads and viewer-triggered work use priority 50, so maintenance cannot delay a
user's current document.

Create/version operations require `DocumentManager` or `TenantAdmin`. Reads require an active authenticated user. Repository queries enforce tenant ownership. Create, version, manifest, download, and legacy import operations write audit events.

## Large Compound Documents

The viewer navigator requests at most 40 item metadata records at a time and downloads
only the selected item. A document containing 500 files therefore does not produce 500
blob requests, decryptions, or browser objects during open. The browser keeps a bounded
page of item metadata, supports server-side name filtering, and uses an opaque
ordinal/UUID cursor for stable forward paging.

The current milestone provides the paged navigator, selected-item routing, add-file
operation, independent item versions, copy preservation, visibility-triggered
all-format thumbnail loading, and revision-keyed server/browser caching.
Thumbnail requests read at most 32 MB of source content and always produce small
180x112 WebP responses. Larger, corrupt, and unknown files receive extension cards.
PDFs, Word documents, and TIFF files display their first page; spreadsheets display
their first worksheet; text and email render safe summaries; ZIP reads only its central
directory; and configured FFmpeg generates representative video frames. Licensed
Syncfusion conversions and other renderers pass through a bounded server render gate.
Bulk export must be
implemented as an asynchronous job that streams selected objects directly to an output
archive; it must never materialize every source file in API or browser memory. Persistent
thumbnail artifacts, text extraction, and OCR remain asynchronous worker responsibilities.

## Legacy Import

Always run the importer without `--apply` first:

```powershell
dotnet run --project tools/migration/Contentverse.AllZipImporter -- `
  --archive 'C:\Contentverse\ImageStore\16\all.zip' `
  --tenant customer-tenant `
  --room-id '<new-room-uuid>' `
  --legacy-document-id 'CVRoom1:16' `
  --name 'Imported document'
```

Apply additionally requires `--connection`, `--storage-root`, `--key-id`, and `--key`. The importer creates a deterministic document UUID from tenant, room, and legacy ID. A repeat run reports `AlreadyImported`. It reads ZIP entries as streams and never extracts them into a shared temporary directory.

The legacy `cripjed.txt` marker is reported and skipped. New objects are encrypted independently regardless of the legacy marker.

## Next Provider And Processing Work

1. Implement the S3-compatible provider and test against MinIO.
2. Add orphan reconciliation and storage integrity scanning workers.
3. Add key rotation/re-encryption jobs with resumable checkpoints.
4. Route Leadtools and Syncfusion through artifact capabilities, not archive layouts.
5. Create page/thumbnail/preview artifacts asynchronously and render the first available page before background processing completes.
6. Model annotation changes as new generations that supersede prior annotation artifacts without rewriting page payloads.
7. Add retention/legal-hold-aware deletion and object lifecycle jobs.
