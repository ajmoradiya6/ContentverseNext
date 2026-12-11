# Contentverse Next Implementation Status

This document is the concise delivery ledger for completed product slices and
the immediate next step. Detailed behavior and architecture remain documented
in the topic-specific files under `docs/`.

## Completed Slice: Vendor Control Center

- Added a dedicated read-only `/vendor` control center that remains separate
  from tenant-scoped customer administration.
- Added vendor-only Keycloak group/role authorization with secure defaults;
  customer tenant headers and tenant-administrator permissions cannot grant
  cross-tenant access.
- Added estate-wide customer, subscription, seat, member activity, room,
  document, encrypted-storage, and workload-health projections.
- Added a searchable and paged customer directory, Customer 360 details,
  entitled-feature activity, billing projection, and platform-health view.
- Added an immutable vendor access ledger without customer content and indexes
  supporting bounded cross-tenant reporting.
- Added a persistent Vendor Users directory with Administrator, Support, and
  Viewer roles, verified-email first-sign-in binding, suspension, optimistic
  concurrency, and final-administrator protection.
- Added a vendor Service Health monitor with 15-second API/worker heartbeats,
  stale-instance detection, versions and instance counts, PostgreSQL/Keycloak/
  storage probes, and document/notification/workflow/integration/capture queue
  health without customer content.
- Added automatic vendor incidents with severity classification, durable
  deduplication, stable-recovery auto-resolution, affected-customer projection,
  read-only timelines, 30-day sampled availability, notification-outbox
  integration, and administrator-governed maintenance windows. Manual
  acknowledgement, assignment, notes, and resolution are intentionally absent.
- Reused the Contentverse application shell, typography, semantic tokens,
  tables, controls, statuses, and responsive behavior without a second visual
  language or component library.

## Product Modernization Principle

Legacy Contentverse is an important source of proven document-management
behavior, customer workflows, compatibility requirements, and migration data.
Useful core functionality must be identified and carried forward.

The legacy implementation is not copied mechanically. Contentverse began in
1999, so each migrated capability is reviewed for improvements in:

- tenant isolation, authorization, auditability, and secure defaults;
- modular boundaries, testability, maintainability, and provider neutrality;
- optimistic concurrency, transactional integrity, and failure recovery;
- immutable versioning, encryption, retention, and object-storage semantics;
- accessibility, responsive enterprise UX, observability, and operational scale.

Where existing behavior remains sound, preserve it. Where its architecture or
user experience is obsolete, retain the business intent and implement a modern
replacement. Compatibility adapters isolate legacy formats and protocols rather
than allowing old implementation details to become new domain contracts.

## Completed Foundation

- .NET 9 modular API and worker-oriented processing boundaries.
- PostgreSQL persistence, repeatable migrations, tenant context, and audit trail.
- Keycloak/OIDC identity and SaaS organization onboarding.
- SaaS members, invitations, room access, seat capacity, and Stripe billing.
- Encrypted immutable document/object storage and compound documents.
- Repository folders, lifecycle operations, version history, and Explorer UI.
- Central document-format registry, viewer capability routing, and Syncfusion
  PDF viewing/editing integration.
- Document Types under Configuration with one current definition, metadata
  fields, room availability, draft/active/archived lifecycle, and audit events.

## Completed Slice: Audited Document Types and Configuration UX

- Server-owned validation for definition lengths, room assignments, field
  identity/order, field options, and typed default values.
- Optimistic row-version concurrency for definition save, activation, and
  archival.
- Stable `409 ConcurrencyConflict` API responses.
- Server-side revalidation immediately before activation.
- One current Document Type definition instead of numbered definition versions.
- Full before/after definition snapshots on save, activation, and archival,
  available through the audit trail; sensitive default values are excluded.
- Audit Trail event details with side-by-side before/after definition reports.
- Existing versioned definition data is migrated to the latest current
  definition without losing its lifecycle state.
- Compact tabular metadata rows with expandable rule/detail controls, stable row
  identity, and visible remove/retire controls.
- Consistent selected-room list header, count, checkbox rows, and responsive
  behavior.
- Shared application tab sizing for administration, billing, Document Types,
  document details, and repository inspector sections.

## Completed Slice: Workflow Foundation

- Provider-neutral workflow graph contracts for start, human task, approval,
  decision, notification, timer, escalation, and end nodes.
- Deterministic graph validation with stable error codes and paths, including
  connection integrity, decision branches, reachability, and paths to an end.
