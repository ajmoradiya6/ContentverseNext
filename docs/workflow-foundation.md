# Workflow Foundation

Contentverse Next workflows use a provider-neutral directed graph. The backend
contract is intentionally complete before a visual canvas is introduced.

## Lifecycle

- A workflow identity has a stable organization-scoped code.
- Edits are saved into a mutable draft.
- Activation creates an immutable executable version.
- A later activation supersedes the previous active version.
- Archival prevents new edits, activation, and assignment.
- Running workflow instances will reference the exact activated version they
  started with; later administrative edits cannot change in-flight behavior.

This versioning rule is specific to executable workflows. Document Types remain
single-current-definition records with audit snapshots.

## Graph

Supported provider-neutral node types:

- Start
- Human task
- Approval
- Decision
- Parallel split
- Parallel join
- Set metadata
- Change document status
- Move document
- Assign owner
- Notification
- Timer
- Escalation
- End

Nodes carry stable identifiers, stable keys, display names, canvas positions,
and string configuration properties. Edges carry stable identifiers, endpoints,
optional labels, and optional conditions.

Decision conditions may use the original compact expression syntax or the
versioned structured JSON contract emitted by the visual AND/OR rule builder.
Structured rules support nested groups, an explicit default route, metadata and
document context, room and initiator context, task outcomes, typed comparisons,
and human-readable audit descriptions.

Parallel splits start every outgoing branch. Parallel joins persist arrivals
before releasing their outgoing path and support Everyone, Any, and Minimum
branch rules. Early-release joins cancel work and timers on branches that did
not win the join, preventing abandoned tasks.

Document automation nodes execute transactionally with node advancement and are
idempotent by workflow instance and node. They can update an existing active
metadata field, move a document within its room, set a governed lifecycle status,
or assign ownership to the initiator or an active organization member. Each action
records before/after JSON in dedicated history; definitions cannot request delete
or arbitrary SQL/script execution.

Human task and approval nodes may define an ISO-8601 due duration, a reminder
offset before the due time, and an escalation offset after it. The workflow worker
claims these actions with leases, cancels them when the task group closes, queues
tenant-governed notification templates, and can reassign overdue open work to a
configured role.

Human task and approval nodes may also set `signatureRequirement=Required` and
optionally provide comma-separated exact PDF `signatureFieldNames`. The runtime copies
this activated-definition policy onto every created work item, so later draft
edits cannot alter an in-flight signing contract. The document Work panel guides
the assigned signer to add a PDF signature, save a new immutable version, and
confirm signing intent. Server-side evidence binds the signer and task to the
current document version, artifact identifier, plaintext SHA-256 hash, and an
immutable discovered field snapshot containing field name, signature/initial
type, page, and completion state, together with intent and time. The viewer lists
missing and incomplete requirements and navigates a signer directly to the
matching page. Server validation does not accept configured names alone: the
request must include a normalized, typed field snapshot in which every required
name is represented by a completed signature or initial field. That snapshot is
then stored immutably with the saved artifact hash. Task completion and
Review-queue bulk completion reject
required signatures until this evidence exists; a PDF annotation by itself is
not considered sufficient workflow evidence.

### Reusable signature and initials profiles

An authenticated canonical user may maintain one reusable signature image and
one reusable initials image per tenant. The profiles are personal convenience
assets, not standalone approval evidence. Supported uploads are content-validated
PNG, JPEG, or WebP images up to 1 MB.

Profile payloads are written through the same chunked AES-256-GCM object-store
boundary as governed document content. Their opaque keys use the form
`tenants/{tenant}/users/{user}/signature-profiles/{kind}/{object}.cvobj`.
PostgreSQL stores only the encrypted object locator, media type, plaintext size
and SHA-256, timestamps, and row version. Retrieval is private, non-cacheable,
and always derives the owner from the authenticated tenant identity; APIs do not
accept a target user ID.

The Work panel offers upload, replacement, and deletion without introducing a
separate visual system. For a configured required PDF field, applying a profile
first revalidates the caller's open task assignment, audits the task, field,
profile kind, and profile hash, and then uses Syncfusion's native form-field API
to insert the image. The viewer focuses the next incomplete field and shows
completed/total progress. Final legal/workflow evidence is still produced only
when the user confirms intent and saves a new immutable PDF version.

The designer includes local graph diagnostics, a server-backed non-mutating
simulation timeline, and reusable templates. Simulation evaluates structured
conditions and parallel joins against caller-supplied test values without creating
instances, tasks, notifications, or document changes.

## Availability and assignment

Each workflow version has its own organization-template, all-rooms, or
selected-rooms availability. Selected rooms are tenant-validated when the draft
is saved and remain immutable after activation.

A Document Type may offer multiple workflows. A workflow can be assigned only when its active version covers every room used
by the Document Type. Organization-template workflows are not assignable.
At document creation, the user must choose one offered workflow or explicitly
choose No workflow. The chosen exact activated workflow version is stored on the
document so later assignment or workflow changes cannot change its behavior.

## Start triggers

The workflow Start node owns the trigger policy. The policy is authored by an
administrator in the workflow builder. Upload chooses which assigned workflow
applies, but never edits that workflow's trigger policy or conditions.

- **Automatic** starts the selected workflow when a classified document
  is created.
- **Conditional** evaluates the administrator's versioned document/metadata rule
  on the server after the document is created and starts only when it matches.
