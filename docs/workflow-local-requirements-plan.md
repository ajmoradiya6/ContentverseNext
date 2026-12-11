# Workflow-local requirements and simplified nodes

## Phase 7A increment: encrypted storage and shared QuickBooks renewal (2026-09-10)

Implemented: AES-GCM tenant/reference-bound credential envelopes, deployment keys outside
the database, durable cross-process renewal ownership, encrypted access-token caching,
latest refresh-token persistence before use, and secret-free start/persist history.
API lookups, connection tests, MCP and the bill worker share the implementation.
Existing Environment references bootstrap into managed encrypted storage on first use;
other providers and immutable Workflow versions remain unchanged. Migration 0172 is required.

Added an administrator-only Vendor Control Center credential-encryption status/directions
screen; it does not expose keys or claim worker access has been verified. Local development
startup supports a DPAPI-protected key outside the repository. Production key provisioning
and backup remain deployment responsibilities. See integration-credential-encryption.md.

Pending within credential administration: guided reauthorization for an interrupted/uncertain
renewal, portal-driven key provisioning/rotation, bulk re-encryption, fleet key-access health
and production secret-manager adapters. Uncertain renewals stay blocked rather than silently
retrying old tokens. This increment is not full vendor key-management UI delivery.
Phase 7B bill ownership/recovery/cancellation, sandbox verification, Phase 8 guided/Marketplace
alignment and Phase 9 hardening remain pending. Verification results are recorded below after
the tests, migration and affected-service restarts finish.

Verification completed: 11 credential encryption/renewal tests (including isolated PostgreSQL
schemas), 15 Workflow API contract tests, 14 QuickBooks bill recovery tests and 3 server-rendered
frontend component tests passed. API, integration worker, Workflow worker and frontend builds
passed; frontend retains its existing large-chunk warning. Migration 0172 applied successfully.
API restarted and Workflow/integration workers started with protected local key support. API,
frontend and identity-service checks returned 200; the vendor encryption endpoint returned 401
without authentication. No browser/UI tests or live QuickBooks requests were performed.

## Phase 7 prerequisite discovered: writable OAuth secret storage (2026-09-10)

Historical audit checkpoint: the storage/renewal prerequisite below is addressed by the newer
Phase 7A increment above; remaining administration and deployment limitations are listed there.

Token-rotation implementation is pending a deployment storage decision. The existing
PostgreSqlSecretValueResolver resolves only Environment references. EncryptedDatabase,
Vault, AzureKeyVault and AwsSecretsManager are accepted reference labels, but are not
implemented by that resolver. Environment variables cannot durably save a rotated token
across the API and integration worker. Do not treat these labels as working vault support.

Recommended next increment: implement encrypted database-backed credential persistence,
with a deployment-managed encryption key outside the database and shared by the API and
worker. Confirm the deployment/key-management choice before provisioning it. Existing
environment references must remain compatible; no plaintext token storage or in-memory-only
rotation workaround is acceptable.

Implementation must include tenant-scoped authorization and encryption context, concurrency
coordination across processes, preservation of all other credential properties (including the
webhook verifier), bounded refresh requests, safe handling of an uncertain refresh/persistence
result, and tests for tenant isolation, races, failed persistence and restarts. Replace both
QuickBooks refresh implementations with the same service. Updating credentials must not
silently change the company binding or bypass the bill recovery checks.

This audit changes documentation only. No credentials were accessed or changed, no migration
was applied, and no service restart is required. OAuth rotation remains unimplemented.

## Phase 7 QuickBooks increment: conservative bill recovery (2026-09-10)

Implemented locally, not yet sandbox-verified:

- First publication uses a stable Intuit requestid derived from the durable bill-link ID.
  Later publication attempts (including pre-existing retries) never issue a create POST. They
  perform one bounded Bill query and look for exactly one original Contentverse marker with
  matching vendor, amount, transaction date and supplied invoice number. No match, conflicting
  results or a voided bill means NeedsAttention; absence in a bounded page is not proof of absence.
- Verified recovery records the existing bill ID/status and a recovery audit event. Transport
  failures remain bounded by the existing attempts; retries only reconcile, even if the initial
  failure occurred before sending. This deliberately sacrifices automatic retry availability
  until durable dispatch/payload snapshots and stronger provider reconciliation are implemented.
- Missing balances/totals no longer default to Paid. Missing identity/sync tokens, inconsistent
  amounts and mismatched returned IDs fail closed. Connection changes after request creation
  block processing conservatively rather than risk reconciling against a different company.
- Existing tenant-scoped bill links and lease/attempt fencing are reused. No migration or
  frontend change is required; the existing accounting-link error projection carries review text.

Verification: 14 new recovery policy tests pass. Configuration suite: 66/67; the unrelated
insurance response-validation test expects InsuranceSensitiveOutputDetected but gets
InsuranceCanonicalResponseInvalid (InsuranceClaimDecisionAndConnectorTests.cs:215).
No provider or browser/UI calls were made. Worker builds and API contract verification are
performed before restarting services; actual sandbox verification remains pending credentials.

Remaining before this QuickBooks phase is complete: secure OAuth refresh-token rotation,
durable company/payload/dispatch snapshots, stronger bounded reconciliation beyond the first
1,000 bills, HTTP fault-injection and database recovery tests, owning Workflow-node/deadline
association (the dedicated bill ledger is not the generic loop job table), authorized internal
recovery controls, provider-supported cancellation policy, and end-to-end sandbox verification.
No automatic bill deletion, refunds or payments were added. Do not represent this increment as
full cancellation support or production-certified financial recovery.

## Agreed next phase: Phase 7 — QuickBooks Online Sandbox recovery (2026-09-10)

Status: originally deferred at the customer's request; implementation resumed on 2026-09-10.
The increment above records completed work and remaining safety requirements. Sandbox registration
and credential configuration have not been performed.
QuickBooks Online Sandbox is the selected test provider; a new Stripe connector is deferred.
Reuse the existing QuickBooks bill integration, Workflow engine, Designer and protected secrets.
Keep shared Workflow capabilities industry-neutral; provider-specific behavior belongs in the connector.

Next implementation sequence:

1. Audit the existing QuickBooks bill publication, OAuth/token persistence, status synchronization,
   retry identity and relationship to Workflow loop cancellation/recovery. Verify current Intuit
   contracts before implementing provider operations. Do not assume the dedicated bill queue is
   already covered by generic integration-job safety fences.
2. Add durable duplicate-bill protection and uncertain-result reconciliation. Preserve one logical
   submission identity across retries; after a lost response, determine whether the bill already
   exists before allowing another submission. Missing or ambiguous evidence goes to assigned
   internal resolution, not blind resubmission.
3. Connect verified bill results to the existing Workflow status and recovery experience. Show
   pending, created, unknown and recorded payment status clearly, with tenant/room authorization,
   optimistic concurrency and audit history. Creating a bill is not transferring money.
4. Implement only verified, provider-supported cancellation/void/delete behavior appropriate to
   the bill's state and the customer's explicit policy. Stopping Contentverse must not claim to
   undo a completed external action. Do not add automatic refunds, real payments or unrestricted
   repeated writes. Unsupported actions remain in internal resolution.
5. Verify retries, lost responses, duplicate callbacks/completions where applicable, concurrent
   workers, deadline races, cancellation refusal, tenant isolation and old-version compatibility.
   Use automated backend/API/component tests and API-based sandbox checks, not browser automation
   or browser UI testing. Apply any required forward-only migration and restart affected services
   at phase completion; report implemented versus remaining work and manual verification steps.

