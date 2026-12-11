# Unified Document Workflow Operations and GA Runbook

This runbook covers the unified Document Workflow automation introduced by
migrations `0131_unified_document_workflow_foundation_postgresql.sql`,
`0132_workflow_integration_callbacks_postgresql.sql`,
`0133_workflow_supporting_file_links_postgresql.sql`,
`0134_workflow_generation_artifact_version_postgresql.sql`,
`0135_workflow_evidence_processing_retry_bounds_postgresql.sql`,
`0136_workflow_pilot_metrics_indexes_postgresql.sql`,
`0137_workflow_external_information_submissions_postgresql.sql`, and
`0138_workflow_participant_contact_history_postgresql.sql`, and
`0139_form_upload_scan_lease_identity_postgresql.sql`,
`0140_form_finalization_lease_identity_postgresql.sql`,
`0141_form_custom_host_health_lease_identity_postgresql.sql`,
`0142_workflow_integration_lease_expiry_postgresql.sql`,
`0143_workflow_evidence_lease_expiry_postgresql.sql`,
`0144_workflow_generation_lease_expiry_postgresql.sql`,
`0145_workflow_projection_lease_expiry_postgresql.sql`,
`0146_notification_delivery_lease_expiry_postgresql.sql`,
`0147_workflow_runtime_lease_expiry_postgresql.sql`,
`0148_external_signature_lease_identity_postgresql.sql`, and
`0149_document_processing_lease_identity_postgresql.sql`. It applies
to SaaS and customer-managed/on-premises deployments. The existing Workflow
engine, Document repository, encrypted object store, identity provider, and
notification services remain the system boundaries.

## Deployment prerequisites

1. Back up PostgreSQL and the encrypted object-store namespace as one recovery
   point. Retain the encryption-key material and configuration secret store.
2. Apply migrations through `0149` before starting API or Workflow workers.
3. Enable `Storage:Enabled` for evidence scanning and governed document
   generation. Confirm the object store is readable and writable from the API.
4. Configure the malware scanner. An unavailable scanner fails closed and sends
   evidence to review; it never marks evidence accepted.
5. Configure a Workflow evidence analyzer only with an allowlisted HTTPS host
   (loopback HTTP is permitted for an on-premises local service) and a secret
   reference. Do not store credentials in Workflow definitions.
6. Configure email/SMS and signature providers independently. Provider callbacks
   must use the existing provider verification secrets and public HTTPS routes.
   The provider-neutral SMS endpoint must use HTTPS without embedded credentials
   or fragments; loopback HTTP is permitted for local development. Successful SMS
   response bodies are optional and a provider message ID is parsed only from a
   declared response of at most 64 KiB.
7. Run Integration Action/Webhook work through the tenant-authenticated pull
   adapter described below. The customer-controlled agent owns destination,
   credential, field-selection, retention, and network policy. Keep the optional
   Contentverse-originated network executor disabled unless separately authorized.

Both SaaS and customer-managed/on-premises tenant administrators receive the
**Configuration** and **Integrations** navigation surfaces. Licensing-only
administrators retain licensing administration but do not receive Workflow,
Document Type, integration, or Runtime configuration routes; the client boundary
matches the tenant-administrator checks enforced by those APIs.

## Governed Workflow integration operations

Tenant administrators configure operations under the connection's progressively
disclosed **Advanced Workflow operations** editor. `workflowOperations` is an
object keyed by the exact `actionKey` or `operationKey` used in the Workflow:
Use the provider-neutral **Workflow HTTP adapter** (`workflow-http`) when no
existing provider-specific connection owns the destination.

```json
{
  "insurance.policy.find": {
    "method": "POST",
    "path": "/claims/policies/find",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "allowSensitiveFieldMappings": false,
    "responseFieldReductions": [
      {
        "arrayPath": "/policies",
        "valuePath": "policyId",
        "operator": "SingleOrDefault",
        "emptyValue": null,
        "targetFieldKey": "insurance_policy_id"
      },
      {
        "arrayPath": "/policies",
        "operator": "Count",
        "targetFieldKey": "insurance_policy_match_count"
      }
    ]
  },
  "insurance.policy.coverage.validate": {
    "method": "POST",
    "path": "/claims/policies/coverage",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "allowSensitiveFieldMappings": true,
    "responseFieldMappings": {
      "/policyInForce": "insurance_policy_in_force"
    },
    "responseFieldReductions": [
      {
        "arrayPath": "/decisions",
        "valuePath": "covered",
        "operator": "All",
        "emptyValue": false,
        "targetFieldKey": "insurance_coverage_confirmed"
      },
      {
        "arrayPath": "/decisions",
        "valuePath": "/limit/amount",
        "operator": "Minimum",
        "targetFieldKey": "insurance_coverage_limit"
      },
      {
        "arrayPath": "/decisions",
        "valuePath": "/deductible/amount",
        "operator": "Maximum",
        "targetFieldKey": "insurance_deductible"
      },
      {
        "arrayPath": "/decisions",
        "valuePath": "/limit/currency",
        "operator": "SingleDistinct",
        "emptyValue": null,
        "targetFieldKey": "insurance_coverage_limit_currency"
      },
      {
        "arrayPath": "/decisions",
        "valuePath": "/deductible/currency",
        "operator": "SingleDistinct",
        "emptyValue": null,
        "targetFieldKey": "insurance_deductible_currency"
      }
    ]
  },
  "insurance.claim.duplicates.find": {
    "method": "POST",
    "path": "/claims/duplicates/find",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "responseFieldReductions": [
      {
        "arrayPath": "/candidates",
        "valuePath": "matchScore",
        "operator": "Maximum",
        "emptyValue": 0,
        "targetFieldKey": "insurance_duplicate_score"
      }
    ]
  },
  "insurance.claim.create": {
    "method": "POST",
    "path": "/claims",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "responseFieldMappings": {
      "/claimId": "insurance_claim_id",
      "/claimNumber": "insurance_claim_number",
      "/status": "insurance_claim_status"
    }
  },
  "insurance.claim.financials.get": {
    "method": "POST",
    "path": "/claims/financials",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "allowSensitiveFieldMappings": true,
    "responseFieldMappings": {
      "/incurred/amount": "insurance_incurred_amount",
      "/paid/amount": "insurance_previously_paid_amount",
      "/outstandingReserve/amount": "insurance_outstanding_reserve",
      "/paid/currency": "insurance_financial_currency"
    }
  },
  "insurance.payment.approved.submit": {
    "method": "POST",
    "path": "/claims/payments",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "allowSensitiveFieldMappings": true,
    "responseFieldMappings": {
      "/paymentId": "insurance_payment_id",
      "/status": "insurance_payment_status"
    }
  },
  "insurance.payment.status.get": {
    "method": "POST",
    "path": "/claims/payments/status",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "allowSensitiveFieldMappings": true,
    "responseFieldMappings": {
      "/status": "insurance_payment_status",
      "/amount/amount": "insurance_confirmed_payment_amount",
      "/amount/currency": "insurance_confirmed_payment_currency"
    }
  },
  "insurance.claim.status.update": {
    "method": "POST",
    "path": "/claims/status",
    "credentialMode": "Bearer",
    "credentialJsonProperty": "accessToken",
    "deliveryMode": "Synchronous",
    "responseFieldMappings": {
      "/status": "insurance_claim_status"
    }
  }
}
```

The Insurance Claims Marketplace Pack `1.2.2` validates these target-field contracts during pack
configuration. A connection can be active and technically certified while still lacking a mapping
needed by the installed template; the installation remains `SetupRequired` until every declared
operation maps its required authoritative outputs. The conservative coverage example above uses the
minimum returned limit and maximum returned deductible. Customers with a different coverage model
must configure equivalent governed mappings appropriate to their certified adapter before the pack
becomes Ready.