- Draft, active, superseded, and archived workflow lifecycle with immutable
  activated versions for safe in-flight execution.
- PostgreSQL workflow identity/version persistence, optimistic concurrency, and
  tenant-isolated exact-version assignment to Document Types.
- Organization-template, all-rooms, and selected-rooms workflow availability,
  including tenant validation and Document Type compatibility enforcement.
- Tenant-administrator APIs for list, read, validate, save draft, activate,
  archive, version history, and Document Type assignment.
- Full workflow before/after audit snapshots and assignment audit events.
- Focused graph-validator unit tests.
- Document Types is launched from Configuration instead of appearing as a
  duplicate primary Administration navigation item.

## Completed Slice: Workflow Administration UX

- Workflows is available from Configuration using the same capability-card,
  list, table, toolbar, status, form, room-selection, tabs, and review patterns
  as Document Types and the rest of administration.
- Searchable workflow list with lifecycle filtering, summary metrics, archive,
  save, activation, and read-only archived states.
- Accessible no-code designer with the supported node palette, canvas
  positioning, pointer dragging, keyboard arrow movement, node selection, and
  connection editing.
- Shared field and button treatments for node names, permanent keys, assignees,
  notification templates, durations, decision descriptions, and branch
  conditions.
- Debounced server validation with stable errors displayed in the review step.
- Revision history and exact active-revision assignment to Document Types, with
  server-enforced organization and room compatibility.
- Unsaved edits must be saved before activation, preventing accidental
  activation of an older persisted draft.
- Responsive palette, canvas, property panel, list filters, and assignment form.

## Completed Slice: Classified Document Creation

- Upload requires an active Document Type available in the selected room and
  provides a clear empty state when administrators have not configured one.
- The existing compact upload dialog renders the selected type's text, long
  text, number, currency, date, date/time, select, multi-select, checkbox,
  email, user, and automatic-sequence fields using shared form controls.
- Required values, defaults, typed values, controlled options, unknown fields,
  file-size overrides, lifecycle state, and room availability are enforced
  again on the server.
- Document Type identity, code, display name, definition row version, and field
  value snapshots are committed atomically with the first encrypted document
  version.
- Tenant- and room-scoped uniqueness uses normalized SHA-256 comparisons and
  transactional PostgreSQL constraints.
- Automatic sequence values are allocated transactionally per organization,
  Document Type, and field.
- Sensitive metadata values are omitted from document responses and audit
  events; classification audit data contains identifiers and counts only.
- Document lists and details expose the classification, while legacy documents
  remain readable as unclassified records.
- Focused metadata validator tests cover required values, defaults, canonical
  typed values, controlled options, unknown fields, and automatic sequences.

## Completed Slice: Workflow Runtime and My Tasks

- Classified document creation explicitly selects one of the workflows assigned
  to its Document Type, or explicitly selects No workflow. The exact revision and
  administrator-owned Start policy are persisted on the document;
  idempotent tenant/document constraints prevent duplicate instances when an
  upload request is retried.
- Runtime instances retain immutable workflow, revision, Document Type, room,
  document, initiator, current-node, status, and row-version identity.
- Start, notification, and end nodes advance automatically, while human-task and
  approval nodes create durable assigned work items.
- Work items support direct-user and role assignments, server-side authorization,
  approval outcomes, comments, optimistic concurrency, and one-time completion.
- Decisions evaluate document metadata using equality, inequality, numeric
  comparisons, boolean shorthand, and explicit `default` or `else` branches.
- Every node movement is stored as ordered transition history with outcome,
  condition, actor, and timestamp data.
- Notification nodes write idempotent, channel-neutral outbox messages; timer and
  escalation nodes write durable scheduled actions using ISO-8601 durations.
- The runtime scheduler claims due work with `FOR UPDATE SKIP LOCKED`, uses
  worker leases, advances actions idempotently, and retries failures with bounded
  backoff.
- Workflow-instance starts and task completions are added to the organization
  audit trail without exposing document metadata.
- My Tasks is active in Workspace navigation with shared application tabs,
  table, status, empty-state, responsive, and completion-dialog patterns.
- Document details includes a Workflow tab for current state, open-task count,
  and durable transition history.
- Focused workflow tests cover deterministic metadata decisions and default
  routing in addition to the graph validator.

## Latest Completed Slice: Metadata-Aware Advanced Search