Sandbox prerequisites, to arrange when work resumes: an Intuit developer account, a QuickBooks
Online sandbox company, development OAuth app/consent and company realm ID, protected credentials,
and sample vendor/expense-account records. Do not paste secrets into chat or use a live company.
These prerequisites are not yet confirmed or configured. Local development and mocked tests can
precede access; end-to-end sandbox verification requires the authorized sandbox connection.

Target acceptance example: invoice document -> internal approval -> one sandbox supplier bill ->
read back its recorded status -> reflect the result in Contentverse. Retrying after a lost response
must not create a second bill. An uncertain or non-cancellable result must identify the internal
person/group responsible for resolution.

Later work remains: other providers and safe repeated financial/write operations, additional
governed result formats, Phase 8 guided/Marketplace adoption, and Phase 9 remaining nested/parallel
hardening. QuickBooks verification does not establish safety for every provider or operation.

## Phase 7 increment: repeated read-only integration checks (2026-09-10)

Implemented: an opt-in "Run a new read-only check each loop attempt" checkbox on the existing
integration card. Each workflow iteration gets a distinct durable job; delivery retries keep the
same job ID. The current integration gate cannot consume an older successful job. Integration-result
conditions read the latest saved job. Queue audit and connector lease include iteration identity.
Simulation supports `integration.<nodeKey>.attempt.<number>.outcome` to exercise changing results.

Governance: one owning automatic-deadline sequential loop; no parallel graph or requirement-source
binding to the repeated step. Save, activation and insertion require an active tenant connection
operation with `method: "GET"`, `repeatSafety: "ReadOnly"` and synchronous delivery. The connection
administrator must verify the provider operation has no side effects; GET alone is insufficient.
Declare these properties in Integrations > connection > Advanced Workflow operations. The existing
compatible connector worker is still required; this does not install or invent a provider adapter.
Repeated jobs cannot register callbacks. Existing timeout, cancellation and uncertainty fences remain.

Migration 0170 adds persisted iteration identity and replaces the single-job unique constraint.
All existing jobs receive iteration zero; old activated definitions still reuse that zero job.
No workflow versions or customer definitions are rewritten. Migration applied locally; API and
Workflow/Integration workers rebuilt for the new schema.

Restart verification: API readiness, frontend and login returned HTTP 200; both workers started.
The two failed scheduled actions reported by the worker are pre-existing September 1
EvidenceValidationGate and ExternalRequestGate records, not newly created jobs from this increment.

Verified: 93 backend tests (including duplicate identity, delivery retry, latest gate, blocked POST,
legacy queue behavior and simulation), 15 API contracts, 53 non-browser frontend tests and builds.
No browser/UI testing. Existing frontend large-chunk warning remains.

Phase 7 pending: provider-specific reconciliation/cancellation, safe repeated write/payment actions,
additional governed result formats, and parallel/requirement-source repeated-check ownership.
Phase 8 guided/Marketplace adoption and Phase 9 remaining nested/parallel hardening remain pending.
This supersedes the blanket one-job-per-step limitation only for the explicitly governed read-only mode.

## Phase 7 increment: explicit business-answer mapping (2026-09-09)

Implemented: optional Business answer settings on the existing integration step, with predefined
response-field/answer dropdowns. The existing condition card can check accepted or rejected using
a version 3 preset. Mapping uses the pinned Workflow version; only a canonical category is saved
in the existing integration job response JSON and audit. Raw response data is still discarded.
Execution success and an authorized execution confirmation never imply business acceptance.
Missing, pending, ambiguous or unrecognized answers follow internal review; rejected is a real
business answer, not a transport failure. No new job is created by this condition.

Scope: top-level status/outcome/decision fields and exact lower-case predefined answer values.
This is an opt-in mapping, not provider-specific interpretation or proof of payment settlement.
Other provider formats need a future governed adapter mapping; no arbitrary JSON paths/scripts.
Changing a connection or operation in the Designer clears this mapping for explicit reconfiguration.
Legacy definitions, activated versions and old result rows are not rewritten. No migration needed.

Phase 7 remains in progress: remote provider status checks/cancellation, additional governed
provider formats, and safe per-iteration integration execution/idempotency remain pending.
Phase 8 guided/Marketplace adoption and Phase 9 nested/parallel hardening remain pending.

Verification: 84 focused backend tests passed, including 15 business-result cases, plus the
existing integration response-mapping SQL regression. API contracts: 14/14. Non-browser frontend
tests: 53/53. Frontend, Workflow worker and Integration worker builds passed; the existing large
frontend chunk warning remains. No browser or UI testing was performed.

## Phase 7 increment: saved integration-result conditions (2026-09-09)

Implemented in the existing RepeatUntil card and engine:

- A predefined integration-step selector and final-result selector (operation succeeded or
  confirmed not performed), stored as a version 2 condition preset in versioned Workflow JSON.
- Runtime reads tenant/instance-scoped durable jobs and immutable manual confirmations, not
  caller-supplied condition values. No job means No. Pending/retrying/unknown means Something
  went wrong, with automatic background processing stopped for assigned internal resolution.
- The owning Something went wrong task can confirm an uncertain result under the same
  assignment, room, concurrency and audit protections as the timeout-resolution task.
- Validator requires automatic deadline safety, sequential topology and a direct Internal work
  attention route. Simulation supports successful, missing, pending and uncertain results.
- Existing versions are not rewritten. No database migration is needed for this increment.

Important boundary: integration jobs are currently keyed by step and instance, not iteration.
Returning to that step reuses the saved job; this increment never resends it. Operation success
is not proof of payment settlement or business approval.

Still pending in Phase 7: provider-specific status reconciliation/cancellation, typed business
result mappings, and explicitly governed per-iteration integration execution/idempotency.
Phase 8 guided/Marketplace adoption and Phase 9 remaining nested/parallel hardening remain pending.
This supersedes the earlier pending integration-result preset item, not those provider capabilities.

Verification: 68 focused backend tests passed, followed by 18 integration-result tests after
adding the reserved-metadata/no-job case. API contracts: 13/13. Frontend non-browser tests:
51/51; production frontend and Workflow worker builds passed. Existing large frontend chunk
warning remains. No browser/UI testing was performed.

## Phase 7 increment: verified result and controlled continuation (2026-09-09)

Implemented:

- The owning loop's assigned timeout-resolution participant can record Succeeded or
  NotPerformed, with 10–2,000 characters of verification evidence. Pending/unknown is
  not a final result. Tenant administration alone does not authorize this action.
- The task endpoint checks existing document/room access, task assignment, running
  instance, open task, row version and matching loop ownership. Confirmation and
  task-version update are atomic under the existing instance lock.
- Immutable, unique per-job confirmation uses existing runtime history; migration
  0169 adds the operation kind, uniqueness and mutation protection. Old job status,
  callback capabilities and artifact fences remain untouched. No stopped job is resent.
- Unconfirmed results still block the resolution task and further automation. After
  confirmation, the participant completes the task using its normal choices; the
  existing engine follows authored routes. Confirmation is NOT automatic approval or
  an automatic integration-result mapping, and does not reopen cancelled instances.
- Work panel lists affected step names and confirmed/pending results; only an active
  timeout-resolution assignee sees confirmation controls. Observers see status only.

Still pending in Phase 7: provider-specific status reconciliation/cancellation and
integration-result condition presets/mappings. This increment records an authorized
human's verified result; it does not claim to independently verify the provider.
Phase 8 guided/Marketplace adoption and Phase 9 remaining nested/parallel/OCR/direct
communication ownership and consolidated verification remain as recorded below.
This supersedes the historical "no confirmation/resume UI" limitation below.