Pack `1.2.3` additionally validates the exact canonical mapping semantics shown above. Direct
mappings must use the declared response pointer. Reductions must match the declared array path,
value path, operator, and empty-result value. This check is deliberately separate from adapter
certification: certification proves that the adapter returns the canonical schema, while Marketplace
readiness proves that the installed template consumes the intended canonical values. Changing
connection mappings still changes the connection version and invalidates stale certification and
queued-job eligibility through the existing connection-version boundary.

Pack `1.2.4` adds financial reconciliation before an irreversible payment. It retrieves the
canonical incurred, previously paid, and outstanding-reserve amounts after claim creation, verifies
that submitted, coverage, deductible, and claim-financial currencies agree, and recalculates the
additional payable amount as the non-negative minimum of the provisional payable, remaining incurred
amount, and outstanding reserve. After submission, the Workflow requires a terminal configured
payment status and verifies the reconciled amount and currency before closing and synchronizing the
claim. A mismatch or non-terminal status routes to the Claim supervisor. The rules remain ordinary
editable Integration Action, Decision, Set Metadata, and Human Task configuration.

Pack `1.2.5` adds claimant outcome communication without changing the common runtime. Marketplace
atomically provisions `insurance-claim-approved-v1` and `insurance-claim-not-approved-v1` as
tenant-owned notification templates and records their installation provenance. The four editable
claim workflows use ordinary `Send Email` nodes addressed to the resolved `claimant` participant.
Administrators may edit the installed subject and body through the normal notification-template
administration surface. Pack updates preserve those edits; a future publisher content change must
use a new stable template key. Installation or repair fails closed when an unrelated tenant template
already owns a bundled key.

Methods are limited to GET, POST, PUT, PATCH, and DELETE. Paths must be
root-relative and cannot contain a query, fragment, authority, backslash, or
dot-segment. Static headers are bounded and cannot override authorization,
cookies, host, content length, transfer encoding, or proxy authorization.
Credential modes must match the connection authentication mode, and credential
values are resolved only from the managed secret reference. A mapping source may
be a backward-compatible top-level JSON property or an RFC 6901 JSON Pointer.
Pointers are bounded to 500 characters and 16 non-empty segments, use only exact
object properties or canonical array indexes, and do not support wildcards or
unbounded traversal. `~0` and `~1` decode to `~` and `/`. The selected value must
be a scalar or null. Missing paths, oversized/invalid paths, containers, and
out-of-range indexes fail the atomic mapping savepoint. Mappings may update only
existing typed non-unique Document fields and the bounded non-sensitive
participant profile attributes documented in the example.
`responseFieldReductions` contains at most 20 entries. Each resolves an exact
array of no more than 1,000 elements, selects a scalar from every element using
the same bounded path syntax, and produces one typed Document-field value.
Supported operators are numeric `Maximum`, `Minimum`, and checked `Sum`, boolean
`Any` and `All`, scalar `SingleOrDefault` and `SingleDistinct`, plus `Count` (which does not require
`valuePath`). `SingleOrDefault` copies the selected scalar only when the array has
exactly one element and otherwise writes its required scalar or null `emptyValue`.
Pair it with `Count` to route zero or multiple insurer policy matches to human
attention without selecting an arbitrary policy. `SingleDistinct` ignores null or
absent selected values, returns the one distinct bounded scalar shared by all remaining
elements, and fails when they conflict; it therefore exposes one authoritative currency
without silently mixing monetary values. Empty arrays
are valid for `Count` or when a non-Count reduction explicitly supplies an
`emptyValue` of the matching type (decimal for numeric operators and boolean for
boolean operators; `SingleOrDefault` and `SingleDistinct` accept any bounded scalar or null). This
allows a valid empty duplicate-candidate result to map a
deterministic score of zero without weakening other mappings. Missing/mixed values,
an absent or type-invalid empty fallback, numeric overflow, duplicate target fields,
and container results fail the complete mapping transaction.
Delivery mode is either `Synchronous` or `Callback`; callback timeouts are
bounded from one minute through seven days. Workflow nodes independently bound
retries to 1-20 attempts.

Canonical claim-status updates require approval evidence. An administrator may map an explicit
`approvalReferenceFieldKey`. When it is omitted, Contentverse uses structured Workflow evidence in
the current correction iteration: the immutable decision ID for a `Proceed` insurer-policy result,
or the first eligible Approved work item completed after a `ManualReview` result. It never treats an
earlier evidence review as claim-status approval. Missing or rejected evidence fails before the job
is queued. The advanced insurance starter also writes `insurance.targetClaimStatus = Closed` after
successful signature and before invoking `insurance.claim.status.update`; customers may replace the
target value or field while preserving the same explicit governed step.
Automatic advancement uses transaction-current Document metadata: after Set Metadata commits, and
after a stage applies previously missing defaults, the runtime refreshes the context used by outgoing
conditions, insurer decisions, and integration request construction. A Set Metadata node can
therefore feed the immediately following integration node without waiting for a separate Workflow
wake-up, while the transient task outcome remains available for route selection.

Set Metadata supports either one fixed value or one bounded deterministic decimal expression. An
expression may reference active Number or Currency fields and compose `Add`, two-operand `Subtract`,
`Minimum`, and `Maximum`. It cannot execute code, call an integration, or read data outside the
current transaction's Document metadata. Activation validates source and target field types; runtime
evaluation uses invariant decimals and rejects missing, malformed, over-deep, oversized, or
out-of-range values with `WorkflowMetadataExpressionFailed`. Route incomplete inputs to a human task
before the calculation when the business process permits correction.
Structured Decision rules may compare a field with another field through `valueField` instead of a
literal `value`. Both operands are resolved from the transaction-current bounded Workflow context;
missing values fail the comparison. The visual Workflow Designer preserves and edits this mode as
**Another field**, so Marketplace templates do not require hidden or insurance-specific runtime logic
for currency and reconciliation gates.

Insurer decision policy draft, activation, archive, and evaluation operations use optimistic
concurrency. A stale version or a policy that becomes ineligible during the operation returns a
stable `409 InsuranceDecisionPolicyConflict`; when an active policy changes after evaluation begins
but before its immutable decision can be recorded, the API returns
`409 InsuranceDecisionEvaluationConflict`. Administrators should refresh the current policy ledger
and deliberately retry rather than resubmitting a stale mutation blindly.