- Advanced Search is active under Operations and uses the current application
  shell, field, select, card, table, hover, status, pagination, dialog, empty
  state, and responsive patterns.
- Users can combine room, Document Type, name, lifecycle status, created-date,
  and multiple metadata criteria with paged results.
- Text, long text, email, and user fields support contains, starts-with,
  equality, inequality, and empty checks; select and multi-select fields use
  controlled options.
- Number, currency, automatic sequence, date, and date/time fields support typed
  equality and range operators; checkbox fields support true/false checks.
- Searchable field catalogs are server-owned and include only active,
  room-available, non-retired fields explicitly marked searchable.
- Sensitive metadata is excluded at both field-discovery and PostgreSQL query
  layers, regardless of client requests.
- Tenant and room authorization is enforced before field discovery, searching,
  saving, and export.
- Per-user saved searches retain reusable typed criteria with optimistic
  concurrency and tenant/user isolation.
- CSV export is capped, spreadsheet-formula neutralized, excludes metadata
  values, and records room, Document Type, criterion count, result count, and
  truncation state in the audit trail without recording search values.
- PostgreSQL partial expression and GIN indexes support non-sensitive scalar,
  text, and multi-select metadata predicates.
- Focused validator tests cover server-catalog exclusion, operator compatibility,
  and typed values; a PostgreSQL integration test executes the generated typed
  predicate with tenant and room constraints.

## Latest Completed Slice: Workflow Delivery and Runtime Operations

- Workflow notification nodes now resolve initiator, explicit-email, or
  `role:<name>` recipients on the server and transactionally enqueue the
  existing email notification jobs; SMTP delivery, retries, and dead-lettering
  remain owned by the notification worker.
- Tenant-governed notification templates support plain-text or HTML bodies,
  optimistic concurrency, audited changes, and safe workflow/document tokens.
  Every tenant receives a governed default template.
- Notification nodes expose recipient configuration in the existing workflow
  properties UI and fall back to the workflow initiator.
- Workflow polling was removed from the API process and moved to the separately
  scalable `Contentverse.Worker.Workflow` service with an independent batch and
  polling configuration.
- Configuration now includes a Workflow Runtime administration page using the
  shared application table, tab, status, field, button, dialog, and responsive
  patterns.
- Tenant administrators can filter and inspect workflow instances, view open
  tasks and runtime failures, retry recoverable work, cancel running instances,
  and reassign open tasks to a user or role.
- Cancellation, retry, reassignment, and notification-template changes are
  recorded in the organization audit trail; runtime operation history also
  retains before/after assignment and state data.
- Scheduler and notification claims use database leases with `FOR UPDATE SKIP
  LOCKED`; workflow-to-email handoff is idempotent through the existing email
  queue idempotency contract.
- PostgreSQL migrations `0028` and `0029` are applied locally, and the API plus
  dedicated workflow worker are running against them.

## Latest Completed Slice: Workflow Start Triggers and Assignment Visibility

- The Start node now owns an explicit Automatic, Conditional, or Manual policy;
  existing workflow definitions remain backward-compatible as Automatic.
- Automatic workflows start after a classified document is committed, while
  Conditional workflows evaluate administrator-authored document/metadata rules
  on the server after creation. Document creators never configure those rules.
- Manual workflows become eligible through their assigned Document Type and can
  be started later only by a user who both has room access and satisfies the
  configured room-member, document-manager, or tenant-administrator policy.
- Document creation writes a durable, retryable start request before attempting
  immediate execution. The workflow worker leases queued requests and preserves
  idempotency across API retries, worker retries, and concurrent processing.
- A Document Type can offer multiple compatible active workflows. The upload
  dialog requires one explicit workflow choice or No workflow, then shows the
  chosen workflow and its immutable Start policy as read-only context.
- The document Workflow panel distinguishes unassigned, conditional-not-matched,
  automatic-pending, manual-eligible, running, and completed states; authorized
  users can start Manual workflows directly from that panel.
- Workflow review and Document Type assignment show the effective Start policy,
  and focused validator tests cover legacy Automatic behavior, Conditional rule
  requirements, and Manual permission validation.
- PostgreSQL migration `0033` is applied locally and recorded by the migration
  ledger.
- Migration `0041` expands Document Type assignments to multiple workflows and
  stores the chosen workflow revision on each document. Existing documents retain
  their prior assignment, selection is audited, and the migration is applied
  locally. Workflow tests pass 44/44, API tests pass 14/14, and API, workflow
  worker, and web production builds are clean.