Verification: six new policy/SQL confirmation cases pass, covering all three operation
types, required evidence, assignment denial, stale confirmation, tenant isolation,
immutable history and normal task completion without requeuing jobs. All 24 combined
background tests pass after the final projection change. Wider regression: 323/325,
with the same two existing database-fixture failures. API contracts: 13/13. Frontend
non-browser tests: 50/50, with final confirmation component assertions rerun. Frontend
build and API/Workflow worker builds passed (existing frontend large-chunk warning).
Migration 0169 was applied and API/Workflow worker restarted. No browser/UI testing,
provider status claims, activated-definition rewrites or customer confirmations were made.

Where to inspect: open a document's Work tab when it has an uncertain stopped operation
and you are assigned its Time ran out internal task. The "Confirm what happened" card
contains final-result dropdowns and evidence input. After recording all results, refresh
the task data and complete the existing internal task normally. Confirmation alone does
not send anything, approve anything, or complete the workflow.

## Background-operation safety increment (2026-09-09)

Implemented:

- IntegrationAction, WebhookApiCall, RequestSignature and GenerateDocument can be
  used on sequential automatic repeat paths. Time ran out must lead directly to
  Internal work (existing assignment validation still applies). No new engine or
  extra normal cancellation settings.
- Timeout atomically stops owned pending jobs, clears worker leases/callback tokens,
  and records RepeatBackgroundStopped in runtime operation history. Never-dispatched
  work records WorkflowRepeatStopped; previously attempted work conservatively records
  WorkflowRepeatResultUnknown. Completed results and unrelated nodes are preserved.
- Cancelling/terminating an enabled workflow also stops background jobs in its loop
  bodies. Provider requests already sent are NOT claimed to be cancelled remotely.
- Existing Retry cannot requeue these stopped jobs. Late signature callbacks cannot
  revive them. An unknown result blocks further background dispatch in the same instance.
- Forward-only migration 0168 adds transactional generated/signed artifact-commit
  fences and the audit operation kind. A file commit that finishes before timeout
  remains available; a late commit is rejected. Existing generated files can still
  receive ordinary user revisions. No activated graph or customer document is rewritten.
- Work panel explains the stop/review requirement; operations page hides unsafe Retry
  and uses friendly stopped/uncertain labels. Simulation explains the uncertain-result
  case and follows internal resolution without contacting a provider.
- Fixed an existing rejected-repair path that rolled back before disposing its reader.

Remaining limitations, explicitly not implied to be complete:

1. Provider-specific remote cancellation and automated reconciliation, plus an audited
   confirmation UI for clearing an uncertain result and resuming further automation.
   For now the assigned person checks external results manually; stopped jobs stay
   stopped. Do not use a new workflow as a blind retry of an unknown payment/signature.
2. Nested loops, parallel requirement checklists/external requests and complex parallel
   routes remain blocked. OCR/ValidateEvidence and direct SendEmail/Sms remain outside
   automatic loops until their cancellation ownership is implemented.
3. Existing guided compiler recovery-label and loop-reminder dispatcher gaps remain.

Migration is necessary for atomic commit-time protection across the existing document
repository and background workers, not for a second workflow runtime or answer model.

Verification: all 18 new background cases passed in isolated PostgreSQL schemas or
the pure validator/simulator, including callback revocation, both signature providers,
late artifact/lease rejection, no blind repair, tenant-scoped notices, completed/unrelated
work preservation, cancellation and blocking further dispatch after an uncertain result.
The final broader suite passed 317/319; only the two previously recorded fixture
failures remain. All 12 API contract tests and 47 non-browser frontend tests passed.
API, Workflow worker, Integration worker and frontend builds succeeded. Migration 0168
was applied with the checksum-validating migrator. Affected services and frontend were
started; API and frontend returned HTTP 200. The existing local Qwen dependency was
also restored. No browser/UI tests, real provider requests or customer workflow rewrites.

## Simple loop hardening: internal parallel work (2026-09-09)

The pending background items in this historical increment are superseded by the
background-operation safety increment above; provider reconciliation remains pending.

Implemented in this increment:

- The existing automatic deadline supports one split into independent Internal work
  task/approval chains, followed by one Everyone join inside the repeat path. No new
  engine, extra customer cancellation settings or database migration is introduced.
- Validation rejects branch sharing, early branch exits, partial joins, nested
  parallel work, decisions and external requests inside these parallel branches.
  Existing parallel requirement-checklist restrictions remain in place.
- Existing transactional timeout cleanup closes owned unfinished task groups and
  waiting joins. Completed branches remain completed; late task actions cannot restart
  a cancelled branch. All branches must join before another attempt starts.
- Simulation discards queued siblings after automatic timeout and resets owned join
  arrivals for each repeat attempt. Designer help explains the supported case.

Still pending, in dependency order:

1. Background-operation stopping and result reconciliation. Integration connectors
   have no common remote-cancel contract. Never claim a remote action was cancelled:
   stop undispatched work, and require internal resolution for uncertain dispatched
   results without automatic resubmission. Fence late callbacks and admin retries.
2. Generation/signature document-commit fencing before allowing these nodes inside
   automatic loops. Clearing a job lease alone does not prevent a late file commit.
3. Parallel checklist/external-request ownership (currently tied to a single current
   step), nested loops, and more complex parallel branch routes.

These remain activation restrictions, not silently enabled partial functionality.
The customer's loop card stays condition / attempts / deadline / next step; internal
ownership and cancellation machinery must not become extra normal setup questions.

Verification for this increment: 11 new validator/runtime/simulator cases passed,
including both unfinished branches, a completed branch plus waiting join, late
completion rejection, fresh arrivals across attempts and unsafe topology rejection.
The wider PostgreSQL-backed suite passed 299/301, with the same two baseline fixture
failures (`insurance_connector_adapters` missing and `workflow.created_at` missing).
All 12 API contract tests and 47 frontend non-browser tests passed; updated repeat
component assertions were rerun successfully. API, worker and frontend builds passed
(frontend retains its existing large-chunk warning). API and Workflow worker were
restarted. No migration, customer-data rewrite or browser/UI testing was performed.

## Automatic deadline delivery (2026-09-09)

Implemented for supported, exclusively owned repeat paths:

- `automaticDeadlineVersion: "1"` opts a versioned RepeatUntil node into automatic
  overall timeout. New Designer repeat cards enable it; existing drafts expose an
  explicit checkbox. Activated versions and running instances are never rewritten.
- The existing Workflow worker polls the indexed, persisted `workflow_repeat_states`
  deadline before ordinary due actions. This is the durable timer: no additional
  queue, engine or migration is necessary. Overdue enabled instances are picked up
  after restart; normal polling latency applies.
- Routing and cleanup share one database transaction, serialized on the instance.
  Timeout closes the loop's pending internal/group tasks, external requests, repeat
  delays and SLA actions, suppresses pending request communications, and stops queued
  email/SMS deliveries. Existing outboxes without a cancellation status use terminal
  DeadLettered with an explicit timeout reason; request deliveries use Suppressed.
  Already-processing provider deliveries cannot be recalled; revoked links cannot
  reopen the loop. No external operation already performed is undone.
- The pinned TimedOut edge selects what happens next: Internal work, notification,
  document action, integration outside the loop, or an End. No second action picker
  or duplicated action implementation was introduced inside the repeat card.
- Completed work and unrelated parallel branches remain untouched. A recovery exit
  leaving the repeat body retires its automatic deadline so it cannot route twice.