The repository intentionally does not enable a general outbound HTTP executor
without explicit customer egress authorization. A customer-controlled adapter
authenticates as a tenant administrator/service principal and claims only its
tenant's durable work through `POST /admin/integrations/workflow-jobs/claim`.
Its `workerInstance` must be stable for the claim and completion calls. The API
derives the actual lease owner from the tenant, authenticated identity, and that
instance; callers cannot claim or complete another tenant's lease. Leases return
only bounded governed request data and correlation IDs—not credentials or an
unrestricted destination. The adapter completes synchronously through
`POST /admin/integrations/workflow-jobs/{jobId}/complete`, or converts its owned
lease through `POST /admin/integrations/workflow-jobs/{jobId}/await-callback` and
delivers the returned random capability to the provider. The provider completes at
`POST /api/public/workflow-integration-callbacks/{capability}`. Only the
capability hash is stored. Capabilities expire within seven days, are consumed
once with terminal completion, and expired callbacks return to the bounded
retry path. Capability verification and row locking occur inside the same transaction
as governed response mapping, job/gate completion, capability clearing, and Activity.
A service interruption rolls back the entire callback, allowing the same capability
to retry; concurrent or post-commit replay is rejected. The final job mutation remains
tenant-correlated rather than relying on UUID uniqueness. Callback bodies
are limited to 64 KB JSON objects and use the same atomic field/participant
mapping and terminal-job behavior as synchronous completion.
Migration 0142 persists the exact integration lease expiry. Completion and callback
conversion must echo the claimed `attempt`, match the derived worker owner and tenant,
and arrive before `leaseExpiresAt`; reclaim increments the attempt. A delayed response
from an earlier claim therefore cannot complete a later claim even when a connector
reuses its stable `workerInstance`. Upgrade requeues legacy Processing rows because
their original lease duration cannot be reconstructed safely.
Migration 0143 applies the same persisted-expiry rule to evidence processing. Worker
completion supplies the claimed attempt in addition to its process-unique owner, and
the evidence/file/requirement mutations roll back unless that attempt is still
Processing and unexpired. Legacy Processing rows are requeued during upgrade rather
than accepting a completion under an inferred lease duration; authorized manual
operations remain governed by requirement optimistic concurrency.
Migration 0144 persists generation lease expiry and binds both success and failure to
the claimed tenant, attempt, process-unique owner, and unexpired lease. The worker must
retain the tenant returned with the claim through its terminal mutation. Deterministic
generated content reconciliation remains retryable, but a slow earlier renderer cannot
complete or fail a reclaimed job. Upgrade requeues legacy Processing rows, and
automation repair clears the persisted lease with the other ownership fields.
Migration 0145 persists the five-minute search-projection lease. Completion and failure
are tenant-, owner-, attempt-, and expiry-bound; stale rebuilds remain harmless because
projection replacement is idempotent, while their event result can no longer overwrite
a reclaimed attempt. Dead-letter completion timestamps and processing counters now
reflect only an actually owned transition, and upgrade returns legacy Processing events
to the retry path.
Migration 0146 applies persisted expiry and attempt-bound completion to both email and
SMS notification delivery. Success or retry/dead-letter mutation must match tenant,
notification, worker owner, current attempt, and an unexpired lease. Reclaim increments
the attempt, preventing a slow provider response from an older claim from completing a
newer one under a reused worker ID. Upgrade requeues legacy Processing rows whose exact
expiry cannot be reconstructed; communication operations inventory and lease health use
the persisted provider-delivery expiry.
Migration 0147 applies the same rule to the core Workflow Runtime start-request,
scheduled-action, task-SLA, and notification-outbox queues. Their five-minute claims
persist exact expiry and return the incremented attempt to the processing path; every
claim also carries its tenant, and every read, success/reschedule, and failure mutation
must retain the matching tenant, worker, and attempt while the lease is unexpired.
Transactional scheduled/SLA/notification side
effects therefore cannot commit from a reclaimed attempt. Legacy Processing rows are
returned to their bounded failure/retry path during upgrade, and runtime lease health
uses exact expiry rather than inferring it from `lockedAt`.

Native Salesforce, HubSpot, SAP, QuickBooks Online, Business Central, NetSuite,
Xero, and Sage Intacct publication ledgers use the same worker-ownership rule with
their existing lease columns. Expired `Publishing` rows are reclaimable within the
bounded publication attempt limit. Publication success/failure requires tenant,
process-unique worker, claimed attempt, and an unexpired lease; recurring status
synchronization requires tenant, worker, `Published` state, and an unexpired lease.
A delayed provider response therefore cannot clear or overwrite a reclaimed claim.
Their request, publication, failure, and status-synchronization audit events retain
the durable link-request, source-version, and associated Workflow-instance IDs.
External-signature request, sent, status-change, returned-artifact, and failure events
likewise retain envelope-request and source-version IDs plus Workflow-instance and
work-item IDs when the signing request is Workflow-associated. Optional associations
remain absent or JSON `null`; recipient contact details, messages, credentials, and
provider response payloads are never added merely for correlation.

Scheduled email/Gmail/Microsoft 365/Power Automate/Teams connection polling and
cloud-import watches also require the exact process-unique worker and an unexpired
lease when committing run state. Administrative run requests may deliberately clear
ownership to requeue work; any displaced handler then fails closed instead of
overwriting the new schedule, cursor, failure count, or execution correlation.

Migration 0149 adds a unique identity to every shared document-processing claim.
This queue is used by OCR, capture AI, conversion, thumbnail, and related processors.
Completion must present the tenant, job, claim ID, incremented attempt, Processing
state, and unexpired lease. Upgrade returns legacy Processing rows to `Queued`
because their ownership cannot be reconstructed; normal completion clears the claim
identity together with expiry. Delayed processors cannot publish output or mutate
retry/dead-letter state after the job has been reclaimed.

Processor-owned durable output follows the same boundary. Thumbnail claims write to
claim-unique object keys, so a losing attempt can delete only its own object. Capture
AI result upserts require the current tenant/job/claim/attempt and live lease in the
same statement. Semantic-index replacement locks that owned job row in the same
transaction as index/chunk replacement; retry/failure state and retrieval-grounded
answer persistence use the same claim guard and also bind the target Document/version
metadata. A provider response that arrives after lease loss therefore cannot publish
AI-derived state even when queue completion has not yet run.

The common document worker renews an active claim every minute. Renewal requires
the same tenant, job, unique lease ID, and attempt and cannot revive an expired
claim. Multi-step document commit, full-text replacement, and semantic-index
transactions extend an owned live lease to a bounded 30-minute transaction window
before locking the job row; ordinary heartbeats use `GREATEST` and never shorten
that window.

Batch-scan import uses the shared claim as its authoritative processing identity.
An expired inner `Processing` capture session can be resumed only by the newly
owned queue attempt. Candidate detection, classification/extraction, checkpoints,
progress, capture outcome, document creation, full-text replacement, semantic
scheduling, and child-job enqueue all reject stale claims. Candidate-to-Document
linkage and capture Document-created Activity commit with the immutable Document
version; batch split, extraction, needs-review, failed, completed, and document-job
Activity commit with their authoritative state transitions. Persisted extraction
results are reused on retry, and a completed candidate is rechecked for durable text
and idempotent Workflow start before the session is finalized.

## Configuration bounds

The API validates worker poll intervals, leases, batch sizes, retry counts,
immutable template IDs, allowlisted integration operations, explicit success and
failure routes, participant consent/verification, file count/media/size limits,
and correction/reminder bounds. Keep defaults unless load testing demonstrates a
need to change them.

Activation preflight resolves every Generate Document template against the
current tenant's governed reusable-template catalog. It also resolves signing and
integration connections, active state, managed credential reference, provider,
and allowlisted operation. A syntactically valid placeholder UUID cannot activate
an unavailable generation or connector dependency; replace the insurance
starter's template and connection placeholders before activation.
The advanced Designer suggests the tenant's governed reusable templates, active
signature providers, and active integration connections while retaining an
editable identifier field for imported definitions and backward compatibility.
Suggestions are convenience only; activation preflight remains the authoritative
tenant and availability boundary.

