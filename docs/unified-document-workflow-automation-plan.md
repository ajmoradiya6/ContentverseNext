# Contentverse Next Unified Document Workflow Automation Plan

Status: **Final product direction for implementation planning**
Last updated: **2026-08-20**

Implementation status: **Phases 0–6 development complete; Phase 2 authenticated verification, Phase 5 connector/insurance verification, and Phase 6 GA verification remain in progress**. The dependency-aware delivery
checklist and baseline requirement mapping are maintained in
[`unified-document-workflow-implementation-checklist.md`](unified-document-workflow-implementation-checklist.md).
The product decisions in this plan remain unchanged.

## 1. Executive decision

Contentverse Next will retain one primary customer concept: the **Document**.

A Contentverse Document will be able to remain a traditional managed document or
become a complete automated work record containing files, customer-defined index
fields, one workflow, participants, evidence requirements, tasks, communications,
and audit history.

The product will not introduce a separate user-facing Case repository, Case
Designer, or Case Workflow. Customers will use the same repository, Document
Types, viewer, search, and Workflow Designer for both simple and advanced
automation.

The product promise is:

> Every Contentverse Document can move from simple review to end-to-end workflow
> automation without forcing the customer to learn a separate case-management
> product.

## 2. Final product principles

1. **One repository:** Documents remain in the existing File Explorer-style
   repository and folder hierarchy.
2. **One Document concept:** There is no separate customer-facing Case object.
3. **One Workflow Designer:** The same designer supports a two-step approval and
   a complex multi-party workflow.
4. **One active workflow owner:** A document has at most one active workflow
   instance at a time. Its files do not start competing workflows.
5. **Progressive complexity:** Customers see simple capabilities first and enable
   advanced nodes only when needed.
6. **Customer-controlled configuration:** Administrators define Document Types,
   index fields, field behavior, workflow, participants, evidence requirements,
   notifications, and integrations.
7. **Structured internals, simple UI:** Repeating information such as participants
   and evidence requirements is stored as related records, while the UI presents
   it as part of one Document.
8. **Unified search:** Custom fields, workflow state, participants, evidence, and
   deadlines are searchable through one Advanced Search experience.
9. **Provider-neutral integrations:** Contentverse orchestrates signing,
   communication, and external systems through replaceable adapters.
10. **Human decisions remain human:** Follow-ups, collection, reminders, routing,
    classification, and status updates are automated; configured decisions remain
    with authorized people.

## 3. What a Contentverse Document means

The workflow belongs to the **Document Record**, not directly to a PDF, Word file,
or other binary.

```text
Contentverse Document Record
|- Document Type and identity
|- Logical repository folder
|- Primary file, optional
|- Supporting files and evidence
|- Customer-defined index fields
|- System-managed searchable fields
|- One selected workflow and its runtime instance
|- Participants and contact preferences
|- Evidence requirements and their status
|- Human tasks and decisions
|- External requests and communications
|- Versions, retention, permissions, and audit history
```

A Document Record may start with:

- an uploaded file;
- a submitted Contentverse Form;
- an inbound email;
- a scanner or batch import;
- an API or integration event;
- a user-created metadata-only record; or
- a secure external invitation.

The primary file is optional because some work begins before any file exists.
For example, a telephone claim may create the Document Record first and collect
the claim form and supporting evidence later.

Multiple files are governed through the existing compound-document and immutable
version model. Files are not copied into a second case repository.

## 4. Customer experience

### 4.1 Repository

The repository remains the single starting point:

```text
Repository
|- Contracts
|  |- CON-2026-0041 - Northwind Renewal
|- Insurance Claims
|  |- CLM-10428 - John Smith
|- Employee Onboarding
|  |- EMP-00819 - Maria Garcia
|- Accounts Payable
   |- INV-77631 - Contoso
```

Each row is a Document Record. Optional columns can show:

- Document Type;
- workflow status;
- current workflow stage;
- owner;
- current assignee;
- due date or SLA state;
- evidence completion;
- external-response status; and
- last activity.

A simple document does not display unused advanced information.

### 4.2 Document viewer and inspector

The existing viewer remains the focused working surface. The recommended
inspector tabs are:

```text
[Work] [Details] [Activity] [Files]
```

The **Work** tab adapts to the document.

For a simple approval:

```text
Waiting for manager approval
Due tomorrow

[Approve] [Reject]
```

For an advanced insurance workflow:

```text
Stage: Evidence Collection
Owner: Sarah Patel
Evidence: 6 of 8 complete
External response: Waiting for claimant
Due: Tomorrow

[Open my task]
[View evidence]
[View participants]
[View workflow]
```

The inspector provides summaries and immediate actions. Large evidence,
participant, workflow, or communication lists expand over the viewer's main area
without changing to another repository, object, or application.

The **Details** tab shows customer-defined and system-managed fields. The **Files**
tab shows the primary and supporting files. The **Activity** tab combines document,
workflow, evidence, communication, and decision events into one authorized audit
timeline.

## 5. Document Type configuration

A Document Type is the customer's reusable definition of what a Document Record
contains and how it behaves.

Recommended configuration sections:

```text
Document Type
|- General
|- Index Fields
|- Content and File Rules
|- Workflow Availability
|- Dynamic Field Rules
|- Permissions
|- Retention
|- Naming and Filing
```

The existing rule remains valid: a Document Type can offer one or more compatible
activated workflows, plus **No workflow**. At document creation, one exact
activated workflow version is selected. At most one instance may be active for
that document at a time.

Existing Document Types and documents remain valid without participants or
evidence. Advanced functionality is additive.

## 6. One Workflow Designer

Contentverse will have one **Workflow Designer**, one workflow definition model,
one versioning model, and one runtime engine.

The existing provider-neutral graph, draft/activate/version lifecycle,
simulation, validation, tasks, notifications, timers, escalation, and audit
contracts remain the foundation.

### 6.1 Core nodes

These nodes cover traditional document workflows:

- Start
- Human Task
- Approval
- Decision
- Parallel Split
- Parallel Join
- Set Index Fields
- Change Document Status
- Move Document
- Assign Owner
- Notification
- Timer
- Escalation
- End

### 6.2 Advanced nodes

Add advanced capabilities to the same palette:

- Resolve Participant
- Update Participant
- External Request
- Evidence Requirement
- Wait for Evidence
- Validate Evidence
- Request Correction
- Send Email
- Send SMS
- Generate Document
- OCR, Classification, and Extraction
- Request Signature
- Integration Action
- Webhook/API Call
- SLA Gate
- Add Supporting File

Advanced nodes are grouped under expandable categories. A small customer can
build a basic workflow without seeing or understanding every advanced option.

### 6.3 Workflow start and ownership

The existing start policies continue:

- **Automatic:** start when the classified Document Record is created.
- **Conditional:** start only when configured field and document conditions match.
- **Manual:** make the document eligible and wait for an authorized user.