- Late task/request actions are rejected after cancellation/revocation. Concurrent
  workers recheck the state under lock. Transient database races retry on a later
  poll. Other cleanup/routing failures roll back together and expose an instance
  failure recoverable through the existing administrative Retry command.
- Repeat history/audit records timeout; simulator supports
  `repeat.<nodeKey>.timeoutWhileWaiting = "true"`. The automatic deadline preview
  uses that scenario without creating real tasks or sending messages.

Explicit pending gaps discovered during delivery:

1. Nested loops and complex parallel work **inside** a loop remain pending. The later
   internal-parallel increment above supports independent internal-task chains with
   one Everyone join. Shared bodies/exits remain rejected; unrelated parallel branches
   outside the loop are supported and tested.
2. Cancellation/reconciliation of background IntegrationAction, WebhookApiCall,
   RequestSignature, GenerateDocument, OCR/ValidateEvidence and direct SendEmail/Sms
   nodes inside a loop remains pending. Activation gives a friendly diagnostic for
   these automatic paths. Use supported Internal work, External request, timers and
   Notification steps now; integrations may still be connected after Time ran out.
   Complete cancellation ownership in the integration/hardening phases.
3. Guided compiler recovery labels such as "Assign for human resolution" currently
   name End nodes rather than creating assigned work. Correct this in phase 8 and
   adopt automatic deadlines in guided/template generation with honest summaries.
   Do not rewrite installed templates or activated versions silently.
4. Loop-level reminder dispatch remains separate pending work, not implied by this
   automatic deadline feature. Task and External request reminders keep their schedules.

Verification: all 11 new deadline cases passed against isolated PostgreSQL schemas
or the pure validator/simulator. These cover waiting-task expiry, actual pending SLA
reminder suppression, delay cancellation, verified/unverified external requests, late
actions, concurrent workers, legacy compatibility, unrelated branches, cancellation,
and rollback/admin retry. The wider suite passed 288/290; the two unchanged fixture
failures are missing `insurance_connector_adapters` and `workflow.created_at`.
All 12 API contract tests and 47 non-browser frontend compiler/component tests passed.
Production frontend and Workflow worker builds succeeded; frontend retains its known
large-chunk warning. API and Workflow worker restarted; no migration or customer-data
changes were needed. No browser automation or UI testing was performed.
Post-restart readiness: API and frontend returned HTTP 200. Worker is running; its
two existing failed scheduled actions are EvidenceValidationGate and ExternalRequestGate
from 2026-09-01. They were inspected, not retried or changed. The local database has
zero instances with WorkflowAutomaticDeadlineFailed after this deployment.

## Agreed gap tracking and progress reporting (2026-09-09)

- Tell the customer whenever implementation uncovers a missing behavior, limitation,
  dependency or verification failure. Explain the practical effect in plain language.
- Record discovered gaps here with status, affected phase, required work and verification.
  Distinguish incomplete agreed behavior from a proposed new feature. Discuss scope
  additions with the customer before treating them as approved implementation work.
- At each phase end, report what was implemented, what remains pending, test results,
  and whether migrations or service restarts were needed and performed. Do not describe
  a phase or acceptance scenario as fully complete while its required behavior is missing.
- Continue development in dependency order. No browser automation or UI testing.

## Approved item: automatic overall loop deadline

Status: **Implemented for supported paths; advanced ownership gaps remain above.**
Brought forward from phase 9 as the next phase by customer agreement. Full original
acceptance remains pending the explicitly listed advanced cases.

Customer-facing behavior: "Wait at most 3 days for the supplier. When those 3 days
expire, automatically take Time ran out, even if the supplier never responds."
Normal worker polling latency applies; a worker outage must not lose the deadline.

Implementation checklist:

- Use the existing Workflow worker and durable scheduling to detect an expired loop
  without waiting for execution to return to its condition. Do not add another engine.
- Atomically finish that loop through its configured TimedOut route exactly once.
  Safely close only its pending tasks, external requests, repeat delays and reminders;
  do not cancel unrelated parallel work or undo completed external operations.
- Handle races with task completion, late responses, cancellation and other timers.
  Prevent duplicate escalation, notifications or repeated external actions.
- Preserve tenant/room authorization, immutable version references and audit history;
  record why the timeout occurred and provide administrative recovery visibility.
- Define backward-compatible handling for already-running loops explicitly before
  deployment; never silently rewrite activated definitions or delete customer data.
- Verify no-response expiry, waiting human/group tasks, delayed retries, concurrent
  responses, late submissions, restart catch-up, cancellation, isolation and one-time
  timeout routing. Include simulator and API/component contract coverage as applicable.
- Apply a migration only if durable scheduling cannot safely use existing persistence;
  restart affected services after successful verification. Update Designer wording once
  automatic timeout behavior is genuinely supported.

Other already-recorded gaps remain visible: loop-level reminders have no dispatcher
(task/request reminders are separate), and two broader regression fixtures lack schema
objects. Resolve or explicitly disposition these during hardening rather than silently
counting them as complete or expanding reminder behavior without agreement.

## Phase 6 delivery: simpler conditions and bounded repeat (2026-09-09)

- Existing RepeatUntil card now offers predefined local-requirement, selected approval,
  document index-field and date/deadline-field checks. No new engine or runtime node.
- Version 1 `repeatConditionSetupJson` compiles to the existing governed `successCondition`.
  Validation rejects unsupported versions, incomplete selections and inconsistent compiled
  expressions. Field references use stable tenant-scoped IDs; save and activation validate
  availability, sensitivity and type. Runtime fails safely if the field becomes unavailable.
- Approval checks read the selected completed group outcome in the current iteration,
  preserving anyone/everyone/minimum/percentage/sequential policies.
- Named Yes/No and recovery route selectors update normal edges, including the No target.
  Existing same-node return connections and movable edges remain. Expanded recovery labels
  read Maximum attempts reached, Time ran out, and Something went wrong.
- Predefined attempts, time limits and waiting intervals; first attempt stays immediate.
  Raw node keys and governed expressions are under Advanced. Custom legacy settings remain
  intact unless the customer explicitly replaces them. No customer documents were deleted.
- Plain-language preview and five route simulations use the existing simulator. Forced Yes
  for requirements explicitly assumes the selected requirements are complete in simulation
  only; forced No still reaches the governed attempt limit. Other checklist gates remain.
- No migration: presets live in immutable versioned Workflow JSON; existing running instances
  and activated definitions are not rewritten. Upgrade API and Workflow workers together.

**Historical phase 6 limitation (superseded for enabled supported paths above):** the existing loop checks its overall deadline when the
condition executes again. It does not interrupt a waiting human/external task at that instant.
There is no loop-level reminder dispatcher; task and External request reminders retain their
own schedules. The Designer explains this instead of promising automatic interruption.
Deadline interruption/recovery must be covered in the hardening phase before claiming the
full original asynchronous deadline acceptance scenario is complete.

Verification: 70 focused backend tests passed with isolated PostgreSQL schemas, including
new preset contract/validator/simulation, field-isolation and all five group-policy cases;
12 authenticated API contract tests passed. Frontend compiler/component suites pass without
browser automation or UI testing. Production frontend and Workflow worker builds succeeded.
The broader regression run passed 277/279: the same two pre-existing fixture failures remain
(`workflow.created_at` and `insurance_connector_adapters` absent in their test schemas).
No production workaround or tenant-data change was made for those fixture failures.
API and Workflow worker restarted; API readiness and frontend HTTP checks returned 200.

Pending: phase 7 integration-result presets and safe reconciliation/idempotency; phase 8
guided/Marketplace adoption; phase 9 remaining hardening and consolidated customer test guide.