Information-kind External Request nodes require a schema with 1–25 typed fields.
The public response exposes only field codes, labels, types, required flags, and
length bounds. Internal target keys remain server-side. Completion validates the
entire response, maps it atomically only to compatible non-sensitive fields on the
same Document, advances the Document row version, and stores one JSON response per
idempotency key. Unknown fields,
type mismatches, sensitive targets, and cross-Document targets fail closed.
The authorized Work aggregate also follows progressive disclosure. Ordinary
Document readers receive participant/evidence/request/delivery status for the
viewer, but not participant contact restrictions or source references, analyzer
result dictionaries, evidence rule/destination/processing policies, managed
provider/template identifiers, or delivery diagnostics. Document managers and
tenant administrators retain those operational details.
The unified Activity timeline, Assistant workflow answers, and MCP audit tool apply
the same boundary: ordinary readers retain
event identity, actor, action, entity, result, time, and display-safe outcome/state
labels, while raw failure reasons and operational metadata are available only to
Document managers and tenant administrators.
Workflow comments and task-completion text follow their configured audience in
the Document inspector, Assistant workflow answers, and MCP Workflow tool.
Participant-only and administrator-only text is removed from both the activity
collection and completed work-item projection before any consumer receives the
runtime data.
Task completion and comment creation also write their value-safe unified Activity
records inside the same PostgreSQL transaction as the Workflow mutation. A process
failure cannot leave a committed decision or comment without its corresponding
immutable audit event, and the audit metadata never includes the comment text.
Governed in-document task-signature evidence follows the same rule: its immutable
version/artifact hash, outcome, and completed-field provenance commit atomically
with the signature ledger and task concurrency update, while signing intent text
is excluded from Activity metadata.
Task queue-state transitions likewise update the task and append Activity in one
transaction. Repeating the already-authoritative queue state is a read-equivalent
operation and does not create audit or row-version churn.
Runtime work-item, task-group, SLA, graph-version, parallel-join, transition-history,
and notification operations correlate their related rows through tenant plus entity
identity wherever the schema carries both values. Evidence-analysis claims likewise
bind job, requirement, file, Document, content item, and immutable item version through
the same tenant and Document. Internal UUIDs remain correlation identifiers, not an
implicit authorization or ownership boundary.
Supporting-file uploads made from an open Workflow task use the Document content
repository as the transaction boundary. The commit locks and rechecks the same-tenant,
same-Document work item in `Open` state before it creates the immutable Document
version and content-item versions, then appends `DocumentContentItemAdded` Activity
inside that transaction. Concurrent task completion therefore either waits for the
content commit or causes the upload commit to fail closed; it cannot leave an
unaudited version attached after the task has already closed. Uploaded object cleanup
remains the content service's recoverable rollback path when the database commit fails.
Workflow instance creation, its initial transition/advance work, and the
`workflow.instance.started` Activity record also share one transaction. A start
race returns the authoritative existing instance without emitting duplicate start
provenance.
Workflow termination/cancellation, failed-instance retry, and administrative task
reassignment persist their operation history and unified Activity event inside the
same transaction as the state or assignment change. Termination/retry reasons and
assignee identifiers remain governed metadata and are removed by the reader-safe
Activity projection for ordinary Document readers.
Workflow draft saves, activation, archive, and Document Type assignment also persist
their value-safe administration Activity in the same transaction as the authoritative
definition or assignment mutation. Audit metadata identifies the Workflow version,
lifecycle, and concurrency token without duplicating the complete graph definition.
Document Type draft saves, activation, and archive follow the same atomic boundary.
Their Activity retains redacted before/after configuration snapshots for governed
change history; sensitive field default values remain excluded from those snapshots.
Integration connection saves, persisted connection-test outcomes, and administrator
run requests also commit their value-safe Activity in the same PostgreSQL transaction
as the connection mutation. Provider, status, and authentication mode are retained;
credential values and full settings remain outside Activity. Failed connection tests
commit their bounded failure state and audit result together. Manual runs use the
same provider allowlist in the API and repository, including Microsoft Teams, so an
accepted request cannot disappear between validation and queue-state persistence.
Existing Forms compatibility uses the repository boundary for atomic Activity as
well. Form creation, draft save, reusable-template creation/use, publication,
archive, publication-link rotation, embed-origin changes, and PDF-template metadata
commit with their authoritative database mutation. Object-store cleanup remains a
separate recoverable reconciliation step and does not weaken the committed ledger.
Invitation creation, revocation, and capability consumption use the same atomic
boundary. Activity stores a one-way recipient hash instead of the email address,
and submission start locks both invitation and publication so concurrent invitations
cannot bypass the publication submission limit. Brand profile/logo metadata and
user-administered custom-domain changes are also transactionally audited; raw DNS
verification values and encrypted object locators remain outside Activity metadata.
When an administrator elects to send a Form invitation, the invitation, its durable
email job, and Activity record commit in one database transaction. The capability URL
is present only in the delivery job body, not Activity; an interruption cannot leave
a committed invitation without its requested email handoff.
Public Form verification challenges use the same durable boundary for invitation and
Verified Email access: the challenge, value-safe Activity record, and idempotent email
job commit together. The repository verifies the bounded six-digit code against its
PBKDF2 hash before commit. The raw code is retained only in the email job body, while
Activity records a one-way recipient hash, publication, delivery kind, and expiry.
Successful verification also consumes the one-time challenge, issues its hashed
short-lived capability, and records value-safe Activity in one transaction. An
interruption therefore cannot burn a valid code without persisting the capability,
and concurrent completion remains single-use.
Incorrect-code attempts are tenant/publication/challenge-bound and increment only
while the challenge remains active and below five attempts. Each effective increment
commits a failed security Activity event with attempt count and a one-way recipient
hash; the code, stored verifier, and email address remain outside Activity. Concurrent
requests cannot create events after the five-attempt boundary.
Submission start consumes that bounded capability inside the same transaction that
creates the draft. Verified Email publication mode is enforced by the public Form
repository, and invitation capabilities are additionally recipient-bound inside the
invitation repository. A failed or interrupted draft creation rolls consumption back;
successful concurrent replay cannot create a second draft. Both paths serialize on
the publication before rechecking the current submission limit. Draft creation also
records repository-owned Activity in that transaction; verified recipient identity is
represented only by a one-way hash.
The first successful submit transition records `form.submission.submitted` Activity in
the same transaction as the status change. An exact idempotent replay returns the
existing submitted state without duplicating Activity; answer values and mutation or
idempotency capabilities are not copied into audit metadata.
Draft answer saves accept only an object with at most 500 top-level fields and a
2,000,000-character serialized ceiling. The answer update and Activity commit
together; Activity records only publication/version identifiers and field count, not
submitted values.
Upload starts lock the authoritative draft, recheck the field-specific count, derive
expiry from the submission row, and atomically record value-safe Activity. Final
object handoff records the Quarantined transition without exposing object locators or
content hashes. Chunk objects are deleted before their database inventory, and a
Quarantined/Ready completion replay resumes cleanup so interruption cannot erase the
only durable deletion inventory. Cancellation is likewise lock-protected and audited.
New resumable chunks enforce tenant/submission/upload identity, 4 MiB plaintext and
8 MiB ciphertext ceilings, and bounded storage metadata at the repository boundary.
The chunk row, received-byte counter, and value-safe offset/length Activity commit
together; exact chunk replay creates neither another row nor another Activity event.
Migration 0139 gives each malware-scan claim a unique lease identity. Completion is
tenant- and lease-bound, rejects stale workers after expiry or reclamation, and commits
the Ready, Rejected, or deferred result with worker-owned Activity.
Retention reconciliation changes expired drafts and in-progress uploads to Expired,
clears scan leases, and writes system-owned Activity from the exact updated row set in
the same database statement. Subsequent encrypted-object deletion and row cleanup can
be retried without losing the retained lifecycle record.
Migration 0140 replaces timestamp-only Form finalization claims with a bounded unique
lease identity. Completion and failure/defer operations require the current tenant,
lease identity, and unexpired lease. Completion commits the submission/document
linkage, supporting-upload expiry, `form.document.created`, and
`form.submission.completed` Activity together. Terminal failure or deferred retry also
commits its failure Activity with the state transition; stale workers are ignored and
cannot overwrite reclaimed work. Administrator retry/resolution clears both parts of
the lease identity. Before linking, the repository share-locks and verifies that the
active Document and committed current version belong to the same tenant, its room
matches the Form version's frozen room, and its authoritative folder matches the
finalized destination supplied by the worker.
The configured 1–50 finalization-attempt ceiling is enforced before claim as well as
after caught failures. An expired crash-held row at the ceiling moves to NeedsAttention
with `FinalizationAttemptsExhausted` and failed Activity in one statement, so repeated
worker termination cannot create an unbounded claim loop.
Migration 0141 gives each custom-domain TLS health probe a tenant-bound unique lease.
Claims use `SKIP LOCKED`, completion requires the unexpired lease ID, and stale probes
cannot overwrite a newer certificate result. Completion releases the lease and commits
transition-only `form.custom_domain.health_changed` Activity with safe status, expiry,
and error-code metadata; unchanged successful heartbeats do not flood Activity.
When a verified submitter requested a receipt, the idempotent email job now commits in
the same transaction as Completed state and completion Activity. Recipient, room, Form
name, submission time, and Document name are derived from locked authoritative rows;
subject values are control-safe. Interruption cannot send a success receipt for a
submission whose completion transaction did not commit, and upgrade recovery reuses
an already-durable job with the same submission idempotency key.
Public and administrative Form publication counts, invitation capability lookup,
capacity enforcement, upload-readiness checks, and finalization claims correlate both
the tenant and entity identifier. The cross-tenant worker claim carries the selected
tenant through its compare-and-set and lease reload, so UUID uniqueness is defense in
depth rather than an implicit isolation boundary.
Public draft lookup, answer save, and submit additionally bind the mutation capability
to the active publication and tenant from the presented publication key. Upload
authorization first performs that same bound draft lookup. A capability issued for one
Form therefore cannot be replayed beneath another Form URL to borrow its definition,
file policy, or completion validation.
Verification challenge reads likewise require tenant, publication, and challenge
identity. Both public completion routes bound OTP input to exactly six decimal digits,
and verified-email starts canonicalize and validate an address capped at 320 characters
before hashing or persistence. Oversized or malformed public input cannot become an
unbounded hashing, parsing, or cross-publication lookup path.
Published branding and logo resolution requires the tenant together with the
publication ID in both public rendering and finalization. Logo storage locators cannot
be selected through publication identity alone, including from a cross-tenant worker.
Administrator retry and resolve-committed operations also commit their operation row,
submission transition, lease release, and value-safe Activity together. Actor, tenant,
row-version, and note bounds are enforced in the repository; the optional operator
note is retained in the operations ledger but is not duplicated into Activity.
Task outcomes are bounded to 100 characters, task and lifecycle narrative to
4,000 characters, user assignee identifiers to 320 characters, and role assignee
identifiers to 160 characters at the domain/repository boundary.
Bulk task completion is all-or-nothing. The repository locks task groups and tasks
in deterministic order, validates assignment, concurrency, compatibility, stage,
outcome, comment, and signature policy before commit, and rolls back every task,
Workflow advance, notification, lease release, and Activity insert if any selected
completion fails.
Notification-template keys, names, subjects, bodies, and formats are validated at
the repository boundary. Template content and its value-safe save audit commit in
one transaction; Activity records contain format and row version, never subject or
body text.
Omitting a notification-template row version is create-only. Updating any existing
key requires its current optimistic-concurrency token; a null token cannot bypass
conflict detection.
HTML notification bodies encode every runtime token, while subjects use a separate
plain-text token projection with control characters removed. Rendered subjects and
bodies are bounded after substitution (998 and 200,000 characters respectively),
so token expansion cannot bypass stored-template limits.
Advanced Search uses the same participant privacy rule. The verified-contact
field is omitted from an ordinary room browser's field catalog, and server-side
validation rejects direct or saved criteria that reference it. A saved definition
containing the field is also withheld if its owner later loses management
capability. Participant name,
role, organization, verification state, and response state remain available
because they are part of the reader-safe Work projection.
Participant create/update and direct external-request create/revoke endpoints are
contact, trust-state, and external-outreach mutations. They require both the
Document's repository Modify permission and Document-management or
tenant-administration capability; ordinary room modifiers use governed Workflow
tasks and cannot bypass the privacy boundary through these direct APIs.
Evidence and correction requests must bind to an existing same-Document evidence
requirement owned by the same running Workflow instance. Their participant must
be the requirement's responsible participant or match its responsible role; an
active document-level participant remains a valid reusable fallback, but a
participant from a different historical instance does not. Direct API creation
also proves that its node is an External Request or Request Correction node in the
exact immutable Workflow version owned by the instance; a caller-supplied GUID is
not accepted as provenance. Signing is not a
generic external-request completion: administrators
must use the provider-neutral **Request Signature** node so provider status,
signed artifacts, and evidence remain governed and auditable.