One business outcome has one workflow owner. Supporting files and evidence do not
start separate workflows. File scanning, OCR, classification, extraction, and
format conversion are background document automations invoked by workflow nodes
or ingestion policy; they are not separate user-facing workflows.

### 6.4 Workflow safety

Before activation, the designer must provide:

- deterministic graph validation;
- test-value simulation without mutations;
- unreachable-node and missing-route diagnostics;
- participant and field mapping validation;
- permissions and data-exposure warnings;
- bounded reminder and correction limits;
- integration credential and availability checks;
- draft and immutable activated versions; and
- confirmation of how in-flight instances are handled.

Arbitrary scripts, SQL, unbounded loops, and unsafe dynamic destinations remain
prohibited. Repeated reminders and correction rounds are controlled by bounded
node configuration rather than unrestricted graph cycles.

## 7. Index fields and dynamic field behavior

Customers retain authority to create their own Document Types and index fields.
Workflow nodes can read and update authorized fields.

Appropriate customer-defined fields include:

- Claim Number
- Claim Type
- Customer Name
- Policy Number
- Claim Amount
- Loss Date
- Decision
- Approved Amount
- Completion Date

Contentverse also exposes read-only or governed system fields through the same
Details, rule-builder, and search experiences:

- Workflow Status
- Current Workflow Stage
- Workflow Started At
- Workflow Completed At
- Owner
- Current Assignee
- Due Date
- SLA State
- Evidence Completion
- Missing Evidence Count
- External Response Status
- Last External Contact At

### 7.1 Dynamic behavior by workflow stage

A field definition keeps a stable key and data type. Its behavior may change by
workflow stage:

- visible or hidden;
- optional or required;
- editable or read-only;
- defaulted or automatically updated;
- restricted to a role; and
- validated against stage-specific rules.

Every automatic or human field change is audited with before/after values,
workflow instance, node, actor, and timestamp.

### 7.2 What must not be flattened into index fields

Do not create fields such as `Participant1Email`, `Participant2Email`,
`Evidence1Status`, or `Evidence2Status`. The quantity changes per document and
flat fields cannot reliably represent history, multiple contact methods,
permissions, or relationships.

Participants, evidence requirements, tasks, communications, deliveries, and
workflow history are related records. Searchable projections make them feel like
ordinary searchable attributes without weakening the source-of-truth model.

## 8. Participants and external coordination

### 8.1 Participant model

A workflow template defines participant roles. A running document holds the
resolved people or organizations for those roles.

Recommended participant information:

- role code and display name;
- person or organization name;
- email addresses and phone numbers;
- preferred communication channel;
- language and time zone;
- verification status;
- consent and communication restrictions;
- active/inactive status;
- source of the participant information; and
- complete change history.

Participant values can be resolved from:

- Document index fields;
- a Contentverse Form submission;
- an authenticated portal identity;
- email ingestion;
- API payloads;
- CRM, ERP, policy, or line-of-business integrations; or
- an authorized employee.

### 8.2 External Request node

The workflow administrator configures roles rather than hard-coded addresses:

```text
External Request

Participant role: Claimant
Email: Claimant.PrimaryEmail
Phone: Claimant.MobilePhone
Channel: Claimant.PreferredChannel
Request: Damage photographs
Due after: 5 days
Reminder: Every 2 days
Maximum reminders: 3
Maximum correction rounds: 2
Upload destination: Supporting Evidence
No-response route: Escalate to Claims Officer
Delivery-failure route: Human resolution
```

Each external link carries an opaque, expiring, revocable capability bound to the
tenant, Document Record, participant, evidence requirement, and allowed action.
Contact details and private index values are not placed in URL parameters.

Email and SMS delivery attempts, reminders, failures, external views, uploads,
and submissions are audited. Communication preference is honored unless a
tenant policy or legally required message overrides it.

## 9. Evidence requirements

Evidence is a structured requirement attached to the Document Record, not another
workflow and not another repository.

A requirement definition includes:

- stable code and label;
- responsible participant role;
- required or conditional rule;
- minimum and maximum file count;
- accepted content types and size limits;
- due date policy;
- destination/content-item position;
- verification policy;
- reminder and correction policy; and
- completion effect on the workflow.

Recommended runtime states:

- Not Required
- Required
- Requested
- Waiting
- Received
- Automated Checks
- Needs Review
- Accepted
- Rejected
- Correction Requested
- Waived
- Superseded

A received file is linked to the requirement and its immutable document version.
The evidence record retains who supplied it, how it arrived, hashes, scan and
extraction results, reviewer decision, reason, and timestamps.

The workflow can wait on rules such as:

```text
All required evidence accepted
At least two of three income documents accepted
Police report accepted OR supervisor waiver approved
No required evidence overdue
```

## 10. Unified Advanced Search

Advanced Search must treat customer fields and governed system attributes as one
catalog of searchable properties.

Search categories:

1. **Document:** name, type, room, folder, status, owner, dates, content, and
   customer-defined index fields.
2. **Workflow:** workflow identity/version, state, current stage, assignee, task,
   due date, SLA, decision, and completion date.
3. **Participants:** role, name, organization, verified contact, and response
   state, subject to authorization and privacy policy.
4. **Evidence:** requirement, state, missing/rejected count, supplier, received
   date, review result, and due date.
5. **Communication:** channel, delivery state, last contact, response state, and
   escalation state.

Example:

```text
Document Type = Insurance Claim
AND Workflow Status = Active
AND Current Workflow Stage = Evidence Collection
AND Missing Evidence Count > 0
AND Due Date < Today
AND Claim Amount >= 10000
```

PostgreSQL remains the source of truth. A tenant-scoped search projection
denormalizes authorized fields for fast queries. Projection updates are durable,
idempotent, observable, and repairable. Search results always revalidate current
document and room authorization before data is returned.

## 11. End-to-end examples

### 11.1 Small customer: simple approval

```text
Upload quotation
-> Manager Approval
-> Set Status = Approved or Rejected
-> Notify submitter
-> End
```

The customer configures a Document Type, a few index fields, and a short workflow.
No participant or evidence configuration is required.

### 11.2 Insurance claim: advanced workflow

```text
Form, email, API, or employee creates one Insurance Claim Document
-> Resolve claimant and policy information
-> Set Workflow Stage = Evidence Collection
-> Request missing evidence by preferred channel
-> Send bounded reminders automatically
-> Receive files into the same compound Document Record
-> Scan, OCR, classify, extract, and map fields
-> Validate evidence automatically where rules are deterministic
-> Create human review only for exceptions or required judgment
-> Request correction from the responsible external participant when rejected
-> Wait until the evidence gate is satisfied
-> Assign internal assessment
-> Route manager decision
-> Generate settlement or denial document
-> Invoke configured e-signature provider when required
-> Update searchable final fields
-> Apply retention and close the workflow
```