## Assignment cleanup after phase 5 (2026-09-09)

User requested that administrative role selections no longer be exposed, including
Advanced settings. No document or Workflow deletion was necessary.

- Designer assignment choices are explicit users, an existing group, or the initiator.
  Removed new role-based assignment and role-based overdue reassignment choices.
  Existing policies show a non-selectable replacement prompt instead of offering
  administrative roles; saved/running definitions are not silently rewritten.
- Manual start and termination no longer offer an administrative-role choice.
  Newly generated, palette-created and example-start steps default termination to
  the initiator. Existing version policies remain intact until explicitly edited.
- Reminder/overdue recipient controls no longer invite raw role-code input.
  The initiator is available; existing custom recipients remain preserved with a
  replacement prompt. Explicitly assigned Internal work can handle human resolution.
- Removed administrator/owner shortcuts from both people pickers. Removed the
  administrator room-scope bypass from stable Users/Group runtime resolution and
  configured External request exception-owner validation. Administrator status alone
  does not satisfy room eligibility. Actual document read/action checks remain
  enforced by the existing API/document authorization layer; choosing a user or
  group does not grant repository permissions.
- Legacy engine/API contracts are retained for existing definitions, not offered as
  new Designer choices. No tenant data, documents or running instances were deleted.

Verification: 52 focused backend/guided/external-request tests passed, including
direct-user and group cases with an administrator lacking room scope. Ten focused
component/helper tests passed, including administrator/owner picker exclusions and
absence of role choices. API, worker and frontend builds passed. No migration is
required; affected API/worker services were rebuilt and restarted. No browser testing.

The next planned phase remains conditions/repeat simplification; this cleanup does
not add another engine or change the remaining phase order.

## Current delivery: phase 5 — combined Internal work (2026-09-09)

Implemented the agreed single Internal work card with Task, Approval or Both.
No additional engine, hosted-form verification, integration/payment behavior or
Marketplace upgrade is included in this phase.

- The simple palette now presents Internal work. Separate Human task and Approval
  remain under Advanced internal steps and existing definitions remain untouched.
- Top-to-bottom settings cover instructions, existing internal users/groups,
  completion/rejection policies, optional local requirements, deadline/reminder,
  routes and expandable advanced policies. Requirements are not mandatory.
- Both means an ordinary HumanTask followed immediately by an ordinary Approval.
  Even the same person makes two explicit actions. Copying assignees copies stable
  user/group bindings, not completion, deadline, signature or rejection settings.
  Group assignment does not promise the same person will perform both stages.
- Existing Anyone, Everyone, Minimum, Percentage and Sequential policies execute
  in the existing engine. New optional participantSequence orders only already
  eligible participants; it cannot grant tenant/room access. New group members
  follow the configured order. Old definitions without this key retain old ordering.
- Local item Fulfil/Review selections reuse the existing checklist and per-item
  review/correction runtime. Item review still requires an Anyone human task;
  multi-person approval has its independent approval stage and group threshold.
- One collapsed card exposes named Complete or Approved/Rejected outlets. Expand
  its existing steps, return to the card, or ungroup without changing execution.
  Mode changes preserve retained nodes and protect requirement references and
  explicit approval routes instead of silently deleting their meaning.
- Optional taskInstructions are read from the running instance's immutable version
  and shown with its task. No work-item table migration is needed.
- Existing SLA policies remain authoritative. The simple reminder enables one
  reminder to the initiator; advanced recipient/overdue policies remain available.
  Correction attempts belong to the existing bounded Condition with repeat.
- Server validation verifies the V1 block against its executable sequence, including
  entry/exit boundaries. Simulation accepts task.<nodeKey>.outcome overrides while
  retaining the older task.outcome fallback. Designer problem links select the card.

Contract and compatibility:

Internal work is existing graph.authoring.blocks metadata with blockType internal-work,
blockVersion 1 and configuration.mode Task/Approval/Both. Nodes remain HumanTask and
Approval. Assignments, approvals, audit, snapshots, cancellation, recovery and activation
remain owned by existing infrastructure. No saved active versions or running instances
were rewritten. No migration is required; rebuild/restart API and Workflow worker.

Main files: WorkflowInternalWorkPolicy.cs, WorkflowDefinitionValidator.cs,
WorkflowRequirementRuntimeValidator.cs, WorkflowSimulator.cs, WorkflowModels.cs,
PostgreSqlWorkflowRuntimeRepository.cs, WorkflowsPage.tsx,
components/workflows/internal-work-setup.ts, InternalWorkConfiguration.tsx,
DocumentWorkPanel.tsx, types.ts and openapi-unified-document-workflow.yaml.

Verification checkpoint:

- 13 focused backend tests passed, including six isolated PostgreSQL cases for
  independent task/approval completion, all five group policies, access isolation,
  configured sequential order, same-person rejection and pinned-version instructions.
- Broader Workflow regression: 247 passed and the same two older fixture failures
  (missing insurance_connector_adapters; missing workflows.created_at). The additional
  immutable-version/rejection test was run in the focused set after this broad run.
- 29 focused API/privacy/Marketplace contract tests passed.
- All 36 frontend component/helper checks and the final production build passed.
  Existing large-bundle warnings remain. API and worker builds passed.
- API and Workflow worker were rebuilt and restarted locally. API readiness and
  frontend availability returned 200. Worker startup/process identity was verified.
  Its two existing failed actions were confirmed read-only as EvidenceValidationGate
  and ExternalRequestGate, both created September 1; they were not manually retried,
  edited or terminated by this phase. No database migration was required or applied.
- No browser skill, browser automation, UI testing or live test email was used.

Remaining in dependency order:

6. Customer-friendly conditions/repeat presets and explicit exit behavior.
7. Governed integration outcomes and reconciliation/idempotency bindings.
8. Guided generation and forward-only Marketplace alignment with simplified cards.
9. Final hardening and the consolidated customer test guide.

Earlier sections below are historical checkpoints, not pending work for this phase.

## Additional agreed phase 4a: node-level first invitations (2026-09-09)

User-approved addition to the existing sequence; it does not replace any later phase.
Verification is inside the External request node only. No hosted-form verification,
separate verification node, manual participant setup or separate Workflow engine.

Implemented behavior:

1. On reaching External request, resolve the fixed or mapped Document Type email.
   If selected requirements remain, queue an immediate neutral private invitation.
   New recipients get document/instance-scoped contact records without inventing
   verified status or consent. Existing opt-outs and contact restrictions remain enforced.
2. GET opens only a neutral verification screen. An explicit confirmation POST verifies
   possession of that private invitation for this request, not real-world identity,
   a general tenant login, global contact verification or marketing consent.
3. Return the task on the same page immediately. Only the configured requested actions
   become available. Verification alone does not fulfil requirements or complete a task.
4. Preserve the original deadline, expiry, reminder schedule and reminder count. Verification
   is not another correction attempt. Reminders continue until submission/closure, and
   the existing NoResponse/DeliveryFailed routing and internal owner handle problems.
5. Reject expired/revoked requests, changed/retired recipient fields, changed contacts,
   withdrawn consent and stale Workflow/node/iteration bindings. Protect both submission
   and the atomic supporting-file commit, not just the public screen.

Implementation: additive invitation-binding V1 in the existing server-owned request
snapshot; migration 0167 stores the request-specific verification timestamp and shares
recipient/access guards. Older snapshots without the invitation binding retain their
previous behavior; no activated definition or running request is rewritten. Email
templates for these invitations remain neutral and cannot expose task/document details
before verification. Proof remains possession of an emailed bearer link; a forwarded
link or incorrectly entered valid address does not establish the intended person's identity.