- Workflow configuration now has four focused steps: Details, Room availability,
  Designer, and Review & assign. The duplicate Trigger step was removed; selecting
  the Start node in Designer is the single place for Automatic, Conditional, and
  Manual start configuration, while Review continues to summarize the result.

## Latest Completed Slice: Unified Document Work Panel

- The secure document viewer now has a dedicated Document Work drawer beside
  the existing history control, preserving the established viewer layout and
  application interaction patterns.
- The panel resolves the current user's actionable task on the server using
  direct-user, canonical-user, and role assignments; tasks assigned to another
  participant are never presented as actionable.
- Approval tasks provide immediate Approve and Reject actions, while human tasks
  provide the existing governed completion outcome. Both accept an optional
  workflow-history comment and retain optimistic concurrency protection.
- The task due date and durable Reminder/Escalation schedule are visible beside
  the document, including pending, completed, failed, and overdue states.
- Assigned users can drag, drop, or browse for supporting files when the
  Document Type allows multiple files. Files become encrypted, versioned,
  audited document contents rather than unmanaged workflow blobs.
- The compact transition timeline and current workflow step remain visible in
  the same panel, so users can inspect and act without returning to My Tasks.
- My Tasks remains the queue; the Document Work panel is the focused execution
  surface. Task completion invalidates both views so state remains consistent.
- The panel is responsive, uses shared controls/status treatments, and requires
  no additional database migration.

## Latest Completed Slice: Review Queue and Safe Bulk Work

- My Tasks now uses durable New, Opened, Review, and Completed queues instead of
  only a broad open/completed filter.
- Newly assigned work starts in New. Opening its document moves it to Opened,
  and users can explicitly mark it for Review from either My Tasks or the
  Document Work panel.
- Queue changes retain opened/review timestamps, increment the task row version,
  enforce current assignment authorization, and append organization audit events.
- Review provides checkbox selection and visually disables tasks outside the
  currently selected compatibility group.
- Compatibility requires the same workflow identity, exact activated revision,
  node identity, task type, current assignment authorization, open state, Review
  state, outcome contract, and row version.
- Bulk completion supports up to 100 compatible tasks, revalidates the complete
  selection on the server, uses the existing governed task engine for every
  transition, and records each completion with bulk count/context in audit.
- Mixed workflow revisions, steps, task types, invalid approval outcomes,
  duplicates, stale tasks, unauthorized tasks, and tasks outside Review are
  rejected with stable error codes.
- Existing completed tasks are migrated into Opened history while existing open
  tasks enter New, preserving a predictable first-run queue.
- Focused tests cover compatible approval groups, revision mismatches, Review
  enforcement, and governed approval outcomes. Migration `0034` is applied
  locally and recorded in the migration ledger.

## Latest Completed Slice: Governed Workflow Signatures

- Human-task and approval nodes can require a governed PDF signature while
  preserving the existing workflow properties controls and visual language.
- Administrators may provide up to 20 optional PDF signature-field labels to
  guide users; the runtime snapshots those requirements onto each created task.
- The document Work panel presents the requirement beside the document, guides
  the signer to the configured fields, and requires explicit electronic-signing
  intent before evidence can be recorded.
- A signature save creates a new immutable document version through the existing
  encrypted document service. Evidence binds the task, workflow instance,
  document, current version, artifact, SHA-256 hash, signer identity, intent,
  configured fields, and timestamp.
- Evidence recording revalidates assignment, task status, row version, required
  fields, and the current governed artifact on the server. A visual PDF
  annotation alone never satisfies the workflow requirement.
- Individual and Review-queue bulk completion are both blocked until required
  evidence exists, preventing UI or API bypass.
- Signature evidence appends a dedicated organization audit event without
  storing signature image data. Focused workflow tests pass; migration `0035`
  is applied locally and recorded in the ledger.

## Latest Completed Slice: Workflow Runtime Hardening and Operations

- PostgreSQL integration coverage executes real concurrent task-row updates and
  proves that optimistic concurrency permits one winner while rejecting stale
  writers.
- The tenant/document uniqueness contract is exercised against PostgreSQL to
  prevent duplicate workflow instances under retried or concurrent triggers.
- Notification queue coverage verifies single-winner `SKIP LOCKED` leasing,
  bounded transient retries, terminal dead-lettering, and tenant-isolated health
  counts.
