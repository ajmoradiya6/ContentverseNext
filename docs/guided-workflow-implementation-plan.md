# Guided Workflow and Marketplace Setup Implementation Plan

## Architecture decision

Guided setup compiles answers and reusable block metadata into the existing `WorkflowGraphDefinition`. Activated versions and running instances continue to use the existing immutable Workflow version and runtime tables. There is no simplified runtime, script node, raw SQL node, or unrestricted graph cycle.

Reusable blocks are authoring metadata over common nodes. A block has a version, stable instance ID, member node IDs, entry and exit IDs, configuration, and generated fingerprints. The fingerprints provide the basis for a later three-way regeneration merge: unchanged generated nodes may be refreshed while explicit customer edits are retained.

Bounded repetition is the only permitted cyclic route. `RepeatUntil` owns the back edge, maximum iterations, overall deadline, bounded reminders, optional delay, named exits, and idempotency policy. Validation removes only that governed back edge when checking the remainder of the graph for cycles.

Marketplace installation remains a source of tenant-owned copies. Its setup plan is derived from the exact installed pack version, installation bindings, and created asset provenance, making it ordered and resumable without changing prior pack manifests.

## Current implementation audit

- Workflow definitions are already versioned JSON with immutable activation and running-instance version pinning.
- The runtime already has common human task, approval, decision, evidence, notification, generation, signature, integration, SLA, simulation, recovery, and audit paths.
- Marketplace already records immutable pack/version provenance and creates editable tenant-owned assets without updating those assets in place.
- Tenant repository groups and memberships already provide stable tenant-scoped group IDs.
- The existing React Workflow Designer remains the only graph editor.

## Dependency-ordered delivery

### 1. Stable assignments — implemented foundation

- Group assignment mode and tenant-scoped runtime resolution.
- Anyone, everyone, minimum count, percentage, and sequential completion evaluation.
- Friendly Designer controls and validation while preserving legacy role definitions.
- Versioned assignment and Marketplace assignment-slot contracts.
- Remaining: validate selected stable IDs at configuration save against tenant membership and add configurable ordering for sequential group approvals.

### 2. Bounded Repeat Until — implemented foundation

- Governed node contract, five required routes, bounds, deadline, delay, reminders, termination, cycle, recursive-block, and external-effect idempotency validation.
- Runtime repeat state, append-only iteration history, audit event, delay scheduling, simulation, cancellation, and ordinary administrative retry compatibility.
- Remaining: proactive reminder/timeout scheduling, iteration-aware idempotency keys for every external-effect queue, and dedicated administrative force-exit/restart operations.

### 3. Reusable blocks — first customer-owned path implemented

- Versioned block-instance metadata and twelve industry-neutral common block definitions.
- Guided compiler emits normal nodes plus block boundaries and fingerprints.
- Tenant administrators can save connected normal nodes as immutable tenant-owned templates, insert editable copies, and collapse or expand those copies in the existing Designer.
- Start/End boundaries, disconnected selections, overlapping block membership, missing entries/exits, and tenant ownership are validated without changing runtime execution.

### 4. Guided builder — structured generation and regeneration implemented

- Questions use predefined choices and tenant-owned user, group, reusable-block, connection, and configured-operation selections.
- Approval, rejection, correction, repetition, limits, deadlines, reminders, integration success/failure, and completion choices compile into one normal validated graph.
- Existing guided drafts can be reopened and regenerated. Fingerprints preserve edited generated nodes, canvas positions, customer-added nodes/connections, and independent customer-owned blocks where they can be mapped safely.
- Plain-language preview explains assignment, approval/rejection, correction, bounded repetition, reminders, escalation/human resolution, integration, and completion before the draft is applied.

### 5. Marketplace guided installation — implemented foundation

- Ordered relevant steps for review, Document Types, forms/templates, users/groups, adapters/connections, notifications, Workflow variations, preview, and finish.
- Each step explains why it is required, what it creates, its blockers, and progress; setup resumes at the first incomplete dependency.
- Stable user/group choices are stored as IDs; legacy role-slot bindings remain supported.
- Existing tenant assets and published pack manifest hashes remain unchanged.
- Implemented: Insurance Claims pack `1.3.0` is forward-only, uses stable assignment slots, and renders its common evidence sequence as one collapsed, expandable `collect-documents` block. Versions through `1.2.5` remain immutable.

### 6. Cross-industry examples — implemented

- Added Transportation Operations, Accounts Payable, Contract Management, and Employee Onboarding `1.0.0` packs.
- Every pack creates a tenant-owned Document Type and a normal editable Workflow built from common Start, Repeat Until, Human Task, Approval, and End nodes.
- Each canvas starts with one domain-friendly collapsible block and exposes stable action-owner, reviewer, and exception-owner assignment slots.
- Catalog contract tests enforce bounded exits, reminder and iteration limits, common-node composition, stable assignments, and immutable manifest identities.

## Persistence and compatibility

- Migration `0161` extends task groups for group assignments and percentage thresholds. Existing rows remain valid.
- Migration `0162` adds repeat state and immutable iteration history and extends the existing scheduler action vocabulary. It does not change the scheduler uniqueness key used by existing runtime operations.
- Existing Workflow JSON remains deserializable because new authoring metadata is optional and omitted when null.
- `RepeatUntil` is appended to the node enum, preserving existing numeric enum values.
- Published Marketplace manifests retain their historical canonical JSON shape and checksums. New assignment-slot content participates only in new manifest identities.

## Verification plan

- Contract/validator tests: governed routes, bounds, cycles, termination, recursion, assignments, percentages, and legacy definitions.
- Runtime tests: maximum iteration, delay, timeout, reminder maximum, cancellation, administrative recovery, and append-only audit history.
- Idempotency tests: integration, webhook, email/SMS, generation, and signature operations across retries and repeat iterations.
- Authorization tests: tenant isolation, room eligibility, user membership, group membership, and reassignment.
- Simulation tests: satisfied, repeat, limit reached, timeout, and needs-attention routes.
- Marketplace tests: ordered setup, resume behavior, stable binding validation, immutable manifests, independent copies, and non-overwriting updates.
- Frontend checks: TypeScript production build and component-level tests only. Browser automation is explicitly excluded.

## Primary risks

- External side effects can be duplicated unless each queue includes the governed repeat iteration in its idempotency identity.
- A group membership change during an approval must not change the entry-time participant snapshot or threshold.
- Regeneration can erase intentional edits unless fingerprints are compared with both the previous generated graph and current customer graph.
- Pack contract additions can change old checksums unless canonicalization remains version-aware.
- Deadline/reminder workers must remain tenant scoped and lease-safe under concurrent SaaS and on-premises workers.