Delivery completed: runtime/API/public card, security/compatibility tests and OpenAPI.
Migration `0167_workflow_external_invitation_verification_postgresql.sql` was applied
locally using the checksum-validating migrator. API and Workflow worker were rebuilt
and restarted; API readiness and frontend returned 200, the worker process/startup was
confirmed, and an unknown invitation verification request returned 404. Frontend uses
the existing development server; its production build also passed. Deploy migration
before upgrading the full API/worker fleet; old request snapshots retain old semantics.

Verification results:

- 235 Workflow tests passed, including 30 isolated configured-request database cases.
  Coverage includes explicit verification (GET cannot verify), immediate task projection,
  submission/upload guards, repeated confirmation audit idempotency, unchanged deadlines
  and reminders, neutral email queueing without sending, new recipient isolation and
  changed/retired recipient field rejection.
- 28 API/privacy/attachment/Marketplace tests and 28 pure/component tests passed.
  API, worker and frontend builds passed; existing frontend bundle warnings remain.
- The same two older broad-suite fixture failures remain: missing
  `insurance_connector_adapters` in the generation-health test, and missing
  `workflows.created_at` in the metrics test. Report:
  `tests/Contentverse.Modules.Workflows.Tests/TestResults/invitation-regression.trx`.
- The two previously recorded September 1 failed scheduled gates remain unchanged.
  They were not manually retried, edited or terminated as part of this feature.
- No browser/UI automation or live test emails. No hosted form behavior changed.

Next remains phase 5 Internal work, then conditions/repeat, integration outcomes,
guided/Marketplace alignment and hardening. No form-verification phase is planned.

## Previous delivery: combined External request runtime (2026-09-09)

Phase 4 now connects the agreed card to the existing request, capability, document,
checklist, scheduler and Workflow runtime. Earlier checkpoints below are historical.
No Internal work merge, payment behavior, Marketplace upgrade, new engine or unrestricted
loop was added in this delivery.

Implemented:

- Fixed-email or stable Document Type email-field recipient resolution on each document.
- Explicit field-update, requested-document, answer and confirmation permissions.
  Public responses expose only selected items and instructions, never the recipient,
  raw configuration, field mappings or existing document contents. Closed requests
  omit their inputs. A changed route/capability resets the public form's local state.
- Selected-field updates use stable IDs, current type/policy checks and atomic metadata
  insertion/update. Sensitive, unique, retired, incompatible and out-of-scope fields
  are rejected, including policy changes after dispatch.
- Separate upload slots for selected document requirements. Uploads use the existing
  atomic supporting-file path and capability lease, remain partial, and require an
  explicit final response. Required files must still be in the current document revision.
- Submission replay protection, iteration-specific request identity, common checklist
  progress, internal review and correction instructions. Accepted items are retained;
  later rounds request only missing/rejected items. Superseded request envelopes retain
  their file/history records and no longer count as outstanding evidence.
- Strict reminder caps and overall deadline. After the final reminder, one configured
  reminder interval is allowed for a response, capped by the earlier overall deadline;
  the existing processor then takes NoResponse. No further reminder is scheduled.
- Completed, NoResponse and DeliveryFailed routing, stable internal exception-owner
  notifications, tenant/room binding validation, cancellation and existing audit/recovery.
- Activation readiness and side-effect-free simulation support configured collection.
  External outcomes can be simulated with `external.<nodeKey>.outcome`; existing
  requirement scenarios exercise accepted/corrected/limit/timeout/attention loops.
  Legacy configurations remain unchanged; unsupported requirement kinds remain gated.

Delivery-policy limit (not bypassed): the address must match an **existing verified
primary email contact on the same document**, with an active participant and
Granted/NotRequired consent. A configured address does not create a verified identity
or invent consent. Missing/invalid/unverified recipients take DeliveryFailed and notify
the internal owner. An initial invitation to a previously unverified address remains
pending an explicit delivery-policy decision. The card explains this prerequisite.

Migration and deployment:

- Applied forward-only migration `0166_configured_external_request_iterations_postgresql.sql`
  locally using the standard checksum-validating migrator. It retains legacy
  instance/node/correction-round uniqueness with a filtered index and adds separate
  instance/node/iteration uniqueness for opted-in snapshots. No Workflow JSON or
  running instance was rewritten; no existing migration was modified.
- Rebuilt/restarted API and Workflow worker. API `/health/ready` and frontend returned
  HTTP 200; worker startup and process were confirmed. The frontend uses its existing
  development server. Upgrade the whole API/worker fleet after migration before using
  newly activated configured requests; do not downgrade workers while these run.

Verification:

- 71 targeted contract/runtime/authorization/legacy tests passed before final regression.
- Final broader Workflow run: 227 passed, 2 failed. Remaining failures are older fixture
  omissions: `Generation_queue_leases_retries_and_completes_durably` lacks
  `insurance_connector_adapters`; `Participant_and_evidence_mutations_are_tenant_isolated_concurrent_audited_and_projected`
  lacks `workflows.created_at` for existing metrics queries. Those unrelated
  production paths were not changed. Report: `tests/Contentverse.Modules.Workflows.Tests/TestResults/external-phase-regression.trx`.
- 27 API/privacy/attachment/Marketplace contract tests and 26 pure/component tests passed.
- API, worker and frontend builds passed; existing frontend bundle-size warnings remain.
- No browser/UI automation, live test emails, customer-workflow activation or financial
  operation was performed. Database tests used isolated schemas, removed afterward.
- The worker still reports two pre-existing failed scheduled gates dated September 1
  (EvidenceValidationGate and ExternalRequestGate). They were inspected read-only;
  customer instances were not edited, retried manually or terminated for this phase.

Next agreed phase: **Internal work**, one configurable task / approval / both card over
existing task/approval execution and assignment/group policies. After that: condition
presets, integration outcomes, guided/Marketplace alignment and final hardening.
Signature/integration-result requirements, parallel checklist flows, per-item multi-person
review and arbitrary hosted-form attachment mapping remain pending as recorded below.
Manual end-to-end testing guidance is deferred until the development sequence is ready.

## Previous delivery: internal requirement tracking (2026-09-09)

The foundation checkpoint below is historical. Internal, sequential requirement
tracking is now implemented in the existing runtime. Activation and simulation
share a fail-closed readiness validator rather than the former blanket draft gate.
An incomplete definition may still be saved as a draft.

Implemented:

- Dropdown bindings for each item's collection/fulfilment and optional review
  step, plus a list-level Condition with repeat selection. Changing a type removes
  incompatible bindings; list checks follow additions and required/optional changes.
- Per-instance Missing, AwaitingReview, Accepted, Completed and ChangesRequested
  state. Accepted answers remain accepted across correction rounds; only rejected
  answers require resubmission. Unchanged rejected answers/files are rejected.
- Work panel submission, file matching, confirmation, item acceptance and correction
  instructions. These actions do not implicitly complete the task: use Complete
  after the required submissions/decisions are finished.
- Existing document metadata is recognized through stable field IDs. An explicit
  option recognizes the primary uploaded file. Field changes or a new file revision
  reopen review; completed instances retain their historical state.
- Existing task/group completion determines InternalTask and Approval progress.
  The new submission endpoint cannot impersonate approval or provider outcomes.
- Required items gate their chosen later checkpoint and successful Workflow End.
  A bound Repeat Until evaluates the same items, keeping existing attempt limits,
  deadlines, scheduler, failure routes, cancellation and recovery mechanisms.