Employees do not manually chase routine missing information, download and refile
uploads, rename predictable files, send repetitive reminders, or manually update
routine status fields.

## 12. Forms, email, scanning, and API intake

Forms remain one intake channel, not the flagship product by themselves.

Every intake channel converges on the same command:

```text
Create or identify one governed Document Record
-> classify it with one Document Type
-> map validated index fields and participants
-> add primary/supporting files
-> select one compatible workflow or No workflow
-> start according to the activated Start policy
```

The existing Forms invariant remains: one completed submission creates exactly
one governed compound document and starts the selected exact workflow version.
Future external requests add files and data to that same authorized Document
Record rather than creating disconnected submissions.

## 13. Signing and market integrations

Contentverse should not attempt to duplicate the complete trust network,
identity, compliance footprint, and signing experience of every established
e-signature provider.

Contentverse owns:

- the Document Record;
- workflow orchestration;
- participant resolution;
- evidence collection;
- business rules and human tasks;
- provider-neutral signature request configuration;
- status synchronization;
- signed artifact ingestion;
- audit linkage; and
- retention.

Provider adapters can support DocuSign, Adobe Acrobat Sign, Dropbox Sign, and
other customer-selected services. The same provider-neutral node invokes the
configured adapter. Existing customers keep their provider and do not have to
migrate signing accounts.

Contentverse may retain its governed in-viewer signature evidence for suitable
internal workflows, but should not market that capability as a complete
replacement for specialist e-signature platforms.

The same adapter principle applies to Microsoft 365, CRM, ERP, insurance,
financial, storage, communication, and identity systems.

## 14. Security, governance, and reliability

Every advanced workflow capability must preserve existing Contentverse
governance:

- tenant and room authorization on every read and mutation;
- encrypted immutable content versions;
- malware scanning and content validation;
- optimistic concurrency;
- immutable activated workflow versions;
- idempotent workflow and integration actions;
- opaque and expiring public capabilities;
- secrets stored outside definitions and audit payloads;
- field-level and participant-level privacy controls;
- retention, legal hold, and governed deletion behavior;
- bounded retries, dead-letter handling, and operational recovery;
- complete audit with correlation, document, workflow, participant, and
  requirement identifiers;
- accessibility and responsive behavior; and
- SaaS and on-premises compatibility.

External participants receive only the minimum fields, files, and actions needed
for their request. They never receive repository browsing access unless separately
authorized as Contentverse users.

## 15. Progressive product experience

Complexity is revealed by configuration, not by introducing another product.

### Level 1: DMS only

- upload, classify, index, search, version, view, and retain;
- no workflow required.

### Level 2: Simple workflow

- review, approval, assignment, notification, timer, and field update;
- starter templates and minimal node palette.

### Level 3: Advanced workflow

- external participants, evidence gates, correction cycles, communication
  preferences, integrations, signing, generation, SLA, and exception handling.

Licensing can package advanced nodes without changing the Document concept or
creating incompatible designers.

## 16. Implementation roadmap

### Phase 0 - Contract and terminology alignment

1. Adopt **Document**, **Workflow**, **Workflow Designer**, **Workflow Stage**, and
   **Workflow Status** consistently.
2. Remove proposed user-facing Case terminology from new designs.
3. Confirm that the Document Record can exist with zero, one, or many content
   items.
4. Extend the existing workflow contract rather than creating another engine.
5. Approve the runtime ownership rule: at most one active workflow instance per
   Document Record.

Exit criteria: product, UX, API, database, and documentation use one agreed model.

### Phase 1 - Unified document runtime foundation

1. Add system-managed workflow/search properties to the document read model.
2. Add tenant-scoped participant, contact-point, preference, and verification
   records.
3. Add evidence requirement definitions, runtime instances, states, and file
   links.
4. Add communication/request records and delivery state.
5. Add durable search-projection events and rebuild capability.
6. Preserve existing documents, Document Types, workflows, and Forms behavior.

Exit criteria: new structured records are optional, governed, audited, and
searchable without affecting existing customers.

### Phase 2 - Adaptive viewer and search

1. Extend the Work tab with workflow, evidence, participant, and external-response
   summaries.
2. Add expandable same-document views for evidence, participants, and workflow.
3. Add optional repository columns for workflow and evidence state.
4. Add system and related-property catalogs to Advanced Search and rule builders.
5. Add dynamic field visibility, requirement, editability, and role policy.

Exit criteria: users manage advanced work without leaving the familiar document
viewer or navigating to a separate Case area.

### Phase 3 - External participation

1. Implement role-based participant resolution.
2. Implement secure External Request and Request Correction nodes.
3. Add verified email delivery, reminders, expiry, revoke, and upload completion.
4. Add SMS through a provider-neutral communication adapter after email is stable.
5. Add delivery-failure and no-response routing.
6. Add external activity to the unified audit timeline.

Exit criteria: a workflow can request information or files from a non-user and
resume automatically without employee filing or routine follow-up.

### Phase 4 - Evidence automation

1. Implement Evidence Requirement, Wait for Evidence, Validate Evidence, and
   Evidence Gate behavior.
2. Connect uploads to exact requirement and content destinations.
3. Invoke scanning, OCR, classification, extraction, and field mapping.
4. Add human review for configured decisions and exceptions.
5. Add bounded correction rounds and escalation.

Exit criteria: one Document Record can collect, validate, reject, correct, and
complete multiple evidence requirements within one workflow.

### Phase 5 - Generation, signing, and integrations

1. Add document-generation nodes using governed templates.
2. Complete provider-neutral signature adapters and status callbacks.
3. Add authenticated connector and webhook nodes with idempotency.
4. Add field and participant mapping from connected systems.
5. Add signed/generated artifact ingestion and audit linkage.

Exit criteria: workflows can complete business outcomes across Contentverse and
customer-selected external systems without duplicating files or losing audit.

### Phase 6 - Templates, operations, and general availability

1. Deliver simple starter workflows and advanced industry examples.
2. Add workflow execution monitoring, stuck-item recovery, delivery health,
   search-projection health, and dead-letter operations.
3. Run security, accessibility, concurrency, load, failure-recovery, backup, and
   restore verification.
4. Pilot first with a small customer and one evidence-heavy customer.
5. Measure configuration time, manual touches, completion time, follow-up volume,
   evidence quality, and support burden.

Exit criteria: small customers can launch a simple workflow without training on
advanced concepts, and advanced pilots demonstrate reliable end-to-end automation.

## 17. Backward compatibility

- Existing documents remain ordinary Document Records.
- Existing workflows continue using their immutable activated versions.
- Existing Document Type workflow assignments remain valid.
- Existing Work, Details, Activity, and Files experiences remain available.
- Existing Forms submissions continue producing one compound document.
- New participants and evidence collections are optional.
- No existing document is automatically reclassified as a Case.
- No migration creates a second repository or duplicates content objects.

