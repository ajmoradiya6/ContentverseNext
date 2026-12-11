# Capture and scanning foundation

## Deployment model

The capture backend is platform-independent and is intended to run on Linux with the rest of the Contentverse API and workers. Scanner drivers stay at the edge:

- `Contentverse.Api` runs the capture-profile, session, and agent-ingestion endpoints.
- PostgreSQL stores profiles, immutable session policy snapshots, page manifests, state, and health counters.
- The configured encrypted object store holds staged page payloads.
- `Contentverse.Worker.BatchScanning` converts a queued session into a normal governed Contentverse document.
- A small capture agent runs near the scanner. Hardware integrations implement `IScannerAdapter`; Windows WIA/TWAIN, macOS Image Capture, Linux SANE, network-scanner, watched-folder, and MFP connectors do not change the server contract.

The first working agent adapter imports an ordered folder of JPEG, PNG, TIFF, or PDF files. This is cross-platform and also provides the connector used by watched folders and external scanning software. Native hardware adapters can be packaged separately for their operating system.

## Governed document flow

1. An administrator saves a capture profile with its destination room/folder, Document Type, optional workflow, default metadata, scanner settings, naming pattern, and confidence threshold.
2. An authorized user starts a capture session. The server freezes the Document Type row version and exact workflow version, then returns a one-time high-entropy agent token.
3. The agent uploads numbered pages. The server encrypts each page before storage and commits an idempotent ordinal/SHA-256 manifest.
4. The agent completes the session with the expected page count. The server rejects gaps or mismatches and enqueues `BatchScanImport`.
5. The batch worker claims the session, revalidates format policy, metadata, Document Type integrity, workflow assignment, and ordered pages, then calls the existing `DocumentContentService`.
6. The existing document service writes immutable encrypted artifacts and commits document metadata. The worker then records audit events and starts the frozen workflow.

When capture automation is enabled, the worker runs Tesseract against JPEG, PNG, and TIFF pages before step 5 completes. It stores the originals unchanged and adds a searchable PDF plus extracted UTF-8 text as derived artifacts. Word-level OCR confidence is compared with the threshold frozen into the session. High-confidence batches continue without user interaction; low-confidence batches enter `NeedsReview` before any document is created.

OCR text is also inspected for an exact `CV-SEPARATOR` line. A separator closes the previous candidate and starts the next; the separator page is never included in either document. Candidate page lists, confidence, separator ordinal, directives, status, and resulting document ID are persisted before document creation. This makes multi-document finalization recoverable and idempotent per candidate.

A separator can contain deterministic directives:

```text
CV-SEPARATOR
DocumentType=Invoice
Profile=AccountsPayable
```

The current phase validates `DocumentType` against the profile's frozen Document Type. A mismatch goes to review instead of silently changing governance. `Profile` and other key/value directives are persisted for later routing rules but do not currently override the active session.

### Fixed-page document boundaries

Capture Profiles can set `contentverse.fixedPagesPerDocument` from 1 through 1,000 when every document in a batch has a known page count. A value of `0` or an omitted setting keeps automatic boundaries. Blank-page exclusion runs first, and the worker then creates one candidate for every configured number of included pages. Manual workstation groups and the folder-import single-document rule take precedence over fixed-page batching. Barcode separators and fixed-page batching are mutually exclusive so a profile never has two competing automatic boundary rules.

`contentverse.requireCompleteFixedBatch` defaults to `true`. If the final candidate is short, its proposed pages are persisted and the session enters `NeedsReview` with `IncompleteFixedPageBatch`. The reviewer can confirm the proposed documents, complete or correct index fields, and approve the partial final document through the normal exception workflow. Approval requeues the same session with its durable review flag, preventing another incomplete-batch loop. Setting the option to `false` accepts the partial final candidate automatically. All candidates still use the frozen Document Type, destination routing, metadata validation, immutable storage, workflow, and audit pipeline.

### Blank-page document boundaries

Profiles can enable `contentverse.blankPageSeparators` for batches that place a blank sheet between documents. The existing blank-page detector uses `contentverse.blankPageInkThresholdPercent`; every reliably blank source page closes the current candidate, is excluded from document content, and becomes the separator evidence for the following candidate. Consecutive blank sheets produce one boundary, using the last sheet before the next content page. Blank separation automatically requires blank-page removal and is mutually exclusive with fixed-page and barcode separation.