- Workflow notification handoff is reconciled with final email delivery. Runtime
  records now distinguish Queued, Sent, Failed, and DeadLettered instead of
  stopping at successful queue handoff.
- Tenant administrators receive a compact runtime-health strip using established
  application cards. It reports pending work, active leases, stale leases,
  failures, dead-lettered email, and the age of the oldest pending item.
- Per-instance monitoring shows delivery in progress, delivered notifications,
  and terminal failures alongside tasks and scheduled actions.
- A repeatable 500-item PostgreSQL backlog test establishes a five-second upper
  bound for the tenant health snapshot; the local run completes well below it.
- Workflow tests pass 42/42, migration `0036` is applied locally, and API,
  workflow-worker, and web production builds are clean.

## Latest Completed Slice: Field-Aware Workflow Signing

- Workflow signature configuration now treats optional names as exact PDF
  signature or initial field identities, rejects case-insensitive duplicates,
  and explains that every configured field is mandatory at runtime.
- The Syncfusion viewer discovers native signature and initial fields by stable
  name, type, and page. The document Work panel shows completed, incomplete, and
  missing requirements using the existing compact panel controls.
- Clicking a discovered requirement navigates directly to its PDF page. Missing
  fields are identified before a user can attempt to record evidence, avoiding
  an ambiguous or late workflow failure.
- Evidence saving requires every configured field to have a value in the viewer,
  saves the changed PDF as a new governed version, and sends the discovered field
  snapshot instead of merely echoing workflow configuration.
- Server validation accepts only PDF signature/initial field types, independently
  verifies each required name is present and complete, and persists the immutable
  name/type/page/completion snapshot alongside the artifact SHA-256, signer,
  intent, task, version, and timestamp.
- Migration `0037` is applied locally. Workflow tests pass 43/43 and focused API,
  workflow-worker, and web production builds are clean.

## Latest Completed Slice: Reusable Signing Profiles and Guided Fields

- Each canonical tenant user can privately create, replace, or delete separate
  signature and initials profiles from the document Work panel. PNG, JPEG, and
  WebP payloads are content-validated and limited to 1 MB.
- Profile images use the existing chunked AES-256-GCM object store under opaque
  user-scoped keys. PostgreSQL contains only profile metadata, integrity hashes,
  encrypted-object references, and optimistic row versions.
- Profile APIs derive the owner exclusively from the authenticated canonical
  identity. There is no administrator-selected user identifier and cross-tenant
  or cross-user reads are not exposed.
- Applying a profile revalidates that the workflow task is open and assigned to
  the caller, records the field/profile hash in audit, decrypts the profile only
  for that response, and disables browser caching.
- The document Work panel distinguishes signature and initials fields, offers an
  apply action only when the matching profile exists, and retains explicit
  signing intent before evidence is saved.
- Syncfusion native field focusing and form updates power a compact floating
  next-required-field guide with completed/total progress. The interface reuses
  the existing panel, button, border, radius, and hover language.
- Replacement and deletion atomically detach the old object, then securely remove
  it from the provider; interrupted cleanup remains marked `Deleting` for future
  reconciliation rather than silently losing database state.
- PostgreSQL migration `0038` is applied locally. Workflow/profile tests pass
  44/44, including profile independence, tenant scoping, stale-write rejection,
  and deletion behavior.

## Latest Completed Slice: Unified Document Inspector

- The secure viewer now opens one consistent right-side Document Inspector
  instead of separate workflow and file-history drawers.
- Work, Details, Activity, and Files use the shared application tab contract;
  the initial tab is Work when the current user has an actionable task and
  Details otherwise.
- Work keeps workflow status, queue state, due dates, signature requirements,
  comments, supporting files, and the primary outcome beside the document. The
  completion action remains visible at the bottom while content scrolls.
- Details groups classification, status, format, size, created time, and
  Document Type metadata, with lower-value identifiers collapsed under More
  information.
- Activity uses an authorized document-scoped audit endpoint and provides All,
  Workflow, and Document filters. Selected-file history, preview, download, and
  authorized restore remain available in the same tab.
- Files provides selection, count, format, size, download, and authorized Add
  files actions without the redundant Open and large Download buttons used by
  the repository selection panel.
- A single Document Inspector toolbar control opens or closes the entire panel;
  History and Workflow are no longer separate viewer buttons.