- Five dropdown simulation scenarios: accept, correct once, limit, timeout and
  needs attention. Simulation is hypothetical and never calls a provider.
- New authenticated task-scoped requirement endpoint, document/task/item concurrency,
  same-document current-file checks, and append-only requirement history plus audit.

Migration `0165_workflow_requirement_progress_postgresql.sql` is additive and was
applied locally with the standard checksum-validated migrator. Mutable progress
cannot safely be stored in immutable activated Workflow JSON. No tenant definition,
Marketplace pack or running instance was rewritten. Deploy this migration before
upgrading API and workflow workers; upgrade the whole fleet before activating a
new requirement workflow. Do not downgrade workers while those versions are live.

Still intentionally unavailable in this slice:

- Simplified merged External request and Internal work cards (next node phases).
- External collection bindings, signature/integration-result requirement completion,
  and parallel checklist flows; these remain blocked at activation/simulation.
- Per-item multi-person review aggregation. Use a single-completer review task;
  existing group approval remains separate.
- Arbitrary hosted-form attachment-to-requirement mapping. Initial metadata and
  an explicitly selected primary file are supported; other files are matched by
  an internal collector. No inference from filename or domain-specific labels.

### Manual verification (no browser automation was performed)

1. Open `http://localhost:5173/administration/configuration/workflows` and create
   a separate test draft. Do not modify an activated customer version for testing.
2. In Designer, add Start, Condition with repeat, Collect (Human task), Review
   (Human task), a successful End and an unsuccessful End. Assign Collect and
   Review to real tenant users/groups through their existing assignment controls.
3. Connect Start to Condition; No/Repeat to Collect; Collect to Review; Review
   back to the same Condition; Yes/Continue to successful End. Route Limit,
   Deadline and Attention to human resolution or an End with Rejected outcome.
   Set three attempts, a seven-day deadline, and zero delay for this quick test.
4. Open Requirements (optional), create a list, and add two Answer a question
   items. Choose Reviewed and accepted. Select Collect as fulfiller and Review as
   reviewer for each. Select the Condition as the list's checking step. Leave
   Needed before which step unset for this test (successful End still checks all
   required items). Review and fix any linked validation messages.
5. Save. In Designer > Simulation select Corrections are requested, then accepted
   and run. Also try limit, timeout and attention scenarios. Save and activate.
6. Assign the Workflow to a test Document Type, choose Manual start, create a NEW
   test document, and click Start workflow in its Work tab.
7. As the collector, submit both answers and Complete the task. As the reviewer,
   accept one item, request a correction for the other (give instructions), then
   Complete the review. The same condition loops back to Collect; the accepted
   item stays accepted. Correct only the second item and complete both tasks.
8. Verify the Workflow finishes after acceptance. A refresh or repeated click
   cannot duplicate an accepted update; stale tabs must refresh before acting.

For documents, use Provide a document and explicitly match an uploaded supporting
file (or select Use primary file). For index fields, use Update document information
and select the Document Type/field. For a form-first review, connect Start to Review
before the Condition: review-only steps skip automatically when nothing awaits
review, so missing items reach collection and supplied items can be reviewed first.

Verification uses contract/policy tests, isolated PostgreSQL schemas, component
rendering tests and builds. It does not use UI/browser testing. The isolated test
schemas are removed after each test; customer documents are never test fixtures.

Runtime checkpoint verification: 173 Workflow tests passed (164 non-database plus
nine isolated database cases covering corrections, source revisions, stable user
authorization, all five group policies and cancellation); 39 API/Marketplace/
privacy/attachment contract tests and 12 frontend tests passed. API and worker
builds and the frontend production build passed; existing bundle-size warnings
remain. Local API readiness, frontend and Keycloak discovery returned 200; both
the catalog and requirement mutation endpoints returned 401 without authentication.
Services started: API, workflow worker, frontend, Keycloak and the existing Qwen
dependency; PostgreSQL was already running. Two older September 1 scheduled
EvidenceValidationGate/ExternalRequestGate entries still report generic failures;
they have no requirement definitions and were not edited or manually retried here.

## Decision and scope (2026-09-08)

Requirements are optional and belong to an immutable Workflow version. They are not
a tenant-global checklist and do not introduce another execution engine. A basic
Start / task / End graph continues to work without any requirement metadata.

The first delivery is the versioned contract, validation, and an optional draft
editor. Checklists cannot activate or simulate until runtime consumption is
implemented. This explicit gate prevents configured requirements being silently
ignored. Existing activated versions and running instances are not rewritten.

## Audit and affected files

| Area | Existing implementation and extension point |
| --- | --- |
| Definitions | `src/Contentverse.Modules.Workflows/WorkflowModels.cs`: normal graph, optional authoring metadata, versioned definition and optimistic-concurrency commands. Add an optional top-level `requirements` contract, omitted when absent to preserve old serialization. |
| Validation | `WorkflowDefinitionValidator.cs`: graph/assignment/repeat/common-node validation. Add a focused requirement validator with friendly setting paths; validate stable references and completion/type compatibility. |
| Persistence | `src/Contentverse.Infrastructure.PostgreSql/PostgreSqlWorkflowRepository.cs`: tenant-scoped draft JSON, transactionally locked activation, immutable activated revisions. Save new configuration in the same JSON and gate activation at repository level. |
| Runtime | `PostgreSqlWorkflowRuntimeRepository.cs`: existing task, scheduler, repeat and audit execution. Later consume requirements here, never in a second scheduler or engine. |
| Submissions | `PostgreSqlUnifiedDocumentWorkflowRepository.cs` and `UnifiedDocumentWorkflowModels.cs`: evidence, participant, external information and review state already exist. Reuse these when implementing per-item progress and link acceptance to the submitted revision. |
| API | `src/Contentverse.Api/WorkflowEndpoints.cs`: tenant-admin authorization, save/validate/simulate/activate. Add an authenticated predefined-type catalog; keep requirements on existing draft endpoints. |
| Forms | `src/Contentverse.Modules.Forms/FormModels.cs`, `PublicFormModels.cs`, `FormSubmissionFinalizationPolicy.cs`: later map initial fields/uploads to Workflow requirement IDs without assuming presence equals acceptance. |
| Integrations | Existing IntegrationAction/WebhookApiCall/signature and callback paths remain responsible for external operations; requirement checks observe their verified result. Payment uncertainty must reconcile before any new submission. |
| Designer | `src/Contentverse.Web/src/pages/WorkflowsPage.tsx`, `src/types.ts`: add optional Requirements tab using existing controls, not another canvas. New component isolates checklist authoring from the large Designer page. |
| Regeneration | `GuidedWorkflowCompiler.cs`: preserve checklist IDs and remap node references; report unresolved references instead of dropping customer requirements. |
| Marketplace | `FirstPartyMarketplacePackCatalog.cs`, `MarketplaceSetupPlanBuilder.cs`: later forward-only pack versions use simplified cards; no historical manifest or tenant copy is overwritten. |
| API documentation | `docs/openapi-unified-document-workflow.yaml`: graph extension, catalog and rollout restriction. |

## Contract rules

- Envelope version 1, workflow-local stable list and item GUIDs; list/item order is
  display order. No tenant ID supplied inside the envelope: ownership comes from
  the containing Workflow and its existing authorized repository operation.
- Eight predefined types: information update, document, answer, confirmation,
  internal task, approval, signature, integration result.
- Completion rules are type-specific. A user submission cannot masquerade as a
  provider-confirmed signature or integration result.