## 18. Success measures

Measure before and after each pilot:

- time required to configure and activate a simple workflow;
- percentage of workflow instances completed without administrative repair;
- average employee manual touches per Document Record;
- external request delivery and completion rate;
- automated reminder volume versus employee follow-up volume;
- first-submission evidence completeness;
- evidence rejection and correction rate;
- median time spent waiting for external participants;
- median end-to-end workflow duration;
- overdue and SLA-breach rate;
- search freshness, latency, and authorization correctness;
- duplicate/orphan file incidents;
- integration retry and dead-letter rate; and
- support requests caused by product terminology or configuration complexity.

Pilot targets should be established from each customer's measured baseline rather
than using unverified universal percentages.

## 19. Explicit non-goals

The plan does not include:

- a separate customer-facing Case object;
- a separate Case repository;
- a separate Case Designer or Case Workflow engine;
- a second workflow on every supporting file;
- flattening repeating participants and evidence into numbered index fields;
- allowing unrestricted scripts, SQL, loops, or external destinations;
- duplicating a Document Record for each external request;
- forcing small customers to configure advanced capabilities; or
- rebuilding every feature of DocuSign, Adobe Acrobat Sign, Dropbox Sign, or
  Microsoft 365 inside Contentverse.

## 20. Final invariant

```text
One familiar repository
  -> one Contentverse Document Record
  -> customer-defined Document Type and index fields
  -> zero or one selected workflow
  -> simple or advanced nodes chosen by the customer
  -> files, participants, evidence, tasks, and communications governed together
  -> one viewer, one Advanced Search, one audit history
  -> one completed business outcome
```

The customer experiences a simple document-management product. Contentverse adds
end-to-end automation only when the customer's workflow requires it.

Implementation progress (2026-08-21): Phases 0–6 source development is implemented.
Phase 2 stage-field governance now includes assignment-time field compatibility,
automatic typed defaults on stage entry, role-aware visibility/editability,
optimistic-concurrency human updates, required and validation gates on task
completion, immutable audit context, and the adaptive Details editor.
The unified Work and Activity projections enforce a capability-aware privacy
boundary for participant contact, evidence-processing, communication-delivery,
and audit diagnostics. The Document inspector, Assistant, and MCP consumers share
the same reader-safe audit and Workflow-comment audience projections, including
task-completion text, so alternate read paths cannot disclose restricted
operational context.
Human task decisions and comments persist their value-safe Activity provenance in
the same transaction as the Workflow mutation; narrative text remains governed by
the configured audience rather than being copied into audit metadata.
Workflow start, queue transitions, governed task signatures, termination,
failed-instance retry, and task reassignment use the same transactional Activity
pattern, with optimistic concurrency and replay-safe no-op handling where
applicable.
Bounded bulk task completion shares the single-task execution path inside one
transaction, with deterministic group/task locking and full-batch rollback on any
authorization, concurrency, policy, stage, signature, or advance failure.
Workflow notification templates enforce bounded key/name/subject/body/format
contracts and create-only null concurrency semantics. Existing-template updates,
their row-version increment, and value-safe Activity provenance commit atomically;
message content is not duplicated into audit metadata.
HTML body substitutions are encoded independently from control-safe plain-text
subject substitutions, and rendered output is bounded after token expansion.
Phase 5 includes governed generation, provider-neutral signing, durable
Integration Action and Webhook/API Call gates, validated connection-operation
schemas, atomic response mapping, hashed expiring single-use result callbacks,
and a tenant-authenticated pull/complete adapter API. Customer-controlled agents
execute under their own network policy; unrestricted server-originated egress
remains intentionally absent without explicit authorization. Phase 6 includes
starter templates, operations, recovery, pilot measurement, OpenAPI, and
compatibility development. Required builds, migrations, automated verification,
browser QA, and real pilot outcomes remain pending where prohibited or unavailable.

Implementation progress (2026-08-23): the Phase 5 insurance boundary now separates
canonical connector conformance from insurer-owned business-rule compliance. Tenant-scoped,
immutable-version claim decision policies govern coverage, duplicate, fraud-risk, reserve, and
payment-authority outcomes. Policy lifecycle snapshots, hashed immutable decision evidence,
optimistic concurrency, automatic-rejection approval references, and one-decision-per-Workflow-node
iteration idempotency are implemented in migration 0153. The existing Workflow engine now includes
an `InsuranceClaimDecision` node with exact Proceed, ManualReview, and Reject routes and activation
preflight against the tenant's active policy. Tenant-admin policy/evaluation/history APIs are
implemented. The affected backend compiled with zero warnings and errors, migration 0153 was applied
locally, and the API and Workflow worker were restarted. Automated and browser testing were not run
per the current development-only instruction.

Implementation progress (2026-08-23, policy authoring): tenant administrators can now create,
revise, activate, archive, and review insurer-owned decision policies from the existing Integrations
experience. The editor uses governed 0–100 duplicate/fraud thresholds, currency and claim-status
allowlists, reserve/payment authority controls, and an explicit automatic-rejection approval
reference. Recent immutable decision hashes and outcomes are visible without exposing raw claim
input, and the append-only policy lifecycle ledger is available through a tenant-authorized API.
The Workflow Designer palette, properties, local validation, outcome connection editor, and advanced
insurance starter template now understand `InsuranceClaimDecision`; policy choices are limited to
active tenant versions and the three required outcome labels are authored directly. The frontend
production build and affected backend build both completed successfully. Browser and UI testing
remain intentionally unexecuted under the current instruction.

Implementation progress (2026-08-23, compatibility audit): the insurer decision node now
participates in Workflow simulation and activation safety review. Simulation requires an explicit
`insurance.decision.outcome` and follows only the matching governed route. Document Type assignment
checks explicitly mapped claim fields—and conventional default fields when present—for compatible
boolean, numeric/currency, identifier, status, currency-code, and approval-reference types. Optional
advanced mappings remain optional so existing/simple Document Types are not forced to add insurance
fields. Backend and frontend production builds completed successfully; tests and browser work remain
unexecuted under the current instruction.

Implementation progress (2026-08-23, insurer decision API contract): the unified OpenAPI artifact
now publishes the tenant-admin policy list/save/activate/archive/history surface, deterministic
evaluation and immutable decision-history reads, the complete carrier-owned policy and claim-context
schemas, concurrency fields, governance approval reference, exact decision dimensions/outcomes, and
the context digest bound to each recorded result. `InsuranceClaimDecision` is included in the Workflow
node enum with its metadata mappings, exact route labels, and simulation context contract. Static
reference and whitespace checks completed; automated tests and browser work remain unexecuted under
the current instruction.