External Request and Request Correction nodes require separate `Completed`,
`NoResponse`, and `DeliveryFailed` routes unless a governed default route covers
an exception. Exhausted email or SMS delivery is persisted and audited as
`DeliveryFailed`; it is not collapsed into a generic resolution state. The
capability becomes terminal at that point: the minimum-data public view reports a
closed request without recording another view, while upload and completion are
rejected. Its due date no longer contributes to the active Document projection.
Historical `NeedsResolution` requests remain readable for backward compatibility.
The public projection derives `Expired` as soon as capability time elapses, even
before the lifecycle sweep persists that state. Completed, expired, revoked,
delivery-failed, no-response, and resolution-required capabilities expose only
their closed status and coarse request kind; action/evidence labels, correction
limits, due dates, and information-field schemas are redacted at the repository
boundary rather than merely hidden by the public UI.
The provider-neutral communication handoff retains tenant, Document, and Workflow
instance identity in each claim before resolving participant/contact dependencies.
If any related row is unavailable or inconsistent, the tenant-bound delivery moves
to `DeadLettered` and records value-safe failure Activity in the same transaction;
missing context cannot create an unaudited terminal delivery. Email/SMS outbox linkage
updates are likewise correlated by tenant plus delivery identity.
The first active capability read records `Viewed`; repeat reads do not create
duplicate projection or audit events. Public multipart requests are rejected above
101 MiB before form buffering, while the governed evidence file itself remains
capped at 100 MiB or the requirement's lower configured maximum.
New public evidence uploads commit the immutable Document/content-item version,
exact requirement link, processing job, requirement state/version, external-request
submission and partial/completed state, projections, and value-safe Activities in one
transaction while holding the tenant/document request and requirement locks. Capacity,
policy, participant, expiry, revocation, or concurrency rejection rolls back
the database commit and invokes recoverable object-store cleanup; a replay of an
already committed deterministic upload proves its exact immutable link before
completing the request. Post-commit thumbnail scheduling cannot delete an object
that the committed Document version already references.

Request Correction also requires a `CorrectionLimitReached` route or governed
default. The first correction is round 1. When entering the node would exceed its
configured maximum, the runtime records a bounded audit event and follows that
route atomically without creating another capability, delivery, or scheduled
gate. This is the escalation boundary; correction exhaustion must not surface as
an unhandled task-completion failure.

Evidence analyzer and integration response field mappings validate values against
the active Document Type, reject unique fields, and default-deny sensitive fields.
Set `allowSensitiveFieldMappings` to `true` only inside the governed evidence
verification policy or allowlisted integration operation that has been approved
to populate those fields. Mapping locks and increments the Document row version,
and records only field identifiers/counts—not extracted values—in audit context.
Integration field and participant mappings run behind one database savepoint; a
failure in any mapping rolls back every response-derived mutation before the job
is scheduled for retry or resolution.