- A field selection stores Document Type and field GUIDs, not editable labels.
- A list may identify the stage before which it is needed. Bindings identify a
  node, a local list, an explicit subset of items and Fulfil/Review/Check purpose.
  Binding runtime semantics and assignment settings arrive with the corresponding
  node phases; list authoring alone is not execution.
- Limits: 20 lists, 50 items per list, 200 items total, 100 bindings; configuration
  still falls under the existing 1 MB graph limit.
- Direct node setup will create/use the same item contracts automatically. It
  must not duplicate approvals or maintain a second checklist.

## Dependency checklist

1. Foundation: contracts, type catalog, validation, serialization compatibility,
   activation/simulation guard, preservation on regeneration.
2. Optional authoring: list/item creation, predefined selections, Document Type
   field picker, completion choices, reorder/remove and friendly diagnostics.
3. Runtime: per-instance progress, form mapping, revision-aware acceptance,
   partial corrections, audit and concurrency. Decide on incremental SQL only
   after mapping to existing evidence/information/task persistence.
4. External request: one card with recipient, requested items, scoped permissions,
   instructions, reminders, expiry and internal exception owner.
   Additional agreed phase 4a: first invitations and request-specific verification
   inside this node, immediate task access after confirmation, unchanged deadlines,
   no form-submission verification. Complete before proceeding to Internal work.
5. Internal work (implemented; see current delivery): task/approval/both modes over existing nodes and group policies;
   per-item decisions, independent approval and assignment snapshots.
6. Conditions/repeat: requirement, approval, field and date presets; governed loops
   and explicit exits. Automatic overall deadlines are delivered for supported paths
   above. Advanced cancellation ownership remains pending; integration presets follow phase 7.
7. Integration outcomes: successful/rejected/transient/unknown tests, reconciliation
   and idempotency; no live financial operations in verification.
8. Guided/Marketplace: optional lists, simplified compiled nodes, forward-only packs.
9. Hardening: remaining automatic-deadline ownership gaps above; tenant/room isolation,
   API contracts, compatibility, outstanding gap disposition and documentation.

## Migration, rollback and verification

No migration for authoring: JSON is already versioned. Do not remove the execution
guard until the exact new contract is handled by both runtime and simulation.
Older binaries must not be used to activate new-contract drafts (rolling deployment
requires upgrade of API/worker fleet before enabling execution). No downgrade may
resave new-contract drafts with a serializer that drops unknown properties.

Run contract/validator/regeneration/simulation tests and frontend component-level
checks plus production build; no browser automation or UI testing. Later phases
add database integration tests for progress, authorization, failure recovery and
idempotency. Restart only affected local services after successful builds and
report health, migrations, limitations and manual UI verification steps.

## First delivery checkpoint (2026-09-09)

Implemented the versioned requirement envelope and eight-type catalog, optional
Requirements tab, list/item ordering and removal confirmation, stable field
selection, structural/tenant-field validation, repository-level activation gate,
simulation gate, and preservation/remapping during guided regeneration. Fixed
Designer save normalization to retain graph extensions (including pre-existing
block authoring metadata) instead of retaining only nodes and edges.

This is the foundation and first authoring slice of phases 1–2, not the complete
runtime feature. Node-level checklist selection/inline creation, responsible-party
configuration, request permissions, item-level runtime progress, form mappings,
and simplified merged cards remain pending. The displayed Before step selection
is planning metadata until checkpoint enforcement is implemented. Nonempty lists
intentionally prevent activation and simulation during this staged rollout.

Verification completed:

- 152 non-PostgreSQL Workflow tests passed.
- 17 API contract/attachment/privacy tests passed.
- 27 Marketplace catalog/setup/API contract tests passed.
- 9 frontend component-rendering/pure-authoring tests passed.
- Frontend production build and API test build passed. Existing large-bundle
  warnings remain; this checkpoint does not change bundling strategy.
- API readiness, frontend, and Keycloak realm discovery returned HTTP 200.
  Unauthenticated requirement-catalog access returned HTTP 401.
- PostgreSQL integration suites and browser/UI automation were not run. No
  migration was necessary. No customer Workflow was edited or activated for testing.

Manual review:

1. Open `http://localhost:5173/administration/configuration/workflows` and sign in.
2. Create a test Workflow from Single approval (or open a draft).
3. Open Requirements (optional), add a named list and choose a requirement type.
4. For an information update, select a Document Type and an existing field. For
   documents/questions/tasks, provide the requested name or question. Choose the
   completion rule; add and reorder a second requirement.
5. Save, leave the editor, and reopen the Workflow to check the stored list.
6. Expect the explicit draft-only notice and disabled Activate button for this
   new checklist draft. The old active revision, if any, remains unchanged.
7. Remove the list from the draft (confirm removal) and save to return to the
   ordinary no-checklist authoring/activation path. This does not delete documents.

Services brought up for inspection: API, frontend, Keycloak and the API startup's
existing Qwen dependency. PostgreSQL was already running. Other worker services
were not needed for this authoring-only checkpoint and were not started.

## Combined External request authoring checkpoint (2026-09-09)

Scope: the agreed single External request configuration card, not Internal work,
payment handling, Marketplace changes or a second execution engine.

Implemented:

- Version 1 `configuration.externalRequestSetupJson` in the normal Workflow graph.
- Recipient dropdown: fixed email or stable Document Type email-field IDs.
- Opt-in checkboxes for index updates, documents, answers and confirmations.
- Inline requirement creation/selection, index-field picker and internal review-step
  selection. Items reuse workflow-local lists and bindings; switching an option off
  removes that request's collection bindings without deleting shared requirements.
- Bounded reminders/deadline, instructions and stable user/group problem-owner selection.
- Friendly structural validation, unsupported-version protection and explicit
  `ExternalRequestSetupDraftOnly` activation/simulation gate, even without a checklist.
- Existing legacy external nodes and all activated versions retain their prior settings.

Not complete: combined-request sending, public response/upload permission enforcement,
runtime progress ingestion, exception notifications, tenant/room resolution of the
new recipient/owner configuration and runtime integration tests. Do not remove the
gate or imply the editor's saved permissions are executable until all are verified.

Delivery-policy blocker: local safety review rejected sending invitation links to
newly configured unverified contacts. Existing verified-contact enforcement remains
unchanged. Approval is needed for whether an administrator may initiate a restricted
secure-link invitation to the configured address before contact verification.
Wrongly entered addresses could otherwise receive request instructions; possession
of a link must never confer access to unrelated fields or existing documents.
Unfinished runtime/public-endpoint changes were removed, not shipped behind the card.

Manual configuration review (no browser automation performed):

1. Open `http://localhost:5173/administration/configuration/workflows`.
2. Open a test draft and add a new **External request** node.
3. Inspect its five numbered configuration sections. Choose a recipient source.
4. Enable only the requested actions. Add a document/question or choose a field.
5. Choose submission-only completion, or select an existing internal review task.
6. Set reminder/deadline values and the internal user/group who handles problems.
7. Connect Completed plus NoResponse/DeliveryFailed (or a governed default recovery
   route), save and reopen the draft. An unfinished required setting can block saving.
8. Expect the draft-only notice and disabled activation; no email is sent by this test.

No database migration is needed for this authoring checkpoint. Runtime and data
changes are intentionally deferred until the delivery policy is resolved.

Verification for this checkpoint: 186 non-database Workflow tests, 16 targeted API
contract/Marketplace tests and 22 frontend component/pure-authoring tests passed.
Frontend production build passed with existing bundle-size warnings. API was
rebuilt/restarted; frontend uses its existing development server. No browser/UI
testing or live external email was performed. OpenAPI schema was updated, but an
independent YAML-parser check was unavailable on this host (parser not installed).