Implementation progress (2026-08-23, insurer adapter certification administration): the existing
technical certification runtime is now operable from the Integrations experience. Tenant
administrators can author an exact adapter manifest, select the canonical operation profile, bind an
active tenant connection, start/cancel durable customer-sandbox sessions, inspect job progress and
signed evidence hashes, certify only a successful server attestation, activate current evidence, and
suspend runtime execution. Irreversible payment submission remains separately gated by an insurer
business-approval reference. Unified OpenAPI now publishes the complete 16-route administration and
connector-worker lease protocol plus contract, manifest, session, evidence, attestation, and lifecycle
schemas. The frontend production build passed and static contract/whitespace checks completed; tests,
browser work, and external insurer calls remain unexecuted under the current instruction.

Implementation progress (2026-08-23, insurer adapter renewal and runtime enforcement): a fresh
server-signed conformance result can now renew an exact active adapter version without a preparatory
suspension. Certification deliberately returns the adapter to `Certified`, disabling runtime and
financial actions until explicit reactivation and a fresh insurer approval reference. The
Integrations UI identifies an elapsed active certification as expired and exposes renewal evidence.
Workflow activation, integration-job claim, and completion independently require a bounded nonblank
business-approval reference for approved-payment submission in addition to current signed technical
certification. API and frontend production builds completed with zero errors; tests, browser work,
and external insurer calls remain unexecuted under the current instruction.

Implementation progress (2026-08-23, insurer certification evidence history): the append-only
adapter lifecycle ledger is now retrievable through a tenant-admin API and the Integrations
experience. Draft, certification, activation, suspension, and revocation snapshots expose the exact
adapter, contract, suite, operation profile, evidence hash/signing-key ID, financial approval state,
reason, actor, and time. The stored evidence signature is excluded from the administration
projection. Unified OpenAPI documents the route and minimum-data schema. API and frontend production
builds completed with zero errors; tests and browser work remain unexecuted under the current
instruction.

Implementation progress (2026-08-23, exact certification event snapshots): migration 0154 extends
every future adapter lifecycle event with the authoritative tenant connection, adapter code,
customer system profile, and certification expiry. The event writer now derives the entire manifest,
operation, evidence, approval, and expiry snapshot directly from the locked adapter row in the same
transaction rather than accepting a partial caller-built event. Legacy events receive the current
manifest identity as the only available backfill and remain distinguishable by their original event
time. The local database's manually applied 0153 schema was audited table-by-table, index-by-index,
constraint-by-constraint, plus function and trigger before its exact checksum was reconciled into
`schema_migrations`; the normal migrator then applied 0154. API and Integration worker were restarted
and confirmed running, with API listening on port 5038. API and frontend builds passed with zero
errors; tests and browser work remain unexecuted under the current instruction.

Implementation progress (2026-08-23, insurer conformance evidence visibility): each durable
customer-sandbox session now has a tenant-admin details view showing signed evidence identity and
freshness, per-canonical-operation schema validity, replay/idempotency verification,
sensitive-output exclusion, pass/fail state, normalized failure codes, and the immutable session/job
transition timeline with attempts and actors. Durable-session administration responses omit the
signature and expose only its hash/key identity. New terminal finalizations redact sandbox payloads;
historical terminal rows remain untouched pending separately authorized destructive cleanup. The
frontend production build passed; tests and browser work remain unexecuted under the current
instruction.

Implementation progress (2026-08-23, session-bound insurer certification): certification now
accepts only the identity of a successful durable customer-sandbox session. The API resolves the
session within the current tenant and requires the same adapter and connection before verifying its
persisted server signature, manifest/contract/suite/operation/scenario bindings, and freshness.
Client-posted attestations and deterministic reference-run output cannot certify a customer adapter.
Durable-session administration projections also keep the persisted signature server-side. The API
and frontend production builds passed with zero errors, and the local API restarted and listened on
port 5038. Tests, browser work, and external insurer calls remain unexecuted under the current
instruction.

Implementation progress (2026-08-23, insurer conformance suite 1.1): adapter response compliance is
now structural and semantic rather than deserialization-only. Every operation requires its complete
canonical response shape with bounded identifiers, collections, dates, money/currency consistency,
and stable mutation replay identity; failures distinguish schema, sensitive-output, idempotency, and
execution boundaries. Mutation requests use session-unique keys and non-empty correlation IDs.
Activation, Workflow preflight, integration-job reconciliation, claim, and completion all fail closed
for a certificate from an older suite. New terminal sessions discard request/response payloads after
evidence generation; historical terminal payloads remain untouched because their irreversible
cleanup requires separate explicit authorization. API builds passed with zero errors; tests,
browser work, and external insurer calls remain unexecuted under the current instruction. The
frontend production build also passed, the API restarted and listened on port 5038, and the
Integration worker restarted successfully.

Implementation progress (2026-08-23, canonical insurer payload catalog): the tenant-admin contract
now publishes one self-contained JSON Schema 2020-12 catalog containing every canonical request,
response, nested record, bound, format, required nullable member, and closed-object rule. Operation
descriptors resolve directly to catalog fragments, conformance requests and the reference adapter use
the same camel-case wire format, and adapter administration responses no longer expose the persisted
evidence signature. The Integrations contract summary links to the catalog for adapter teams. Static
catalog validation proved all 21 definitions, all 15 operation targets, and all internal references;
API and frontend production builds passed, and the API restarted and listened on port 5038. Tests,
browser work, and external insurer calls remain unexecuted under the current instruction.

Implementation progress (2026-08-23, canonical insurer Workflow requests): live Integration Action
and Webhook/API nodes now construct the exact canonical request type for each of the eight insurer
operations instead of sending the generic document envelope used by other connectors. Governed
Document Type field mappings remain insurer-neutral, activation checks required fields and compatible
types, and runtime parsing fails closed for missing or invalid dates, amounts, currencies, identifiers,
statuses, and approval references. Mutation idempotency is deterministic per Workflow instance, node,
and correction iteration. The advanced insurance template now selects the canonical claim-status
operation, and the Designer progressively reveals only that operation's field mappings. API and
frontend production builds passed with zero errors; no tests or browser work were performed.

Implementation progress (2026-08-23, live insurer response enforcement): successful production
connector completions now pass through the same exact operation-specific response validation and
sensitive-output prohibition as sandbox conformance before any governed Document or participant
mapping runs. Missing, malformed, semantically invalid, over-bounded, or secret-bearing output is
discarded and terminalizes only the affected job as `NeedsResolution` with a stable audit failure
code. Adapter suspension remains an explicit tenant-administrator action so one response cannot
implicitly disable unrelated Workflows on a shared connection. The affected backend builds passed
with zero errors; no tests, provider calls, or browser work were performed.

Implementation progress (2026-08-23, insurer request and correlation enforcement): the canonical
request validator is now shared by construction and lease release, so pre-upgrade or malformed
insurance envelopes reach `NeedsResolution` before a connector can receive them. Exact closed-object
shape, required identifiers, dates, money/currency bounds, dictionaries, structured external
references, idempotency/correlation IDs, and secret-bearing property rejection are enforced for all
eight operations. Live claim-financial, claim-status, and payment-status responses must also match
the claim/payment identity from the exact leased request before any mapping can run. The affected
backend build passed with zero errors; no tests, provider calls, or browser work were performed.