- **Manual** records that the document is eligible for the selected workflow and
  waits for an authorized user to start it from the document experience.

Manual policy can allow room members, document managers, or tenant
administrators. Room/document access is always required in addition to that
policy. Legacy Start nodes without trigger configuration are treated as
Automatic. Durable `workflow_start_requests` make document-created dispatch
retryable, while the existing tenant/document instance constraint makes both
immediate and worker execution idempotent.

## Deterministic Validation

Validation errors have stable `code`, `path`, and `message` properties and are
sorted by path and code. Activation revalidates the persisted draft.

The validator enforces:

- exactly one start and at least one end;
- unique node identifiers, node keys, and edge identifiers;
- valid edge endpoints and no direct self-edge;
- no incoming connection to start and no outgoing connection from end;
- incoming and outgoing connections for intermediate nodes;
- at least two conditioned branches for decision nodes;
- at most one default decision branch and structurally complete visual rules;
- at least two branches for parallel splits and a common downstream join;
- at least two inputs and exactly one output for parallel joins;
- acyclic workflow graphs;
- reachability from start and a path to an end for every node.

## Administration API

- `GET /admin/workflows`
- `GET /admin/workflows/{workflowId}`
- `GET /admin/workflows/{workflowId}/versions`
- `POST /admin/workflows/validate`
- `POST /admin/workflows/simulate`
- `POST /admin/workflows`
- `PUT /admin/workflows/{workflowId}/draft`
- `POST /admin/workflows/{workflowId}/activate`
- `POST /admin/workflows/{workflowId}/archive`
- `GET /admin/document-types/{documentTypeId}/workflow`
- `PUT /admin/document-types/{documentTypeId}/workflow`
- `GET /api/documents/{documentId}/workflow-start`
- `POST /api/documents/{documentId}/workflow-start`
- `GET /api/documents/{documentId}/work-panel`
- `GET /admin/workflow-runtime/health`
- `POST /api/tasks/{workItemId}/attachments`
- `POST /api/tasks/{workItemId}/signature-evidence`
- `GET /api/me/signature-profile/`
- `PUT /api/me/signature-profile/{signature|initials}`
- `DELETE /api/me/signature-profile/{signature|initials}?rowVersion=...`
- `POST /api/me/signature-profile/{signature|initials}/apply`

## Runtime health and delivery reconciliation

The workflow worker reconciles each workflow notification with its final email
job state before claiming more work. Queued and retrying deliveries remain
Queued, successful delivery becomes Sent with its timestamp, and exhausted or
permanent failure becomes DeadLettered with the bounded delivery error. This
separates queue handoff from actual delivery without coupling the notification
worker to workflow execution.

`GET /admin/workflow-runtime/health` returns a tenant-scoped operational snapshot
covering pending starts, scheduled actions, SLA actions, workflow notifications,
email deliveries, failures, dead letters, active leases, stale leases, and the
oldest pending timestamp. The administration UI refreshes the snapshot every 30
seconds and uses the existing status/card system to flag unhealthy counts.
The advanced automation snapshot also identifies Active insurer adapters whose
certification expires within 30 days, is expired, is bound to changed or inactive
connection configuration, or uses a non-current canonical contract/conformance suite.
It exposes a distinct attention count and next expiry without returning secrets or evidence payloads.

PostgreSQL integration tests exercise concurrent task updates, duplicate
document-runtime prevention, tenant isolation, notification lease contention,
bounded retry/dead-letter behavior, and a 500-item health-query baseline.

All endpoints require tenant-administrator authorization when Keycloak is
enabled. Mutations use optimistic row-version concurrency and append audit
events. Document Type assignment accepts only an active workflow version from
the same organization with compatible room availability.

## Document work experience

My Tasks is the user's queue. The document viewer's unified Document Inspector
is the focused execution surface. Its Work tab resolves the current user's
actionable task on the server, while Details, Activity, and Files keep the
document's classification, audit trail, and governed contents one tab away.
It exposes the same optimistic-concurrency completion contract as My Tasks,
along with the task's durable reminder/escalation schedule and transition
context. The primary completion action remains visible while the Work tab
scrolls. A single toolbar control toggles the docked, resizable inspector; its
tabs provide Work, Details, Activity, and Files without separate drawer buttons.

`GET /api/documents/{documentId}/activity` returns only audit records associated
with the authorized document. Room access is revalidated before the tenant-
scoped audit query executes; the client can filter those records between all,
workflow, and document activity without exposing organization-wide audit data.

Supporting task files are permitted only for compound documents. They are added
through the existing encrypted document-content service, create a new immutable
document version, and append the standard document-content audit event. This
keeps workflow attachments governed by Document Type behavior, retention,
versioning, storage encryption, and document authorization.

### Review queue and bulk outcomes

Open tasks have a separate queue state: New, Opened, or Review. Queue state does
not change the executable workflow state. It is user-work organization retained
on the durable task row with opened/review timestamps and optimistic concurrency.
Viewing a New task's document marks it Opened; moving it to Review is explicit.

Bulk outcomes are accepted only for tasks in Review that share the workflow
identity, exact activated revision, node identity, and task type. Before any
completion, the server verifies every selected task remains open, assigned to
the caller or one of the caller's roles, at the submitted row version, and valid
for the requested outcome. Each completion continues through the normal task
group, transition, notification, automation, and audit contracts.

- `POST /api/tasks/{workItemId}/queue-state`
- `POST /api/tasks/bulk/complete`