Request Signature also requires a governed content source. `PrimaryContent`
binds ordinal 1 from the current immutable Document revision;
`ExistingContent` binds the configured current-revision ordinal; and
`GeneratedDocument` binds the exact content-item version produced by the named
Generate Document node. The insurance starter uses `GeneratedDocument` so the
decision letter—not whichever file was most recently revised—is sent to the
provider. The selected Document version, content item, item version, and artifact
are retained in the envelope and audit context.

Creation of the provider-neutral envelope ledger and its request audit event is
atomic, including requests initiated manually from the Document work view.
The repository independently proves that the immutable source version/artifact,
optional Workflow instance, and optional work item all belong to the same tenant
and Document; request-body identifiers cannot create cross-Document linkage.
Document readers receive a stable status projection only. Signer addresses,
message text, managed connection IDs, provider envelope IDs, and detailed worker
errors are not returned by either the creation or list endpoint. Creation returns
the same safe summary contract as subsequent reads, and repository failures are
reduced to a stable governed-request diagnostic.
Provider sent, changed-status, retry/terminal-failure, and returned transitions
also commit their value-safe audit event atomically. Repeated polling of the same
remote status does not create duplicate status events, and a Delivered envelope
cannot regress to Sent. Provider response bodies are not copied into logs, queue
errors, or audit metadata.
Worker-originated sent, polled-status, returned-artifact, and retry transitions
must match the current process-unique worker owner, unique per-claim lease ID,
claimed delivery attempt, and exact unexpired lease. Migration 0148 clears legacy
leases that lack this identity before enforcing paired lease state. Routine status
polling intentionally does not consume a delivery retry attempt, so the unique lease
ID—not the attempt counter alone—prevents a delayed provider response from clearing
or overwriting a newer poll claim. Authenticated provider callbacks retain
their separately verified connection/external-envelope path and monotonic status
rules; they do not impersonate a worker lease.

When a provider returns a completed signature, ingestion resolves the source
artifact back to its exact immutable content item and creates the next version of
that item only. Other content items in a compound Document remain unchanged, and
the provider certificate or audit trail is retained as an ancillary artifact on
the same Document revision. A stable provider-envelope provenance value allows a
worker interrupted after the repository commit to recover the committed version
without creating a duplicate signed return.

Generation settings live under `Workflows:Generation`; evidence settings live
under `Workflows:Evidence`. A generated PDF is stored as an Original artifact in
the same Document Record using the generation job ID as its deterministic content
item ID. A retry therefore cannot create a duplicate content item.

## Health and alerting

Tenant administrators use **Administration > Workflow Runtime**. The page polls:

- `GET /admin/workflow-runtime/health` for starts, scheduled work, SLA actions,
  notifications, email, failures, and leases;
- `GET /admin/workflow-runtime/automation-health` for evidence processing,
  integration, generation, signature, communication, search projection, terminal
  items, and stale leases;
- `GET /admin/workflow-runtime/automation-jobs` for a bounded tenant-scoped
  inventory of safe job identifiers, states, attempts, error codes, callback
  expiry, lease timestamps, and signature lease expiry;
- `GET /admin/workflow-runtime/search-projection-health` for detailed search
  projection freshness.

Alert when terminal/needs-resolution counts are nonzero, stale leases remain for
more than two polling intervals, oldest pending age exceeds the customer SLO, or
projection backlog continues to grow. Health responses contain identifiers and
safe error codes only, not document contents, message bodies, tokens, or secrets.
The Workflow Runtime page exposes the same safe inventory and requires an audit
reason before enabling Retry for a terminal job.

## Workflow Stage metadata governance

The viewer Details tab resolves the active Workflow Stage and the assigned
Document Type before presenting index fields. Hidden and role-restricted fields
are omitted; sensitive values are redacted from the manifest; read-only fields
remain visible without edit controls. Metadata
updates require the current Document row version and are rejected when a field
is hidden, read-only, outside the actor's role, unknown to the Document Type, or
invalid under either Document Type or stage rules. Stage defaults are applied on
entry, and required/validation rules gate successful human-task completion.
Automatic and human changes increment the Document row version and record the
Workflow instance, node, actor, field keys, and redacted before/after values in
the audit history. Workflow-to-Document-Type assignment validates every stage,
Set Metadata, and external-information target field before it can be used.

## Recovery procedures

Always identify and correct the cause before retrying. Record a specific reason;
all recovery operations require tenant-administrator authorization and append an
immutable audit event in the same database transaction as the repaired job state.

- Failed Workflow instance: use the audited Retry action in Workflow Runtime.
- Search drift for one Document: call
  `POST /admin/workflow-runtime/search-projections/{documentId}/rebuild`.
- Terminal evidence, integration, generation, signature, standalone
  communication, or projection job: call
  `POST /admin/workflow-runtime/automation-jobs/{jobKind}/{jobId}/retry` with
  `{ "reason": "..." }`. Supported kinds are `EvidenceProcessing`,
  `Integration`, `Generation`, `Signature`, `Communication`, and
  `SearchProjection`.
- Signature recovery resumes the same provider-envelope ledger and immutable
  source-artifact association. It does not create a replacement envelope.
  Active and expired provider-worker leases contribute to the shared lease health
  counters; the inventory exposes the exact lease expiry for diagnosis.
- Standalone communication recovery atomically requeues the original idempotent
  email or SMS notification job. A governed external-request delivery shown as
  `DeliveryFailed` is intentionally not retryable: its capability is terminal.
  Correct the cause, then issue a new governed request or repair the Workflow
  through its declared failure route; never resend the closed link.
- Evidence scanner outage: restore the scanner, then retry the terminal evidence
  job. Never manually set malware state to Passed.
- Missing generation template/object: restore the immutable template object and
  key, verify its SHA-256, then retry the generation job.
- External request delivery failure: correct the provider/recipient configuration;
  preserve the capability lifecycle and use bounded delivery reconciliation.
- Signature provider failure: restore provider connectivity or credentials and
  use the provider envelope ledger. Never upload an unverified file as a signed
  version.

Retries reset the bounded attempt counter and clear leases/error codes only for
terminal jobs owned by the current tenant. Completed jobs are not eligible.

## Backup and restore verification

Quarterly and before a major upgrade:

1. Restore PostgreSQL, encrypted objects, key material, and configuration secrets
   into an isolated environment with outbound integrations disabled.
2. Verify active Workflow instances retain exact immutable version numbers,
   current nodes, row versions, scheduled actions, participants, evidence links,
   external-request states, and audit history.
3. Verify every artifact locator can decrypt and its plaintext SHA-256 matches.
4. Run projection rebuilds and compare tenant-scoped search results with source
   aggregates.
5. Claim one disposable evidence and generation job, confirm lease exclusivity,
   then roll back the isolated environment.
6. Record recovery-point and recovery-time observations; do not publish targets
   that were not measured for the customer deployment.

## Security and privacy checks

- Verify tenant isolation for every read, claim, callback, and repair path.
- Verify public capabilities are random, hashed at rest, expiring, revocable, and
  expose minimum data.
- Verify integration callback capabilities are single-use, expire into retry,
  and never appear in logs, health responses, or audit metadata.
- Verify participant contact points require consent and verification before
  delivery or signature routing.
- Verify Update Participant definitions that map `consentStatus` or
  `verificationStatus` carry the explicit trust-state confirmation. Ordinary
  profile mappings remain default-safe and do not require this acknowledgement.
- Verify arbitrary URLs, scripts, SQL, dynamic credentials, and redirects are
  rejected.
- Verify logs, health responses, and audit metadata contain no content, bearer
  tokens, capability values, or credential material.
- Review accessibility with keyboard-only navigation, focus visibility, semantic
  labels, zoom/reflow, contrast, reduced motion, and screen-reader announcements.