Implementation progress (2026-08-23, insurer compliance operations): Workflow Runtime health now
reports a dedicated count for canonical insurer request, response, sensitive-output, and record-
correlation incidents, while the minimum-data job inventory labels their stable codes without
showing payloads. Immutable malformed requests cannot be requeued because they cannot become valid;
response/correlation incidents retain the existing reason-required audited recovery path after
administrator review. Backend and frontend production builds passed with zero errors; no tests or
browser work were performed.

Implementation progress (2026-08-23, explicit insurer party-reference disclosure): duplicate-search
and claim-create requests keep an empty structured party-reference array unless the immutable
Workflow revision names bounded participant roles, explicitly confirms disclosure, and the tenant
administrator acknowledges a destination-specific activation warning. Runtime selects only active,
verified, consented participants with an explicit API, portal-identity, or integration source
reference; it never infers identifiers from contact data. References are insurer-neutral,
deduplicated, capped at 100, and represented only by count in audit metadata. Backend and frontend
production builds passed with zero errors; no tests, provider calls, or browser work were performed.

Implementation progress (2026-08-23, unambiguous active insurer adapter): each tenant integration
connection now permits exactly one Active insurer adapter while allowing parallel Draft and
Certified upgrade versions. Activation serializes on the tenant connection, rechecks the adapter's
current certification and connection state, rejects an existing Active binding, and is backed by a
partial database unique index. Upgrade cutover is therefore explicit—suspend the old Active version
before activating the newly Certified version—and runtime never relies on an ambiguous certificate.
Migration 0155 applied successfully and the affected API build passed with zero warnings or errors;
no tests, provider calls, or browser work were performed.

Implementation progress (2026-08-23, connection-version-bound insurer evidence): customer-sandbox
sessions now snapshot the exact tenant integration connection row version and include it in the
server-signed attestation. Certification, adapter activation, Workflow activation preflight, live
job creation, connector claim, and completion all require that tested version to equal the current
connection version, so changing an endpoint, credential reference, provider, authentication mode,
status, or operation settings immediately prevents use of stale evidence. In-flight sessions move
to `NeedsAttention` while retaining evidence for administrator review and cancellation. Integrations
shows both tested versions and a Configuration Changed state. Migration 0156 applied successfully;
API, Infrastructure, Integration worker, Workflow worker, and frontend production builds passed
with zero warnings or errors except the existing frontend bundle-size advisory. No tests, provider
calls, or browser work were performed.

Implementation progress (2026-08-23, immutable live-job connection binding): migration 0157 now
stores the exact integration connection row version on every Workflow integration job. Claim,
callback registration, and completion require that immutable version to remain current; insurer
jobs additionally require the Active adapter certificate for that same version. A later connection
save and recertification can no longer make a pre-change queued job eligible. Reconciliation moves
stale active jobs to `NeedsResolution`, revokes lease and callback capabilities, retains diagnostic
payloads, and prevents retry so recovery creates a new Workflow job against the current certified
configuration. Migration 0157 applied successfully; API, Integration worker, and Workflow worker
builds passed with zero warnings or errors and all three services restarted successfully. No tests,
provider calls, or browser work were performed.

Implementation progress (2026-08-23, proactive insurer certification readiness): the tenant-scoped
Workflow automation health projection now evaluates every Active insurer adapter before a live job
fails. It exposes a distinct attention count plus expiring-within-30-days, expired,
connection-configuration-changed, and obsolete contract/conformance-suite root causes, together
with the next future certification expiry. Workflow Runtime includes these adapters in its attention
summary and directs administrators to the existing Insurer adapters administration surface without
exposing credentials, endpoints, payloads, or evidence signatures. Infrastructure, API, Integration
worker, Workflow worker, and frontend production builds passed; all three services restarted
successfully. No migration was required, and no tests, provider calls, or browser work were
performed.

Implementation progress (2026-08-23, insurer adapter compliance assessment): tenant administrators
now receive a read-only, point-in-time assessment for every adapter covering persisted lifecycle
state, certificate freshness, signed-evidence presence, exact current/tested connection version,
canonical contract and suite, complete operation coverage, and separately approved financial
actions. Stable minimum-data issue codes and an authoritative runtime-eligibility result appear on
the existing Insurer adapters surface and are published in unified OpenAPI. Automatic expiry or
suspension was intentionally not introduced because it would mutate a customer's active integration
and financial approval without an explicit administrator action; live execution remains fail-closed,
and suspend/renew/activate remain audited, concurrency-controlled actions. Infrastructure, API,
Integration worker, Workflow worker, and frontend production builds passed; all three services
restarted successfully. No migration, tests, provider calls, or browser work were performed.

Implementation progress (2026-08-23, conformance connector identity binding): insurer adapter
manifests now require the canonical OAuth subject of a dedicated non-human connector identity that
is separate from the administrator configuring and starting certification. Durable sandbox sessions
snapshot that exact subject; job claim returns only its assigned work, completion rechecks the
subject with lease ownership/attempt/expiry, and the server-signed evidence covers the execution
identity. Tenant-admin status is no longer sufficient to submit sandbox results. Legacy adapters
must be explicitly resaved with a service subject, and migration 0158 moves pre-upgrade in-flight
sessions to `NeedsAttention` instead of silently trusting their administrative actor. This proves
which configured Contentverse principal used the protocol; customer-side mTLS/API logs remain the
evidence for the downstream insurer network call itself. Infrastructure, API, Integration worker,
Workflow worker, and frontend production builds passed; migration 0158 applied successfully. No
tests, provider calls, or browser work were performed.

Implementation progress (2026-08-23, nested governed integration response mapping): the existing
Integration Action/Webhook completion path can now map scalar values from nested provider and
canonical insurer responses instead of accepting only top-level properties. Connection operations
use backward-compatible property names or bounded RFC 6901 JSON Pointers with exact object/array
navigation, at most 16 segments, canonical indexes, and no wildcard traversal. Field and participant
mappings retain the same typed Document validation, sensitive/unique-field policy, tenant ownership,
atomic savepoint, minimum-data audit, and ephemeral successful-payload behavior. This enables values
such as canonical policy IDs and coverage decisions to feed governed Document fields used by later
deterministic Workflow decisions without flattening the provider payload into the Workflow model.
Configuration, Infrastructure, API, Integration worker, Workflow worker, and frontend production
builds passed. No migration, tests, connector/provider calls, or browser work were performed.