Manual workstation groups and folder-import single-document grouping remain authoritative. A blank page inside a multi-page PDF is not used as a boundary because the immutable PDF source cannot safely be divided at that rendered subpage; use individual page images or split the PDF upstream when blank sheets define documents. Candidate persistence, review, metadata validation, routing, document creation, workflow, and audit behavior are unchanged.

## Index-field extraction

The Document Type selected before scanning is the extraction schema. The worker never invents field keys and never asks OCR to choose the Document Type. For each non-retired field, the local extractor searches OCR lines for an exact configured label or field key followed by `:` or `=`. Examples are `Invoice Number: INV-10458` and `totalAmount=$4,250.00`.

Extraction supports text, multiline text, number, currency, date, date/time, checkbox, select, multi-select, email, and user fields. Auto-sequence fields remain owned by the normal document repository. Values are canonicalized by type and then passed through `DocumentMetadataValueValidator`; required fields, select options, email syntax, and all existing metadata constraints therefore remain authoritative.

Value precedence is deterministic:

1. reviewer correction;
2. Capture Profile default;
3. OCR label/value proposal;
4. Document Type default applied by the existing validator.

Every OCR proposal records field key, canonical JSON value, confidence, page ordinal, source, evidence, and conversion error. Evidence for sensitive fields is redacted. Candidate extraction values and results are persisted before review or document creation. Missing required fields, invalid conversions, low OCR confidence, or low field confidence enter `NeedsReview`.

The extraction service is behind `ICaptureFieldExtractionProcessor`. The included implementation is deterministic and local. A self-hosted or external AI implementation can replace it later, but it must return the same proposals and still pass through the existing validator.

This deliberately reuses the normal document-creation path. Capture cannot bypass storage encryption, tenant isolation, room access, Document Type validation, workflow versioning, format policy, or audit history.

## Batch manifest intake

The Capture & Scan page accepts a Contentverse batch manifest as a third intake mode. Schema `1.0`
contains a stable batch ID and up to 10,000 document records per partition. Each record supplies an
external ID, document name, optional Document Type identifier, authoritative index-field values, and
one or more safe relative file paths. Absolute paths and path traversal are rejected.

The browser first validates the manifest and then asks the operator to select the source folder. Files
are matched locally by relative path before any upload. Each record becomes its own durable capture
session and retains `contentverse.sourceBatchId` and `contentverse.externalDocumentId` in the immutable
session settings. Manifest metadata enters through the existing explicit source-metadata contract, so it
has precedence over folder mappings and OCR but still passes Document Type validation.

JSON manifests may contain the document array shown in `sampleTest/batch-manifest-cv-reports.json`.
For large partitions, `.jsonl` and `.ndjson` files are read as a stream: the first non-empty line is a
`recordType: "batch"` header and every following line is one optional `recordType: "document"` record.
The same 10,000-document and 10,000-file governance limits apply without loading the raw manifest text
into browser memory. A streaming example is available at `sampleTest/batch-manifest-cv-reports.jsonl`.

Each record can identify its own Document Type by ID, type code, or name. Quick Scan resolves and previews
every type before upload, then freezes an item-specific configuration snapshot and validates its index
fields against that type. Type-specific workflow, default metadata, and destination-pattern settings are
cleared when a record differs from Quick Scan's fallback type, so an unrelated rule cannot leak across
types. Saved profiles remain single-type by design; the UI directs mixed batches to Quick Scan. Valid
records then use the normal encrypted staging, deduplication, capture worker, destination routing,
document service, workflow, and audit path.

Larger jobs should be partitioned into multiple manifests. Every accepted partition now creates a durable
`capture_manifest_batches` parent and one `capture_manifest_items` row per document. Items link one-to-one
to normal capture sessions; batch status and counters are derived from those authoritative sessions. The
Processing Jobs page lists parent batches, expands their individual documents, survives refresh, and opens
the linked capture session. Re-submitting an interrupted manifest skips already-linked records and continues
only the remaining items.

Manifest file records may use a local `path` or an HTTPS `uri` with `fileName`, `mediaType`, and optional
SHA-256. Remote content is fetched by the API without redirect following, only from explicitly allowlisted
public hosts, with a required bounded content length. Signed query parameters are never copied to batch,
session, audit, or processing records. Configure this opt-in boundary with:

```json
{
  "CaptureRemoteImport": {
    "Enabled": true,
    "AllowedHosts": ["objects.example.com", "*.blob.core.windows.net"]
  }
}
```

S3, Azure Blob, Google Cloud Storage, Box, or SharePoint can provide short-lived HTTPS download URLs from
an integration service. Contentverse resolves each reference into its own encrypted staging object before
the existing OCR, index validation, routing, workflow, and document-creation pipeline begins.

Browser uploads of 8 MB or larger automatically use durable 4 MB checkpoints. Each chunk is encrypted in
object storage and recorded in PostgreSQL; retrying the same page continues from the server-reported byte
offset. Completion streams decrypted chunks directly into one new encrypted capture-page object without a
plaintext temporary file. The normal 64 MB per-page policy remains authoritative. Terminal-session staging
cleanup deletes incomplete chunk objects as well as committed page staging.

## HTTP surface

Authenticated application endpoints:

- `GET /admin/capture/profiles`
- `POST /admin/capture/profiles`
- `GET /admin/capture/health`
- `GET /admin/capture/exceptions`
- `POST /admin/capture/exceptions/{sessionId}/approve`
- `POST /admin/capture/exceptions/{sessionId}/resolve`
- `POST /api/capture/sessions`
- `GET /api/capture/sessions/{sessionId}`
- `GET /api/capture/sessions/{sessionId}/candidates`

Agent-token endpoints:

- `GET /api/capture-agent/sessions/{sessionId}`
- `PUT /api/capture-agent/sessions/{sessionId}/pages/{ordinal}`
- `POST /api/capture-agent/sessions/{sessionId}/complete`

The token is returned only when the session is created. Only its SHA-256 hash is persisted. Sessions expire after 30 minutes, page ordinals are limited to 1–10,000, and each page is limited to 64 MiB.

## Capture user interface

The web application exposes **Capture & Scan** at `/capture` for document managers. It provides:

- a starter Capture Profile form bound to the active room and its available Document Types;
- numerically ordered multi-file intake for JPEG, PNG, TIFF, and PDF pages;
- upload progress followed by automatic session-status polling;
- capture health totals and a low-confidence exception queue;
- detected-document, separator-removal, confidence, and extracted-metadata previews;
- approval that requeues the same governed capture session instead of creating documents through a separate UI path.

The browser intake is designed for pages already produced by scanning software, network MFPs, mobile capture, or watched folders. Browsers do not provide a portable direct WIA/TWAIN/SANE hardware API. Direct scanner buttons therefore remain the responsibility of the signed local capture agent, while browser and native adapters use the same session, page-ingestion, and completion endpoints.

Approving an exception records the reviewing user, sets a durable approval flag, and queues the session at higher priority. The approval prevents a low-confidence batch from looping back into the exception queue, but all normal Document Type, storage, metadata, and workflow validations still run.

`resolve` accepts candidate-level metadata corrections, validates the merged extracted/corrected values against the frozen Document Type, stores only the reviewer overrides, records an audit event, and requeues the session. Metadata values use the existing `ValueJson` representation:

```json
{
  "candidates": [
    {
      "candidateOrdinal": 1,
      "metadata": {
        "vendorName": "\"ABC Supplies\"",
        "invoiceNumber": "\"INV-10458\"",
        "invoiceDate": "\"2026-08-01\"",
        "totalAmount": "4250.00"
      }
    }
  ]
}
```

## Running the folder agent

After creating a session, run:

```text
dotnet run --project src/Contentverse.Capture.Agent -- \
  --api https://contentverse.example \
  --session <session-guid> \
  --token <agent-token> \
  --input <folder-containing-numbered-pages>
```

Name files with zero-padded sequence numbers (`000001.tif`, `000002.tif`, and so on) because the folder adapter uses case-insensitive filename order.

### Source-system metadata sidecars

One-time folder imports and enrolled watched folders accept flat JSON, XML, or CSV metadata sidecars. This supports scanner software, ERP exports, migration tools, and MFP workflows without re-keying values:

- Folder grouping: put `metadata.json`, `metadata.xml`, or `metadata.csv` in the document folder.
- File grouping: use the page file's base name, for example `INV-10458.pdf` with `INV-10458.json`.
- JSON contains one flat object; XML contains one root with plain-text child elements; CSV contains one header row and one data row.
- Sidecars are limited to 1 MB and 100 fields. Nested structures, duplicate fields, unknown Document Type fields, and invalid typed values stop intake and surface a clear error.
- Precedence is reviewer correction, sidecar metadata, folder-path mapping, profile defaults, then OCR. The API canonicalizes sidecar values through the active Document Type validator before session creation. With mixed Document Type classification, only fields common to every eligible type with the same field type are accepted.

Sidecar files are not ingested as document pages. Watched-folder stability signatures include them, so the agent waits until both pages and metadata stop changing before upload, then moves the sidecar with the processed or failed source batch.

### Durable duplicate protection and retry

After a watched-folder batch is stable, the Capture Agent calculates a SHA-256 source fingerprint from its normalized relative path, ordered page names and contents, and sidecar names and contents. The API persists that identity on the governed capture session under a tenant-and-profile uniqueness boundary. It does not rely on a workstation-local history file for correctness.

If an agent stops after creating or partially uploading an open session, the next attempt receives the same session with a rotated short-lived token. Page ordinal and SHA-256 idempotency then resumes the existing manifest. If the matching session is already queued, processing, awaiting review, or completed, the API acknowledges the duplicate without accepting another upload or creating another document; the agent moves the source to the processed folder. Failed and expired attempts remain eligible for an explicit retry as a new session. Duplicate suppression is recorded in the audit trail using only the source fingerprint, profile/watch identifiers, relative path, and operational state.

This behavior survives agent restarts, local-state loss, reinstallations, and moving an enrollment to another workstation. Changing page content, sidecar content, ordered filenames, or the source relative path produces a new identity and therefore a new governed ingestion.

One-time browser folder imports receive the same protection after upload. The API derives their identity from the committed encrypted-page manifest (ordered filename, byte size, plaintext SHA-256), selected-page order, rotation and manual document grouping, normalized relative path, and effective source/profile metadata. Derivation happens from already committed manifests, so the browser does not read or hash a large batch twice. A transaction-scoped PostgreSQL lock guarantees that simultaneous matching imports have one owner. Later matches finish as `Duplicate`, link to the owning session, skip the document job, appear clearly in the current-session UI, and enter normal failed/duplicate staging-retention cleanup.

## Windows one-click scanner agent

The local agent includes a Windows Image Acquisition (WIA) adapter. It discovers connected WIA scanners, applies the Capture Profile's DPI, color mode, feeder, and duplex defaults, scans directly to ordered JPEG pages, uploads each page with the session's short-lived agent token, and completes the same governed capture session used by folder and browser intake.

Install and register the local development agent for the current Windows user:

```powershell
.\ops\local\Install-LocalCaptureAgent.ps1
```

The script publishes the agent into `.local/capture-agent`, persists only the API base URL and optional preferred scanner ID under the user's local application data, and registers the `contentverse-capture://` protocol under `HKCU`. Session tokens are never persisted. The **Scan from connected scanner** button creates an open session and launches the registered agent; the web page then monitors normal session progress.

Useful diagnostics:

```powershell
.\.local\capture-agent\Contentverse.Capture.Agent.exe --list-scanners
.\ops\local\Install-LocalCaptureAgent.ps1 -PreferredDeviceId '<WIA device ID>'
```

WIA is isolated to the Windows edge agent. The API, PostgreSQL repository, object storage, Tesseract worker, and document-creation services remain platform-independent and can continue running on Linux. Other native adapters can implement `IScannerAdapter` without changing the server contract.

## Linux backend configuration

Run the API and batch worker with the same PostgreSQL connection, storage provider, encryption key ID, and encryption key material. Apply `database/migrations/0042_capture_foundation_postgresql.sql` before enabling capture. Storage secrets remain environment/secret-store values; do not put agent tokens or encryption keys in profile settings.

The worker can run as a Linux systemd service or container. Scale it horizontally through the existing PostgreSQL job-lease model; session claiming prevents two workers from finalizing the same session.

### OCR configuration