- On desktop the inspector is a permanent docked right column rather than a
  floating overlay. Users can resize it between safe viewer limits, and the
  preferred width is retained locally for later documents. Narrow screens keep
  the responsive overlay drawer so the document remains usable.
- The inspector retains the existing viewer spacing, tab sizing, hover
  language, responsive behavior, and signature guide.
- API and web production builds pass with zero errors; web lint introduces no
  new warnings.

## Immediate Next Implementation

- Add representative AcroForm fixtures and automated end-to-end signing tests
  covering profile upload, native field application, next-field progression,
  immutable PDF version save, evidence recording, and task completion.
- Add draw and typed-signature profile creation on top of the same encrypted
  profile contract; uploaded image profiles are the completed first input mode.

## Viewer Implementation (Started August 2, 2026)

- Browser-native image, text/XML, safe HTML-source, and MP4 previews are now
  connected to the production viewer route rather than stopping at the format
  catalog. They use the existing viewer page, navigator, docked Document
  Inspector, spacing, controls, loading state, and error treatment.
- Image preview includes fit and bounded zoom. Text preview includes optional
  wrapping. Video uses browser playback controls and fills the available viewer
  stage while preserving its aspect ratio. Uploaded HTML is displayed as
  inert source and is never executed in the Contentverse application origin.
- Syncfusion PDF behavior, annotations, signing, version saving, and the
  Document Inspector remain unchanged. Browser formats do not incorrectly show
  PDF-only save or signing controls and do not require a Syncfusion key.
- PowerPoint and CAD/SolidWorks remain deliberately download-only according to
  the current product decision.
- Syncfusion Enterprise Word and spreadsheet preview is now connected to the
  same document shell. The API authorizes the document and room, streams the
  verified decrypted artifact into a bounded in-memory conversion, returns a
  versioned Contentverse preview envelope, and audits preparation. The web
  application lazy-loads the Office controls and keeps them read-only so the
  capability registry does not promise unsaved editing behavior.
- Supported Office preview formats are DOC/DOCX/DOCM/DOT/DOTX/DOTM/RTF and
  XLS/XLSX/XLSM/XLSB/CSV. ODT/ODS, PowerPoint, and CAD remain download-only.
  Both API and browser Syncfusion keys are configuration-only and are never
  stored in source control.
- Spreadsheet programmatic import now keeps Syncfusion's `allowOpen` pipeline
  enabled while disabling the user-facing Open command. Import completion
  explicitly clears the SDK spinner, and a bounded timeout replaces indefinite
  loading with a recoverable error and download guidance.
- The Document Inspector separates immutable audit history from selected-file
  revision history. Audit events use a compact accessible table with result,
  activity, actor, and time columns plus document/workflow filters; selected-file
  preview, download, and restore actions live under a dedicated Revisions tab.
- The inspector's Work, Details, Revisions, and Activity tabs share the available
  sidebar width equally, including at responsive breakpoints, so every section
  remains visible without horizontal scrolling.
- Document context panels now use distinct information architectures. A selected
  but unopened document shows Overview, Workflow, document-level Versions, and
  Files with a single Open document action. File rows open a direct preview. The
  viewer uses Work, Details, selected-file Revisions, and Activity because its
  thumbnail navigator already owns file selection. Work shows completed workflow
  steps below the current required action.
- Compound-document file addition now has one viewer-independent control beside
  the thumbnail search. PDF no longer injects Add File into its toolbar, Word
  omits New/Open from its read-only toolbar, and spreadsheet New/Open commands
  are hidden. The shared action always appends files to the governed document.
- The compound navigator now uses compact visual tiles with hover/focus captions,
  keyset paging, browser layout containment, and `IntersectionObserver`-driven
  thumbnail fetching. The authorized thumbnail endpoint decrypts only visible
  file revision. It renders images, the first PDF/Word/TIFF page, the first Excel
  worksheet, safe text/XML/HTML excerpts, real MSG/EML sender-subject-body summaries,
  ZIP central-directory summaries, and representative video frames when configured
  FFmpeg is available. Every result is a deliberately low-resolution 180x112 WebP.
  Unknown, oversized, corrupt, or currently unavailable formats receive a blended
  white extension card instead of an empty thumbnail. A bounded render gate,
  visibility-driven requests, timeouts, and revision-keyed memory/HTTP caching
  prevent thumbnail bursts from exhausting server CPU.
- ZIP files now use the Browser viewer provider and expose an authorized, paged,
  read-only entry table. It reads central-directory metadata only, never extracts
  entries, hides unsafe traversal paths, caps returned rows, and rejects oversized
  archive previews.