Implementation progress (2026-08-24, governed integration response reductions): connection
operations can now derive scalar Document metadata from bounded exact response arrays through
Maximum, Minimum, checked Sum, Count, Any, and All reductions. Each operation permits at most 20
reductions, each source array permits at most 1,000 elements, and array/value selection uses the
same bounded exact response paths as direct mappings. Duplicate-search candidate scores can
therefore feed a deterministic maximum-score Workflow decision without embedding insurer-specific
logic in the Workflow engine. Reduction output shares the existing typed Document validation,
sensitive/unique-field policy, tenant ownership, atomic savepoint rollback, minimum-data audit, and
successful-payload redaction boundary; missing, mixed, container, duplicate-target, overflow, or
otherwise invalid inputs fail the whole mapping. Configuration, Infrastructure, API, Integration
worker, Workflow worker, and frontend production builds passed. No migration, tests,
connector/provider calls, or browser work were performed.

Implementation progress (2026-08-24, explicit empty integration reduction results): governed
response reductions now accept an optional operator-typed `emptyValue` for a valid empty source
array. Numeric operators require a decimal fallback and boolean operators require a boolean;
`Count` continues to return zero directly and rejects an unnecessary fallback. This lets a
canonical insurer duplicate-search response with no candidates map `insurance.duplicateScore` to
zero and continue through the normal deterministic claim-decision route instead of incorrectly
becoming an integration failure. Other empty reductions remain fail-closed, and every fallback
still passes the existing typed Document validation, sensitive/unique-field policy, tenant lock,
atomic savepoint, and minimum-data audit boundary. Configuration, Infrastructure, API, Integration
worker, Workflow worker, and frontend production builds passed. No migration, tests,
connector/provider calls, or browser work were performed.

Implementation progress (2026-08-24, insurer-neutral policy precheck chain): governed response
reductions now include `SingleOrDefault`, which copies a bounded scalar only when an exact response
array has one element and otherwise writes a required scalar/null fallback. Paired with `Count`, a
Workflow can distinguish zero, one, and multiple policy matches without selecting an arbitrary
customer-system policy. The advanced insurance starter now invokes the canonical
`insurance.policy.find`, gates on exactly one match, then invokes
`insurance.policy.coverage.validate` and `insurance.claim.duplicates.find` before collecting
evidence. Every integration failure and every ambiguous policy result routes to the existing
Needs-attention outcome; the same Workflow engine and Document fields remain authoritative. The
template uses placeholder connection/policy/template identifiers and requires the tenant's certified
adapter plus governed response mappings before activation. Configuration, Infrastructure, API,
Integration worker, Workflow worker, and frontend production builds passed. No migration, tests,
connector/provider calls, or browser work were performed.

Implementation progress (2026-08-24, governed canonical claim creation): the advanced insurance
starter now invokes `insurance.claim.create` only after the tenant-governed claim decision returns
Proceed or a ManualReview path receives human approval. Its Succeeded route continues to decision
document generation and signing; `NeedsResolution` uses the existing attention outcome. The
operation runbook now provides separate canonical policy lookup, coverage validation, duplicate
search, and claim-create response mappings, including claim ID/number/status persistence needed by
the later `insurance.claim.status.update` action. The existing integration job supplies the stable
Workflow/node/iteration idempotency key, certified adapter enforcement, minimum-data party-reference
policy, atomic typed Document mapping, and audit linkage. The frontend production build passed. No
migration, tests, connector/provider calls, or browser work were performed.

Implementation progress (2026-08-24, structured insurer status approval): canonical claim-status
updates no longer require customers to manufacture a flattened approval-reference field. An
explicit configured field remains supported, but otherwise runtime binds the request to structured
evidence from the current Workflow iteration: the immutable insurer-policy decision when its outcome
is Proceed, or an Approved work item completed after a ManualReview decision. Earlier evidence
reviews, rejected decisions, previous correction iterations, and missing approvals cannot authorize
the mutation. The insurance starter now writes its explicit Closed target status after successful
signature and before the status integration action. Infrastructure, API, Integration worker,
Workflow worker, and frontend production builds passed. No migration, tests, connector/provider
calls, or browser work were performed.

Implementation progress (2026-08-24, transaction-current Workflow metadata): automatic Workflow
advancement now refreshes its governed decision context after a Set Metadata action and after any
new stage defaults are committed in the same transaction. Outgoing conditions, insurer-policy
decisions, and immediately following integration jobs therefore receive the normalized stored
Document values instead of the snapshot captured at the beginning of the advance. The refresh also
retains the transient task outcome used for route selection. This closes the insurance starter's
Set Closed target status-to-claim-status-update handoff without introducing an insurer-specific
runtime path. Infrastructure, API, Integration worker, and Workflow worker builds passed with zero
warnings or errors. The migrator confirmed all 167 migrations applied with zero pending, and the API,
Integration worker, and Workflow worker restarted successfully. No tests, connector/provider calls,
or browser work were performed.

Implementation progress (2026-08-24, transaction-current metadata regression source): the
PostgreSQL small-customer acceptance scenario now routes through an immediate fail-closed Decision
that requires both the value committed by Set Metadata and a previously missing default committed
when entering the Decision stage. A stale context terminates through an explicit `ContextStale`
outcome; the expected context reaches approval, notification, completion, and Advanced Search. The
fixture now supplies the typed Document Type field catalog used by the production metadata validator,
and its final assertion verifies both persisted values. Pre-existing generation queue fixtures were
also aligned with tenant-scoped failure/completion and immutable item-version signatures. The
Workflow test assembly builds with zero warnings or errors. Test execution remains deferred by the
development-only instruction; no connector/provider calls or browser work were performed.

Implementation progress (2026-08-24, backend verification-source readiness): all thirteen backend
test projects compile successfully against the current contracts when built without executing tests.
This includes API, PostgreSQL Workflow/runtime, Document Type, Forms, Viewer, Configuration,
Capture, Identity, tenancy, storage, licensing, preferences, and legacy-import coverage assemblies.
The result proves source and contract compilation readiness only; it is not recorded as evidence that
any test scenario passed. Test execution, external connector/provider calls, and browser work remain
deferred by the development-only instruction.

Implementation progress (2026-08-24, insurer governance verification source): configuration test
source now covers deterministic claim decisions across clear, missing-evidence, governed automatic
rejection, and payment-approval cases; immutable context-hash stability; all canonical request
contracts; the reference adapter's complete schema/idempotency/sensitive-output conformance suite;
runtime sensitive-output and record-correlation rejection; dedicated non-human connector identity;
core operation coverage; current certification; expiry; and separately approved financial activation.
Workflow validation source accepts one exact Proceed, ManualReview, and Reject route, and simulation
source proves each explicit governed outcome selects only its matching route. The Configuration and
Workflow test assemblies build with zero warnings or errors. This closes the missing unit-level
insurance governance/routing source but does not replace the still-pending database-backed
evidence-heavy insurance end-to-end execution against a customer adapter. No tests, provider calls,
or browser work were performed.