Install Tesseract in the Linux worker image (for example, the distribution's `tesseract-ocr` package and required language packs), then configure:

```json
{
  "CaptureAutomation": {
    "Enabled": true,
    "TesseractPath": "tesseract",
    "Language": "eng",
    "TimeoutSeconds": 600,
    "MaximumOutputBytes": 16777216
  }
}
```

Use environment variables such as `CaptureAutomation__Enabled=true` in containers. The worker starts Tesseract directly without a shell, applies a bounded timeout, terminates the process tree on timeout, caps diagnostic output at 64 KiB, and caps captured OCR text at the configured 64 KiB–64 MiB `MaximumOutputBytes` range. If automation is enabled but Tesseract is unavailable, normal job retry/dead-letter behavior applies.

For local Windows development, install Tesseract and restart the worker with:

```powershell
.\ops\local\Start-LocalBatchScanningWorker.ps1 -Restart
```

The script discovers `tesseract` from `PATH` or the standard Program Files installation, enables capture automation only for the child worker process, and defaults to the English language pack. `-TesseractPath` and `-OcrLanguage` can override those values. Production defaults remain disabled until the Linux worker image explicitly provides Tesseract and enables the feature through environment or secret-managed deployment configuration.

Scanner JSON/XML/CSV sidecars, Capture Agent settings, and the transient
watched-folder completion checkpoint are each limited to 1 MiB while reading, not
only by an earlier file-length observation. The agent rotates its local diagnostic
log at 5 MiB and retains one previous segment, preventing unattended workstation
logging from growing without bound.

### PDF input OCR

The batch worker can rasterize PDF input with Poppler `pdftoppm` before image cleanup and Tesseract OCR. Rasterization is temporary and bounded by DPI, maximum image dimension, page count, total rendered bytes, process timeout, and 64 KiB stdout/stderr capture limits. The original uploaded PDF remains the authoritative `Original` artifact; rendered PNG pages and the searchable PDF are derived working/preview artifacts only.

Configure Linux/container workers with:

```json
{
  "CapturePdfRasterization": {
    "Enabled": true,
    "ExecutablePath": "pdftoppm",
    "Dpi": 300,
    "MaximumDimensionPixels": 4096,
    "MaximumPages": 500,
    "MaximumRenderedBytes": 1073741824,
    "TimeoutSeconds": 600
  }
}
```

Install the distribution's Poppler utilities package in the worker image. Local Windows startup discovers Poppler or accepts `-PdfRasterizerPath`. OCR text and confidence from every rendered PDF page are aggregated back to the original capture item, preserving existing candidate, routing, and document-creation identity. A separator inside a multi-page immutable PDF is intentionally not used to split that source file; split PDFs upstream or use file/folder grouping when each PDF must become a separate document.

## Staging retention and reconciliation

The batch worker also runs a lease-safe staging maintenance service. It changes abandoned `Open` sessions to `Expired` after their secure token expires and later deletes temporary encrypted capture-page objects for terminal sessions. Completed repository documents and their immutable artifacts are never cleanup targets.

```json
{
  "CaptureStagingCleanup": {
    "Enabled": true,
    "SweepIntervalMinutes": 5,
    "CompletedRetentionHours": 24,
    "FailedRetentionDays": 7,
    "LeaseMinutes": 30,
    "BatchSize": 25
  }
}
```

Completed staging is retained briefly for operational diagnosis; failed and expired staging is retained longer for troubleshooting. `NeedsReview`, `Queued`, and `Processing` sessions are never cleaned. Claims use PostgreSQL row locking, `SKIP LOCKED`, and expiring leases so multiple workers can sweep safely. Object deletion is idempotent: after a crash, another worker can repeat deletion before atomically marking the page manifests and session cleanup complete.

Cleanup retains session/page manifests, original filenames, content hashes, sizes, lifecycle state, completed document references, and audit history. Audit actions record session expiry and successful staging cleanup without copying document content or index-field values into audit metadata.

### Capture operations health

The Capture & Scan page reads tenant-scoped health aggregates from `/admin/capture/health`. Normal retained staging is shown separately from actionable faults. Administrators can see retained staging object count/bytes and oldest age, cleanup failures and active leases, processing sessions unchanged for more than two hours, overdue open intake, watched-folder errors, and historical expired-session count. The panel reports healthy only when cleanup failures, stale processing, overdue intake, and watch errors are all zero.

### Automatic health alerts

The batch-scanning worker evaluates capture health every five minutes. A transition from healthy to unhealthy raises one tenant-scoped alert; a changed issue fingerprint raises an update, unchanged issues produce at most one reminder every six hours, and returning to zero actionable issues produces one recovery notice. Persisted generation numbers and notification idempotency keys suppress duplicates across worker restarts and competing workers.

Alert state is visible in the Capture & Scan health panel and every transition is audited. Email is queued through the normal notification pipeline for active SaaS tenant administrators. On-premises deployments without SaaS membership recipients retain the in-application state and audit record and can route those records through their normal monitoring integration. Alert messages include only operational counts—never document names, filenames, OCR text, or index-field values. Delivery still requires the notification worker and an applicable email profile.

Defaults can be changed under `CaptureHealthAlerts`: `Enabled`, `EvaluationIntervalMinutes`, `ReminderHours`, `BatchSize`, and `MaxEmailAttempts`. Disabling alerts does not disable capture processing or the health endpoint.

These aggregates come directly from PostgreSQL session, page, cleanup-lease, and watch-enrollment state. They contain counts, byte totals, and timestamps only; filenames, object keys, OCR text, and index values are not exposed in health results.

## Quick Scan and saved profiles

The intake UI supports two explicit configuration modes. **Quick Scan** exposes the full destination, Document Type, workflow, naming, confidence, page-processing, and folder-import settings for one scan without adding a reusable profile to the user's list. **Saved Profile** preserves the existing named, editable profile workflow. In both cases the server validates room, folder, Document Type, workflow, metadata, and routing access before it creates the session, and the session stores the same immutable governed snapshot. Later changes therefore cannot alter an in-flight or historical capture.

## Active processing detail

`GET /admin/capture/active` returns the tenant's `Open`, `Queued`, and `Processing` sessions together with durable processing progress. The worker records preparation, page filename, OCR, separation, candidate classification, index extraction, validation, document creation, review, completion, retry, and failure stages in `capture_processing_progress`. The Processing Jobs page polls this endpoint, displays every active item in a searchable table, and lets an operator open any row as the current Capture & Scan session. The Capture & Scan in-progress metric links to this filtered operations view. Progress survives refresh and is shared across authorized capture managers.

## Capture Inbox

Capture Inbox separates acquisition from indexing without adding another document-creation path. Scanner pages, local uploads, folder imports, cloud objects, and manifest-referenced files are stored in the same encrypted Capture staging used by immediate automation. A user can choose **Keep in Capture Inbox** during file, folder, cloud, or manifest intake, or choose **Save to Capture Inbox** from the connected-scanner workstation. The session remains `Open`, acquisition is marked complete, and its frozen Capture configuration remains authoritative.

Connected-scanner workstation decisions are durable in Inbox: included pages, ordering, rotation, removals, and manual document boundaries are stored as the governed page plan and reused when indexing starts.

`GET /admin/capture/inbox` exposes tenant-scoped staged sessions and bounded page metadata to authorized document managers. It includes source, Capture Profile, filenames, page counts, byte totals, user, readiness, and retention deadline; it never returns object-store keys or encryption material. The Capture Inbox page supports search, multi-selection, opening a session, sending one or more ready acquisitions through the existing `/api/capture/sessions/{id}/complete` endpoint, and audited discard. Sending to indexing therefore performs the same duplicate check, page-plan validation, OCR, classification, index extraction, routing, workflow start, exception handling, and final document creation as immediate capture.

Inbox retention defaults to 30 days and is configurable from `CaptureInbox:RetentionDays` between 1 and 365 days. Discard marks an open acquisition terminal with the audited `CaptureInboxDiscarded` reason; the existing staging-cleanup worker removes its encrypted temporary objects according to failed/expired retention policy. Final repository documents and immutable originals remain outside Inbox cleanup.

## Automation roadmap

The implemented slices remove manual upload, ordering, separator-based splitting, separator removal, document creation, metadata defaults, workflow start, image OCR, searchable-PDF generation, and routine confidence decisions. Further high-volume automation remains behind the same session contract:

- image cleanup, blank-page removal, rotation, deskew, and barcode/patch-sheet formats beyond the OCR separator token;
- PDF/A conformance validation and optional archival normalization;
- Document Type classification and metadata extraction with confidence per field;
- exception queues for only low-confidence or policy-conflicting batches;
- external alert delivery and telemetry export for capture health thresholds;
- signed installer and automatic update packaging for the implemented Windows WIA adapter;
- optional TWAIN and Linux SANE adapter packages behind the same `IScannerAdapter` contract.

Those processors must produce proposed results and confidence evidence. They must not weaken the frozen session snapshot or create documents through a separate persistence path.

## Cloud Import Center

Cloud Import Center provides one intake surface for native Google Drive and provider-neutral Object Catalog connectors for S3, Azure Blob Storage, Google Cloud Storage, SharePoint, Box, SFTP, and other systems. Contentverse does not receive provider credentials in the browser.

For Google Drive, choose `Google Drive`, provide `root` or a My Drive/shared-drive folder ID, and reference a managed secret containing `clientId`, `clientSecret`, and `refreshToken`. The API exchanges the refresh token server-side, tests and browses the folder through Drive API v3, and never returns an access token to the browser. Scheduled and Run now intake download eligible PDF, JPEG, PNG, and TIFF blobs with `files.get?alt=media`, then use the existing encrypted Capture pipeline, duplicate fingerprinting, retry policy, execution history, and audit trail. The OAuth grant must include a Drive scope that permits file-content reads.

Object Catalog connectors register an approved HTTPS catalog endpoint and reference a centrally managed secret. The API resolves the secret server-side, browses object metadata, validates every signed download URL, and hands selected objects to the existing Capture manifest pipeline.

The catalog endpoint receives `prefix`, `cursor`, and `limit` query parameters and returns:

```json
{
  "items": [{
    "key": "finance/2026/report-001.pdf",
    "name": "report-001.pdf",
    "sizeBytes": 248121,
    "mediaType": "application/pdf",
    "updatedAt": "2026-08-05T12:00:00Z",
    "downloadUri": "https://approved-download.example.com/signed/report-001.pdf",
    "sha256": "optional-64-character-hexadecimal-digest"
  }],
  "nextCursor": null
}
```

Enable the feature and allow both catalog and signed-download hosts with configuration such as:

```json
{
  "CloudImport": {
    "Enabled": true,
    "AllowedHosts": ["catalog.example.com", "*.approved-download.example.com"]
  }
}
```

Only HTTPS URLs without embedded credentials or fragments are accepted. Host allowlists, response limits, supported media types, the 64 MB per-file limit, Capture's DNS/private-network defenses, normal encryption, Document Type validation, routing, duplicate suppression, audit, and exception handling remain authoritative. Signed URLs exist only in the short-lived intake manifest and are not copied into connector records or audit metadata.

Connector profiles and polling schedules are durable in PostgreSQL. The current milestone supports manual browse, selection, and Capture handoff. Schedule execution is intentionally reserved for the cloud-import worker milestone; saving an enabled schedule does not create documents until that worker is deployed.


## Automatic Qwen capture processing

Select **Automatic AI during capture**, then enable **AI document classification** and/or
**AI metadata extraction** in Quick Scan or a saved profile. Start a new capture session after
changing settings: sessions retain their immutable settings and Document Type/workflow snapshots.
AI remains off by default. Automatic classification uses the eligible room Document Types frozen
at session creation; extraction uses the selected frozen schema. Results pass normal metadata,
confidence, routing, workflow, and document-creation checks. Supplied metadata and reviewer
corrections take precedence over AI values. Successful candidate results are persisted and reused.

Automatic AI extraction replaces OCR label/value extraction, including a Manual non-AI indexing
policy. An Assisted policy still requires confirmation. Low confidence, invalid output, unavailable
providers, timeouts, and unsupported workloads enter review; approving corrected review does not
repeat AI inference. OCR is independently controlled by content-search settings and remaining
non-AI classification/extraction requirements. It produces searchable text/PDFs; Qwen interprets
page images for type/field decisions. AI does not itself produce the searchable PDF text layer.

First-page and bounded-first-pages scopes support unattended capture. Bounded scope uses the
smaller of profile and worker image limits. Entire-document scope never silently truncates;
oversize documents require review. User-selected scope is for on-demand jobs.

For CPU-only laptop testing, `CaptureAI:TimeoutSeconds` is **6000 (100 minutes per inference
request)** in the worker defaults, appsettings, and local startup script. The HTTP client has no
shorter overall timeout, while queue leases renew every minute during processing. Classification
and extraction are separate requests, so a document can take longer than 100 minutes in total.
The local launcher points to `http://127.0.0.1:8000` and limits inference to three images per request.
Restart/rebuild the API and batch-scanning worker and rebuild the web UI to load these changes.


## Capture processing unavailable message

Capture Workbench checks `/admin/capture/processing-availability` every ten seconds. This
capture-manager-authorized endpoint exposes only an `available` boolean derived from the
Batch Scanning Worker heartbeat, using the same 45-second tolerance as vendor Service Health.
It does not return service instances, versions, heartbeat timestamps, dependency details, or
cross-tenant queue counts. Vendor Service Health and its existing permissions are unchanged.

When unavailable, Capture displays “Processing service is offline” and labels queued/processing
items “Paused — service offline”; current-session processing animation is suppressed. Customers
are told that their documents are retained and they do not need to upload again. If availability
cannot be fetched, the page reports that availability is unconfirmed rather than claiming that
processing is running. Normal status display resumes when a healthy heartbeat is observed.
The customer Capture operations diagnostic panel has been removed; detailed service monitoring
remains in the vendor portal. The change does not start a worker or modify queued jobs.


## AI date interpretation

Capture sends all index fields in one extraction request. The prompt asks Qwen to interpret dates
using field-local printed format labels first, applicable document-wide instructions second, and
other dates/context last. Destination formatting must never be used to infer the source convention.
Dates are returned as `yyyy-MM-dd`; no evidence or reasoning text is requested or retained in the
normalized extraction response. A compact `unresolvedFields` list identifies values needing review.

Shared server normalization is used for automatic extraction, on-demand result storage, suggestion
preview (including older saved suggestions), and acceptance. It accepts ISO dates, explicit English
month names and uniquely interpretable day/month numeric dates. Ambiguous numeric dates and invalid
calendar dates become unresolved rather than being guessed using machine locale. Optional unresolved
fields also stop automatic capture unless authoritative supplied data or reviewer corrections resolve
them. Missing optional values do not stop capture. Date inputs display the canonical value using the
browser's existing date control; the Date schema currently has no separate per-field display-format
property. This does not change the repository's ISO storage contract or the 100-minute AI timeout.

### General document context during extraction

The shared extraction prompt now asks Qwen to inspect the entire supplied page set, including relevant context outside the configured index fields, and cross-check the requested values together. Ambiguous numeric dates are compared under both day-first and month-first interpretations. Field-local labels take precedence; conventions can differ across sections. Chronology and stated intervals are supporting context only when established by the document, with no invoice-specific rules. Unresolved interpretations remain null and require review. The response still contains only configured values, confidence, and unresolved field keys, with no evidence or reasoning and no additional inference request. This prompt change is not a guarantee of model accuracy; representative live model evaluations remain necessary.

## Vendor Capture AI providers

Vendor administrators can open `/vendor/ai-provider` to select a locally hosted OpenAI-compatible vision server or Gemini Flash. This global selection applies to Capture & Scan inference (manual suggestions, capture Q&A, automatic extraction/classification), not the separate application assistant or embeddings. Deployment settings remain active until a vendor saves an override. Keys are encrypted using ASP.NET Data Protection and never returned by the settings endpoints. API and batch worker must share the DataProtection key ring and application name; default paths resolve to the same project data directory. Multi-host deployments must configure a shared persistent key ring.

Local and Gemini model IDs and timeouts are retained separately; local defaults to 100 minutes. Changing the local endpoint clears its retained credential. Gemini uses the fixed Google API origin. Connection testing checks credentials/model availability and sends no document. Saved changes apply to new worker scopes without restarting; running inference retains its initial snapshot. No automatic local-to-cloud fallback is performed. Google account quotas, pricing, and free-tier data-use conditions must be checked with Google. Gemini requires a key before activation. The same extraction prompt, selected rendered pages, normalization, and review rules apply to either provider.

Migration `0171_vendor_capture_ai_provider_postgresql` introduces the settings table. Endpoints require `vendor.ai.manage`, assigned only to vendor administrators. API keys belong in the password fields, never source control. Gemini responses with a non-STOP finish reason or no usable JSON are rejected; thought parts are not displayed or applied.