The Designer supports keyboard node insertion from the palette, named graph-canvas
navigation, keyboard node movement, undo/redo/duplicate/remove shortcuts, and a
properties-pane **Add outgoing connection** selector. Authors do not need to drag
canvas handles to connect existing nodes; pointer handles remain an equivalent
accelerator.
The Document inspector exposes a roving semantic tab set: Left/Right arrows wrap,
Home/End select the first/last tab, inactive tabs leave the sequential focus order,
and every selected tab names and controls its active tab panel. Action badges are
announced through the tab's accessible name without adding duplicate focus targets.
The Workflow editor uses the same roving ARIA-tab behavior for Details, Room
availability, Designer, and Review. Optional signature, CRM, ERP, Teams, and
accounting actions remain collapsed in a native **Connected apps** disclosure in
the Work panel so the current task stays primary; no disclosure is rendered when
the tenant has no applicable connected app.
Workflow Runtime status filters and My Tasks queues also use named, controlled,
roving tab sets with Left/Right wrap and Home/End navigation. Their active result
panels remain reachable in the sequential focus order.
The work-panel response carries server-derived `canUseConnectedApps` and
`canShareConnectedApps` decisions. Managed provider catalogs, existing link
ledgers, and reference lookups are not requested or rendered unless the caller
has both Document-management capability and effective Share permission at the
Document's repository location. Secure-link sharing such as Microsoft Teams uses
the effective Share decision independently. A simple Document without Runtime
work initiates no optional connected-app discovery. Assigned in-document
signature tasks remain a separate governed path and load only the assignee's
signature profile.
Direct CRM, ERP, accounting, and external reference-catalog endpoints enforce the
same Document-management capability before resolving a tenant connection or
using its stored service credential. This covers Salesforce/HubSpot, SAP,
QuickBooks Online, Business Central, NetSuite, Xero, Sage Intacct, and Teams
team/channel lookups. An active tenant identity alone is not sufficient to query
those downstream systems. Teams provider discovery remains available for the
separate effective-Share path only when the caller supplies a readable Document
context and holds Share at that exact repository location. Context-free Teams
provider discovery and team/channel enumeration remain Document-manager-only.
Detailed Document link ledgers for CRM targets, SAP object keys, and accounting
invoice/amount data are also Document-manager-only. Ordinary Document readers use
the reader-safe unified Work and Activity projections for status and history and
cannot bypass those projections by calling a connector-specific ledger directly.
The viewer Work tab also consumes the capability-filtered unified-work projection.
It renders participant, evidence, and external-response summaries only when those
related records exist. Each summary opens a modal expansion over the same viewer
for the full authorized collection or Workflow transition history; the user does
not navigate to a separate object or repository.
An existing Document without any Phase 1 structured-work records returns `204 No
Content` from the optional aggregate endpoint. Both the repository preview and
viewer Work tab treat that response as an ordinary empty state; `404` remains
reserved for an actual missing Document. This preserves pre-Phase-1 Workflow and
Document behavior without a false structured-work error.

Workflow validation returns non-blocking, node-addressed permission and
data-exposure warnings separately from deterministic graph errors. Warnings cover
all-room availability, stage role/field policies, external capabilities,
email/SMS delivery, governed OCR/classification/extraction adapters, provider
signing, integrations, and webhooks. Activation
re-derives those warnings from the authoritative saved draft and rejects the
request unless `confirmPermissionsAndDataExposure` is true whenever warnings are
present. The Designer review and activation dialog display the same warning set
and require an explicit acknowledgement in addition to the immutable-revision
confirmation.

API request-completion telemetry records the matched route template, never the
concrete request path. Dynamic public Form keys, invitation tokens, Workflow
capabilities, callback capabilities, tenant/Document identifiers, and unmatched
attacker-controlled paths therefore stay out of the path field. A supplied
`X-Correlation-Id` is echoed, logged, or passed to downstream queues only when it
is 1–128 characters of bounded ASCII letters, digits, `-`, `_`, `.`, or `:`; other
values are replaced on the request with the server trace identifier.
Public throttling uses the normalized client address plus a fixed endpoint family
(`forms`, `workflow-requests`, or `workflow-integration-callbacks`). Caller-supplied
capability/key path segments never select the limiter partition, so rotating random
invalid tokens cannot obtain fresh request budgets.

Signed provider webhooks also enforce their body ceilings while streaming rather
than checking only after buffering. DocuSign, Adobe Acrobat Sign, and HubSpot accept
at most 1 MiB, with matching ASP.NET request-size metadata; oversized declared,
chunked, or inaccurately declared requests are rejected before signature-source
construction or JSON parsing. The Stripe subscription webhook uses the same 1 MiB
dual boundary before Stripe signature verification.

Provider responses consumed by Workflow-connected adapters are byte-bounded before
JSON or XML parsing. OAuth/token and small verification metadata responses are
limited to 256 KiB; managed CRM, accounting, collaboration, assistant-model,
capture-model catalog, MCP accounting, and Sage Intacct reference/result bodies are
limited to 4 MiB; the provider-neutral SMS receipt body is limited to 64 KiB.
Declared `Content-Length` is rejected before reading when it exceeds the applicable
limit, and chunked or inaccurately declared bodies are stopped at the same limit.
Non-success provider responses are not buffered. Oversized reference responses fail
closed as safe gateway errors, oversized token responses fail connection resolution,
custom-domain DNS and CAPTCHA verification fail closed, and oversized optional
assistant/SMS metadata is ignored without accepting unbounded content. Remote capture
file transfer remains a separate streaming path with a required positive content
length, configured page-size ceiling, and bounded commit validation.
DocuSign and Adobe Acrobat Sign workers also reject oversized OAuth, envelope,
agreement, and status metadata before parsing. Completed signed PDFs and provider
certificate/audit artifacts are byte-bounded by the provider's configured maximum
Document size even when the response is chunked or its declared length is inaccurate;
non-success signing responses are not buffered or copied into worker errors.
The same policy applies inside the integration execution worker: Salesforce,
HubSpot, SAP, QuickBooks Online, Business Central, NetSuite, and Xero publish,
idempotency lookup, status synchronization, and OAuth metadata all use the shared
limits. Provider error bodies are neither buffered nor persisted into retry errors,
Activity, audit, or logs; workers retain the provider, operation, and HTTP status
needed for support without accepting untrusted payload text.
Sage Intacct's bounded XML client likewise reduces application-level provider
failures to a fixed operation-safe message rather than copying returned error
descriptions into worker retry state or logs.
Batch capture inference, semantic embedding, and retrieval-grounded answer responses
also use the 4 MiB model-result ceiling and record only provider/status context on
HTTP failure. The workstation capture agent requests headers-only completion for
session, watch, heartbeat, completion, and failure-report calls; successful session
and watch configuration JSON is capped at 1 MiB and server error bodies are not
copied into workstation exceptions or logs. Vendor Loki diagnostics has a separate
configurable response ceiling (`VendorAdministration:Diagnostics:MaximumResponseBytes`),
clamped from 64 KiB through 64 MiB with a 16 MiB default.
The vendor Keycloak reachability probe consumes response headers only because it
needs status and latency, not the OpenID configuration body.
Local document adapters are bounded at their redirected process pipes as well.
Tesseract OCR text defaults to 16 MiB and is deployment-configurable from 64 KiB
through 64 MiB; Tesseract and Poppler diagnostics are capped at 64 KiB. FFmpeg
thumbnail output is capped at 4 MiB and diagnostics at 64 KiB. Each process retains
its existing timeout, so excess output cannot become an unbounded memory sink.
Capture AI checks every local rendered image before allocation and while reading;
the default per-image and aggregate request ceilings are 10 MiB and 40 MiB.
Assistant vision analysis similarly wraps governed artifact decryption in a bounded
destination using `AssistantAI:MaximumSourceBytes` (64 MiB default, clamped to
1–256 MiB), including protection from storage/metadata length disagreement.
Workflow evidence and public Form malware-scan reads also decrypt through a
destination capped at the authoritative queued file size before invoking a scanner
or analyzer; corrupted storage cannot expand the in-memory scan input past that
persisted bound.
Capture sidecars plus workstation settings/checkpoints use 1 MiB streaming file
limits, and the workstation log rotates at 5 MiB with one retained segment.