Implementation progress (2026-08-26, insurer API contract and conflict boundary): API regression
source now derives the exact 24 insurer connector and claim-decision method/path pairs from the
actual endpoint metadata in Keycloak mode, requires bearer authorization on every mapped endpoint,
and matches that set to the OpenAPI operations, each of which must declare bearer security and a
403 response. Policy draft save, activation, archive, and immutable decision recording now translate
optimistic-concurrency races to stable 409 responses instead of leaking repository exceptions as
server errors; evaluation distinguishes an active-policy race from a missing active policy. OpenAPI
documents both evaluation conflicts. The API and API test assemblies build with zero warnings or
errors. The API, Integration worker, Workflow worker, and web development service are running; the
optional local Qwen integration is disabled because that separate model service is offline. Test
execution, provider calls, and browser work were not performed.

Implementation progress (2026-08-31, Insurance Claims Marketplace Pack 1.2.4 financial
reconciliation): the forward-only complete templates now retrieve canonical claim financials after
claim creation and use authoritative incurred, previously paid, outstanding-reserve, and currency
values before an irreversible payment. Common structured Decision rules support bounded field-to-
field comparisons, allowing the editable template to reject coverage, deductible, claim-financial,
or reconciled-payment currency conflicts without an insurance-only node. A common Set Metadata
expression caps the additional payment by the provisional payable, remaining incurred amount, and
outstanding reserve. Payment-status reconciliation requires the exact submitted amount and currency
plus an editable terminal-status allowlist before the Workflow closes and synchronizes the claim;
the zero-payment path now also performs status synchronization. `SingleDistinct` safely projects one
shared bounded scalar from a canonical response array and fails on conflicting values. Immutable
Pack 1.0.0 through 1.2.3 identities remain unchanged. No migration, test execution, browser work, or
external insurer call was performed.

Implementation progress (2026-08-31, Insurance Claims Marketplace Pack 1.2.5 governed outcome
communication): Marketplace pack definitions can now bundle bounded notification templates and must
bundle every template referenced by a common Send Email or Send SMS node. Installation provisions
those templates atomically as tenant-owned editable assets with provenance, central audit, append-only
Marketplace events, idempotent repair, and fail-closed stable-key conflict handling. Update preview and
installed-pack contracts expose notification additions, changes, removals, and preserved assets.
The four complete claim templates route successful claim synchronization to an approved claimant email
and governed business rejection or decline to a not-approved claimant email before their terminal End
nodes. This uses the existing participant resolution and notification delivery engine, adds no
insurance-only node or Workflow Designer section, preserves all published 1.0.0–1.2.4 manifest hashes,
and requires no database migration. API and frontend production builds passed. Test execution, browser
work, and external insurer calls remain deferred by instruction.

Implementation progress (2026-09-01, capability-based connector Marketplace and reference
insurance sandbox): the Insurance Claims pack remains adapter-neutral and contains no vendor code
or insurance-only Workflow nodes. Marketplace now discovers connection compatibility per logical
slot using active state, required canonical operations, exact governed response bindings, current
insurance certification, and financial-action eligibility; configuration fails closed against the
same assessment. Development and acceptance deployments can explicitly provision a separate,
credential-free `insurance-reference-sandbox` connection. Provisioning installs all eight Pack
1.2.5 mappings, runs the deterministic conformance adapter, signs evidence bound to the dedicated
connector identity and exact connection version, and activates synthetic-only financial behavior.
A new reference agent demonstrates the production connector pattern through tenant- and provider-
scoped durable job claim/completion routes, so it cannot consume another provider's work or claim
across tenants. Production provisioning remains disabled unless configured, and customer/vendor
connectors continue through the durable customer-sandbox certification lifecycle. API and agent
Release builds pass with zero warnings or errors. This slice requires no database migration. Test
execution, browser work, and external insurer calls remain deferred by instruction.

Implementation progress (2026-09-01, durable reference-agent authentication): the standalone
reference insurance agent now supports either a short-session static bearer token or OAuth 2.0
client credentials with in-memory caching, expiry-aware refresh, bounded token responses, and
refresh after HTTP 401. OAuth endpoints must use HTTPS except for loopback development. Marketplace
provisioning now requires the exact canonical OAuth `sub` of a dedicated non-human identity and
rejects the configuring administrator's subject; job claims and completions independently require
that subject to match the active adapter. The bounded local launcher supports both authentication
modes without writing token or client-secret values to configuration, PID, or log files. Agent,
API, and frontend source builds are the verification gate for this development slice; test execution
and browser work remain deferred by instruction.

Implementation progress (2026-09-01, local reference-agent identity bootstrap): an idempotent local
Keycloak bootstrap now creates or reconciles the dedicated confidential client and service account,
explicitly maps the Contentverse API audience plus the identity claims required by the API, and
requests a client-credentials token to verify the exact audience, immutable subject, email,
verified-email flag, and preferred username before accepting the setup. It persists the client
secret only in the git-ignored `.local` directory by default, prints the non-secret Marketplace
connector subject, supports explicit secret rotation, and hands the credential file to the bounded
agent launcher without exposing the secret on its command line. Both PowerShell scripts pass parser
validation. The bootstrap was not executed, so no Keycloak state was mutated and no connector agent
was started; tests and browser work remain deferred by instruction.

Implementation progress (2026-09-01, complete Marketplace OpenAPI lifecycle): the published unified
Workflow contract now documents all 12 implemented Marketplace paths rather than only compatible-
connection discovery. Catalog and pack detail, exact manifest installation, tenant installation and
provenance reads, governed generation-resource discovery, capability compatibility, optimistic
configuration, update preview/application, editable Workflow creation, and non-destructive archival
now have explicit bearer-secured request, response, failure, and component schemas. Four pre-existing
unresolved unified Workflow component references were defined directly from the authoritative
communication, participant-verification, evidence-state, and evidence-arrival domain enums. New API
regression source derives the exact live Marketplace method/path set, requires authorization metadata,
matches it to the OpenAPI security/403 boundary, and rejects unresolved local schema, parameter, or
response references. The API test assembly builds with zero warnings or errors. Tests and browser work
remain deferred by instruction.

## 21. Reference patterns

These external patterns support the direction while not defining the Contentverse
implementation:

- Microsoft Document Sets combine folder/document behavior, metadata, and
  multiple files for one work product:
  <https://learn.microsoft.com/en-us/sharepoint/governance/document-set-planning>
- Box Automate uses one content-aware automation model with triggers, metadata,
  tasks, branching, loops, document generation, signing, and integrations:
  <https://support.box.com/hc/en-us/articles/50925837290131-Creating-workflows-in-Box-Automate>
- Microsoft Dataverse uses related records for one-to-many and many-to-many
  information instead of flattening repeating values into columns:
  <https://learn.microsoft.com/en-gb/power-apps/maker/data-platform/create-edit-entity-relationships>