- The viewer routing tests now describe the current Syncfusion, Browser,
  Specialized, and DownloadOnly model instead of the retired LEADTOOLS
  expectations. Catalog coverage protects the deferred PowerPoint/CAD boundary.
- Thumbnail generation is now a durable background pipeline. Every upload or new
  content-item revision enqueues one deterministic `GenerateThumbnail` job keyed by
  immutable item revision and renderer profile. The document worker renders through
  the shared format library, writes the WebP through AES-256-GCM chunked object
  storage, and atomically commits its storage object, `Thumbnail` artifact, and
  revision/profile mapping. Jobs retry three times before dead-lettering; duplicate
  requests are idempotent, and failed jobs can be re-enqueued safely.
- The thumbnail endpoint serves the encrypted stored artifact first. While a new
  background artifact is pending, it enqueues the same deterministic job and returns
  the existing bounded on-demand result, so the user never waits on worker health.
  A new file revision has a new item-version identity and therefore cannot reuse a
  stale thumbnail. Migration `0039_content_thumbnail_artifacts_postgresql.sql` owns
  the persistent mapping.
- Thumbnail operations are now available under Configuration. Tenant administrators
  can see current-file coverage, queued/processing/retrying/dead-lettered counts,
  encrypted derived-storage usage, and recent actionable failures. The bounded
  backfill queues at most 200 missing active current-file previews per request,
  uses deterministic job identities, is fully audited, and runs behind interactive
  upload/viewer thumbnail work through durable queue priority. Migration
  `0040_document_job_priority_postgresql.sql` owns the priority contract and is
  applied in the local development database. API tests pass 14/14 and the API,
  document worker, and web production builds are clean.
- **Next:** add scheduled stale-renderer-profile regeneration and retention cleanup
  for thumbnail artifacts superseded by a future rendering profile.

## Known Document Types Follow-Up

- PostgreSQL integration tests for concurrent writers and tenant/room isolation.
- Add application-level envelope encryption for sensitive metadata values;
  current responses, audit events, and searchable indexes already suppress
  sensitive values.
- Add field-level highlighting to the audit comparison only if administrators
  need a more specialized diff; do not reintroduce operational definition
  versions.
- Extend the administration experience to on-premises deployment capabilities.

## Known Test-Suite Debt

- Five `ViewerRoutingServiceTests` still assert legacy LEADTOOLS routing even
  though ADR-006 and the current capability registry route new work through
  Syncfusion, browser, specialized, or download-only handlers. The production
  routing implementation and these legacy expectations must be reconciled in a
  separate Viewer slice; the Document Types work does not change viewer routing.

## Known Workflow Runtime Follow-Up

- Add deployment-scale soak tests with production-shaped workflow graphs and
  notification volumes in the release-performance environment.
- Expand the condition language only through a parsed, versioned expression
  contract; do not execute scripts or arbitrary SQL from workflow definitions.

## Known Advanced Search Follow-Up

- Add PostgreSQL plan-regression and representative-volume benchmarks before
  production rollout, including multiple metadata predicates and broad date
  ranges.
- Add administrator-governed shared searches only when sharing permissions and
  ownership transfer behavior are defined; current saved searches are private.
- Add metadata columns to exports only through an explicit export policy that
  handles sensitive-field authorization and value masking.
- Extend full-text search to extracted document content in a separate indexing
  slice rather than overloading metadata predicates.

## Immediate Next Step

Build Phase 10, field-aware forms and guided signing: let administrators bind
workflow signature requirements to actual PDF form fields, guide assignees to
each required field in the viewer, and validate field completion before evidence
is recorded.

## Workflow Builder Implementation Plan

1. **Modern designer canvas — Completed (July 31, 2026).** React Flow replaces manual Connect mode with
   accessible node handles, drag/click connections, reconnectable edges,
   quick-add, pan, zoom, fit view, grid snapping, and undo/redo while preserving
   the existing workflow graph contract and Contentverse visual system. Keyboard
   support includes undo/redo, delete, duplicate, fit view, escape, and precise
   arrow-key node movement without intercepting text-field editing.
2. **People and approvals — Completed (July 31, 2026).** Added room-aware user and role
   selection, multiple participants, initiator and room-member resolution,
   Any one, Everyone, Minimum number, and Sequential completion rules,
   configurable rejection rules, immutable participant snapshots, and audited
   group outcomes. Existing single-assignee definitions remain compatible.