Workflow and integration diagnostics use a minimum-data boundary independent of
the governed business record. Document metadata audit events retain field keys,
counts, stage, Document, Workflow-instance, and node correlation but never the
before/after field values. Capture Agent failure audit retains its stable failure
code and source without copying the workstation-supplied message. HubSpot webhook
audit retains record/property correlation without the property value. Cloud/email/
drive ingestion, Teams/Power Automate delivery, and CRM/ERP publication persist a
stable error code plus an operation-safe diagnostic instead of raw exception text;
structured logs retain correlation IDs and exception type only. Actual metadata,
participant contact details, provider request data, and retry-safe governed state
remain in their authorized repositories rather than audit or operational telemetry.
The same boundary applies to background infrastructure and workstation diagnostics:
accounting/signing adapters, notification and configuration listeners, repository
governance, capture/AI/document workers, and the Capture Agent log only exception
type plus stable job/session/correlation identifiers. Generic worker failures are
persisted with fixed operation-safe descriptions. Capture Agent heartbeat/failure
reports, scanner responses, console output, and watched-folder error markers do not
copy local exception text, stack traces, device details, or filesystem paths.
Google Drive browsing and connection tests return fixed credential, reachability,
and response diagnostics rather than network exception text. Office preview failures
log only the converter exception type with Document/artifact correlation.
Capture-session Activity records retain source presence/counts and governed hashes,
not workstation-relative paths or caller-supplied batch/external Document identifiers;
watched-folder heartbeat failures use fixed batch/profile descriptions.
CRM and SAP Activities retain the internal link request, immutable source version,
record/object type, and Workflow correlation without duplicating downstream record,
object, or attachment identifiers from their authorized ledgers. Capture manifest
Activity similarly records only that an external batch identifier exists plus bounded
counts. Batch-scan document-processing jobs persist only the capture session ID their
processor reads; email subjects/message IDs and cloud/provider source identifiers stay
in the governed ingestion, execution, and capture records rather than the queue payload.
Capture AI Activity names the bounded classification/extraction/Q&A operation as
`aiOperation`; it does not overload the reserved capability-token metadata name.

Read projections independently protect records written before these producer
boundaries existed. Document Activity always replaces failure text with a fixed
description. Document managers retain value-safe correlation metadata, while keys
associated with tokens, secrets, capabilities, contact values, recipients, payloads,
subjects/messages/bodies, before/after snapshots, object/encryption keys, source paths,
source-batch IDs, and external Document IDs are removed; ordinary readers continue
through the smaller status/outcome allowlist. Legacy downstream record, attachment,
and external-batch identifiers are also removed from the manager projection. Workflow
Runtime summaries expose the failure code but project legacy
failure messages as a fixed description. Integration administration similarly omits
connection/execution continuation cursors, lease and worker identities, item source
keys, and raw legacy error messages. Provider-specific connection tests persist and
return fixed credential/response diagnostics rather than parser exception text.
Integration connection save validation likewise returns a fixed invalid-connection
message after the explicit request validator has run. Document content removal maps
only the two governed business rejections needed for recovery; an unexpected
repository failure is reduced to a fixed removal-rejected response. The unified
OpenAPI contract documents the redacted connection projection and the execution,
item, and health administration surfaces, including fields that are intentionally
null or empty at the API boundary.
QuickBooks status-sync requeue is tenant-bound at the repository contract and SQL
mutation in addition to connection and external-bill identity. A future signed
webhook adapter must pass the tenant derived from its authenticated managed connection;
it cannot schedule another tenant's ledger rows using external identifiers alone.
Workflow connector completion and callback failures accept only code-shaped identifiers
(`A-Z`, `a-z`, digits, dot, underscore, and hyphen, beginning with a letter). Supplied
error descriptions are transport-compatible inputs but are reduced to a fixed
Contentverse failure message before persistence. Governed successful response objects
remain bounded and available only inside the atomic configured field/participant
mapping transaction; job completion clears `response_json` instead of retaining the
full provider payload, and successful jobs replace their no-longer-needed request with
an empty object. Retry and Needs Resolution jobs retain the bounded request because
operator recovery must be able to execute it again. Mapping failures persist a fixed
diagnostic. Historical rows are left untouched for compatibility and require an
explicitly approved retention operation if a deployment chooses to purge them.
Malformed public callback diagnostics return a bounded `400 CallbackInvalid` response
rather than escaping through middleware.

Successful email and SMS outbox completion atomically replaces recipient addresses,
phone numbers, subjects, and bodies with fixed non-sensitive placeholders. Status,
attempt count, idempotency/correlation identity, delivery time, and provider receipt
identity remain available for reconciliation and support. Retry Scheduled and Dead
Lettered rows retain their bounded delivery payload so an operator can recover the
same idempotent job. This applies prospectively when a worker records success;
historical successful rows are not rewritten by migration.
The encrypted recoverable external-request capability remains available only while
the request can still be delivered or reminded. Completion, revocation, expiry,
delivery failure, and no-response closure replace that protected value with an empty
sentinel in the same state transition. The one-way capability hash remains so a
holder of the original token can receive the minimum-data closed-state response.

## Acceptance and pilot record

Use `GET /admin/workflow-runtime/pilot-metrics?from={inclusiveUtc}&to={exclusiveUtc}`
to capture the durable tenant baseline and observed window. The default window is
30 days and the maximum is 366 days. Every read is audited. Recorded manual
touches mean completed human Workflow work items; first-submission completeness
means a submitted requirement is currently accepted without a rejected file or
correction request. Rates are returned as fractions from 0 through 1, and medians are in
seconds. Null rates or medians mean the window contains no qualifying records.

The response deliberately identifies measurements that Contentverse cannot prove
from its Workflow database: employee follow-up outside recorded tasks, controlled
search-authorization correctness, incidents outside enforced referential/unique
constraints, and support requests caused by terminology or configuration. Obtain
those values from the customer's baseline, authorization verification, incident
system, and support system; never replace them with zero.

Run three release scenarios in an isolated tenant:

1. **Small customer:** create the Single approval starter, assign it to a Document
   Type, create a Document, approve it, and confirm one completed instance and
   intact Files/Details/Activity/Work views.
2. **Insurance:** use Insurance evidence review, resolve a claimant, deliver a
   private request, upload multiple governed files, scan/validate/review them,
   complete adjuster approval, and confirm all artifacts remain on one Document.
3. **Existing customer:** open and complete a Workflow activated before migration
   0131; verify its immutable graph/version, repository visibility, Forms intake,
   search, and existing content artifacts are unchanged.

For each pilot record the pre-pilot baseline and observed configuration time,
manual touches, completion time, follow-up volume, evidence completeness and
corrections, search freshness, terminal jobs, duplicate/orphan incidents, and
support contacts. Targets are customer-specific and must not be invented.

## Support bundle

Collect deployment/version identifiers, tenant ID, Workflow/instance/job IDs,
safe error codes, health snapshots, timestamps, and relevant audit event IDs.
Exclude document content, index values, contact details, capabilities, provider
payloads, credentials, and encryption material.