3. **Conditions and parallel processing — Completed (July 31, 2026).** Added a
   visual nested AND/OR condition builder, an explicit Otherwise route, typed
   metadata/document/room/initiator/task-outcome comparisons, readable route
   labels, and backward-compatible legacy expression evaluation. Parallel Split
   and Parallel Join nodes now execute through persisted join barriers with
   Everyone, Any, or Minimum release rules, cancellation of losing branches,
   cycle/convergence validation, and audited route/join descriptions.
4. **Document automation and guided usability — Completed (July 31, 2026).** Added
   audited, idempotent Set Metadata, Change Status, Move Document, and Assign
   Owner nodes; task due dates, reminder-before and escalation-after schedules;
   optional escalation reassignment; a server-backed draft simulator; a local
   Problems panel that selects affected nodes; and reusable Blank, Single
   Approval, Parallel Review, and Conditional Routing templates. Migration
   `0032` is applied locally, and focused workflow validation/simulation tests
   pass alongside API, worker, and web production builds.
5. **Workflow triggers and assignment visibility — Completed (July 31, 2026).**
   Added administrator-owned Automatic, Conditional, and Manual Start policies;
   server-side document-created evaluation; durable retryable dispatch;
   permission-governed Manual start; upload/assignment visibility; and direct
   Manual start from document details. Migration `0033` is applied locally.
6. **Unified Document Work Panel — Completed (July 31, 2026).** Presents the active task and its primary
   actions next to the document, including comments, attachments, due dates,
   escalation context, and a compact workflow timeline.
7. **Review queue and safe bulk work — Completed (August 1, 2026).** Added New, Opened, and Review
   states plus bulk outcomes grouped by compatible workflow, step, outcome,
   permission, and required-input contract; incompatible items stay excluded
   with a clear reason.
8. **Signature requirements — Completed (August 1, 2026).** Added administrator-governed
   signature requirements to human and approval steps, optional signer guidance
   for named PDF fields, explicit signing intent, immutable signed document
   versions, hash-bound task evidence, audit history, and server enforcement that
   blocks individual and bulk completion until the requirement is satisfied.
   Migration `0035` is applied locally.
9. **Runtime hardening and operations — Completed (August 1, 2026).** Added
   PostgreSQL concurrency, duplicate-trigger, tenant-isolation, lease/retry, and
   volume coverage; final delivery/dead-letter reconciliation; and tenant runtime
   backlog, lease, failure, delivery, and oldest-work health monitoring.
   Migration `0036` is applied locally.
10. **Field-aware forms and guided signing — Next.** Bind workflow requirements
    to discovered PDF form/signature fields, guide users directly to incomplete
    fields, and verify field completion before immutable signature evidence.

## Next Workflow Implementation Step

Phase 10 is field-aware forms and guided signing. It will extend the existing
governed signature contract from administrator-provided labels to actual PDF
field identities, viewer navigation, completion validation, and accessible
signing guidance.

## Governed Document Delete — Completed (August 5, 2026)

- Added separate Archive/Restore and Delete actions in the repository toolbar,
  context menu, and keyboard flow; the existing visual system and destructive
  confirmation pattern are reused.
- Delete supports one to 100 documents per atomic batch and rejects folder
  selections, stale row versions, and documents whose workflow is still running.
- Deleted documents are hidden from both normal and archived repository views.
- The operation writes batch and per-document audit events while retaining all
  versions, workflow evidence, encryption metadata, and encrypted objects.
- Physical purge remains a future retention/legal-hold feature and is not part
  of user-facing Delete.

## Governed DOCX Editing — Completed (August 5, 2026)

- Restored the Syncfusion Word editing surface for current `.docx` files when
  the user has document-management permission and Create Version is allowed.
- The toolbar now exposes editing, review, insert, layout, form-field, and find
  controls while excluding New/Open so users cannot replace the governed file
  outside Contentverse lifecycle controls.
- Save changes exports DOCX in the browser and posts it through the same
  server-authorized `/versions` contract used by governed PDF saves.
- Every save creates a new document/content-item revision, preserves the
  original object, refreshes displayed version information, and writes the
  existing document-version audit event.
- Unsaved changes enable the header Save action and trigger the existing
  browser-leave warning. Historical revisions, non-DOCX Word formats, archived
  snapshots, and unauthorized users remain read-only.
