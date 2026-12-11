# Insurance claim-system connector certification

Contentverse workflows use one insurer-neutral contract. Each insurance company receives a
tenant-scoped adapter that translates between this contract and its claim system. Workflow
definitions must not contain Guidewire, Duck Creek, Sapiens, mainframe, or customer field names.

## Contract 1.0

The canonical operations are published by
`GET /admin/integrations/insurance-connectors/contract`:

- `insurance.policy.find`
- `insurance.policy.coverage.validate`
- `insurance.claim.duplicates.find`
- `insurance.claim.financials.get`
- `insurance.claim.create`
- `insurance.claim.status.update`
- `insurance.payment.approved.submit`
- `insurance.payment.status.get`

The policy and claim operations are the core claims profile. Payment operations are optional.
The typed request and response definitions live in `InsuranceConnectorModels.cs`. A mapping can
change customer fields and codes, but cannot change the canonical meaning or risk classification
of an operation.

## Certification lifecycle

1. Create an ordinary tenant integration connection. Its endpoint and secret reference remain in
   the existing integration registry.
2. Save a draft adapter manifest with its adapter version, customer system profile, supported
   canonical operations, and the canonical OAuth subject of a dedicated non-human connector
   identity. The subject must differ from the administrator who saves the manifest.
3. Run the matching conformance suite in the customer's non-production sandbox. The runner invokes
   every declared canonical operation, validates the typed response, checks mutation replay
   idempotency, and rejects sensitive credential-shaped output fields.
4. Canonicalize and sign the complete result with the server-managed conformance key. Certification
   accepts neither an administrator-supplied result nor a bare evidence hash: the signature, key ID,
   adapter identity/version/profile, operation set, suite version, and evidence freshness must all
   validate. Certify only when every declared operation passed. Certification has an
   expiry date and must be repeated when the adapter version, mapping, declared operations, or
   canonical contract changes.
5. Activate the adapter only while its integration connection is active and certification is
   current. Re-saving a manifest resets certification to Draft.
6. Suspend immediately when mappings, customer APIs, credentials, or observed behavior change.

Every lifecycle transition is appended to `insurance_connector_certification_events`; evidence is
not overwritten by later certifications.

Each tenant integration connection can have exactly one Active insurer adapter. Draft and
Certified adapter versions may coexist so an insurer can prepare and certify an upgrade without
interrupting the current version. Cutover is explicit: suspend the old Active adapter, then
activate the new Certified adapter. Activation locks the shared connection and rechecks the
current certification and existing Active binding; a database partial unique index is the final
concurrency guard. Contentverse never chooses between overlapping Active certifications.

Certification is also bound to the exact optimistic-concurrency version of the integration
connection exercised by the sandbox suite. That version covers endpoint, authentication mode,
managed secret reference, provider, status, and operation settings because every administrative
connection save advances the same row version. The version is included in the server-signed
evidence, copied into the adapter certificate, and rechecked during certification, activation,
Workflow activation, live-job creation, claim, and completion. Changing the connection therefore
makes the prior certificate unusable immediately; the adapter must run and certify a fresh sandbox
session before it can be activated again. An in-flight session whose connection changes moves to
`NeedsAttention` without deleting its evidence; an administrator can cancel it and start a new
session. Migration 0156 conservatively binds legacy signed certificates to the connection version
present at upgrade time, while legacy lifecycle events retain a null tested-version marker.

## Two independent approvals

Technical certification proves that the adapter obeys schemas, idempotency, error behavior, and
operation semantics in a sandbox. It does not approve an insurer's coverage, reserve, authority,
fraud, privacy, or payment rules. Those rules remain tenant policy and must be approved by the
insurance company.

### Tenant-governed claim decisions

Adapter certification and business-rule compliance are separate controls. Contentverse stores
insurer-specific coverage, duplicate, fraud-risk, reserve-authority, and payment-authority rules as
tenant-scoped versioned policies. Drafts use optimistic concurrency, activation supersedes the prior
active version, and policy changes are captured in append-only snapshots. Automatic duplicate or
fraud rejection cannot be activated without a governance approval reference.

The `InsuranceClaimDecision` Workflow node selects an active policy by stable policy code, reads
configured Document Type metadata fields, evaluates locally without a provider call, and routes only
to `Proceed`, `ManualReview`, or `Reject`. Workflow activation fails if that tenant's policy is not
active. Each evaluation records the exact policy version, bounded dimension outcomes, input hash,
Document/Workflow correlation, actor, and timestamp. Raw claim input is not copied into the decision
record. Re-entry in the same Workflow node iteration is idempotent.

Tenant administrators use `/admin/integrations/insurance-claim-decisions` for policy
list/draft/activate/archive, governed evaluation, and immutable decision history. The insurer
validates these policies against its own authority matrix, regulatory obligations, and approved
claim procedures; the certified adapter continues to prove safe technical translation only.

`insurance.payment.approved.submit` is classified as an irreversible financial action. Declaring
and technically certifying it does not enable it. Activation must explicitly enable financial
actions and include the customer's business approval reference. Activation without that reference
is rejected. Suspending an adapter always disables financial actions.

## Adapter conformance expectations

The external conformance runner for contract 1.0 and conformance suite 1.1 must verify, for every
declared operation:

- canonical request and response schema compatibility;
- tenant isolation and use of only the selected tenant connection;
- deterministic mapping of customer codes to canonical values;
- bounded timeouts and normalized, non-sensitive error responses;
- stable idempotency for claim creation, claim status mutation, and payment submission;
- safe replay after network ambiguity;
- no financial submission without both workflow approval and adapter business approval;
- correlation of workflow instance, document, claim, and provider identifiers;
- redaction of credentials, payment details, and protected personal data from logs.

Contentverse records the suite version, SHA-256 identifier, evidence signature, and signing-key ID
rather than trusting a generic "connection test". The local development host generates a dedicated
conformance signing key; production deployments must supply
`InsuranceConnectors:ConformanceSigningKey` from their secret manager and a stable
`InsuranceConnectors:ConformanceSigningKeyId`. This key must not be reused for storage encryption.

`GET /admin/integrations/insurance-connectors/contract/schema` publishes the complete insurer-neutral
wire contract as one self-contained JSON Schema 2020-12 document. Every operation descriptor links
its request and response to a `#/$defs/...` fragment in that catalog. Canonical wire property names
are camel case, every record declares its required nullable members explicitly, and
`additionalProperties: false` prevents undocumented carrier data from becoming part of the shared
contract. Carrier-specific codes and fields remain inside the customer adapter mapping.

The reusable `InsuranceConnectorConformanceRunner` accepts any implementation of
`IInsuranceConnectorSandboxAdapter`. `ReferenceInsuranceSandboxAdapter` executes all operations
deterministically without a provider call and proves the SDK lifecycle. Customer adapters implement
the same interface against their approved sandbox transport.

## Durable customer-sandbox protocol

For a real insurer adapter, an administrator starts a conformance session against an exact adapter
row version. The session snapshots the adapter ID, connection ID/version, adapter version, customer
system profile, dedicated connector subject, canonical contract, and suite version. Only one Pending
or Running session is permitted per adapter. A session cannot start when the connector subject is
missing or equals the administrator who starts the run.

Contentverse creates one synthetic leased job for every declared operation. Claim/status/payment
mutations receive a second `IdempotencyReplay` job with the identical request and idempotency key.
Mutation keys and non-empty Workflow/Document identifiers are scoped to the conformance session, so
a later certification run cannot inherit a prior sandbox mutation while Initial and replay remain
identical within one run.
The replay remains unclaimable until the Initial job succeeds. An insurer-specific connector worker:

1. authenticates as the active canonical non-human identity whose exact OAuth subject is bound to
   the adapter manifest and snapshotted into the session; tenant-administrator status is neither
   required nor sufficient for job execution;
2. claims bounded jobs for its tenant and receives adapter/connection identifiers plus the canonical
   synthetic request, but never a credential or secret value;
3. resolves the tenant connection through its approved deployment-side secret mechanism;
4. maps and executes the request only in the customer's approved non-production sandbox;
5. completes using the unique lease ID and attempt while the lease remains unexpired.

Responses must be JSON objects no larger than 65,536 bytes. Failures carry a normalized error code,
not a provider response or credential-bearing error message. Expired leases are safely reclaimed;
attempt exhaustion fails the session. Session-level advisory serialization ensures simultaneous last
job completions cannot leave a fully executed session unsigned. Claim returns only jobs assigned to
the caller's exact subject. Completion rechecks that subject together with lease owner, lease ID,
attempt, expiry, and immutable connection version. The subject is also covered by signed evidence.

This identity binding establishes separation of duties and proves which configured Contentverse
connector principal used the leased protocol. It does not independently prove the downstream network
call reached the insurer sandbox; insurer-side API logs, mTLS identity, and sandbox audit exports
remain customer evidence when that stronger transport-level assertion is required.

A legacy adapter without a connector subject is immediately runtime-ineligible even if its prior
status says Active and its older certificate has not expired. Workflow activation, live-job creation,
claim, and completion all fail closed until an administrator resaves the manifest with a dedicated
subject and completes a fresh certification/activation cycle. The compliance assessment reports
`ConnectorIdentityUnbound` without silently mutating the lifecycle record.

Once all operations succeed, Contentverse groups Initial and replay results. Suite 1.1 requires every
canonical response property, bounded collections and text, valid identifiers/dates/currencies,
nonnegative bounded money values, internally consistent financial currencies, credential-shaped
output exclusion, and stable replay mutation identity. Missing members no longer pass merely because
a .NET record can be deserialized. Failures use `CanonicalResponseSchemaInvalid`,
`SensitiveOutputDetected`, or `IdempotencyVerificationFailed`; any failure produces no attestation.
Successful evidence is signed, and its durable session identity is the input to certification.

Every session/job status transition is appended by database triggers to
`insurance_connector_conformance_events`, including the actor and attempt. This history is available
without exposing stored sandbox responses.

The **Details** action on each customer-sandbox session exposes the signed evidence identity,
issuance and expiry, and the per-canonical-operation schema, replay/idempotency, sensitive-output,
and pass/fail results. It also renders the immutable session/job event timeline with transition,
attempt, actor, and occurrence time. Durable-session administration responses expose only the
evidence hash and signing-key ID; the signature remains server-side. New terminal session
finalization atomically replaces synthetic requests and sandbox responses with empty objects after
the signed scenario result is produced. Historical terminal rows created before this boundary remain
untouched pending separately authorized destructive retention cleanup.

Certification accepts a `conformanceSessionId`, not client-posted evidence. The API resolves that
session inside the current tenant and requires it to be Succeeded for the same adapter and
connection. It then verifies the persisted server signature and exact manifest, contract, suite,
operation, scenario, and freshness bindings before changing adapter state. The deterministic
reference runner has no durable customer-sandbox session and therefore cannot certify a customer
adapter.

## Runtime enforcement

Workflow activation fails when an `insurance.*` operation does not have a tenant-owned adapter for
the selected connection that is Active, unexpired, signed, certified for that exact operation, and
certified by the current contract and conformance suite.
The durable integration queue repeats the same check while claiming and completing work so an
adapter suspended after Workflow activation cannot execute. Payment submission also requires
`financial_actions_enabled`; technical certification alone never satisfies that condition.

Each live Workflow integration job also snapshots the connection row version that was current at
enqueue time. Claim, callback registration, and completion require that immutable job version to
match the current connection and, for insurer operations, the adapter's certified connection
version. Saving the connection therefore cannot make an older queued job eligible under newly
certified settings. Reconciliation moves affected pending, retrying, processing, or callback-waiting
jobs to `NeedsResolution` with `InsuranceConnectionConfigurationChanged`, revokes their lease and
callback capabilities, and retains their payloads for investigation. These jobs cannot be retried;
after certifying the current configuration, an administrator must start a new Workflow execution so
a new job is created against the current version.

Live Workflow integration nodes use the same operation-specific camel-case request contracts as
the sandbox. Required insurer-neutral values are read from governed Document Type fields; optional
configuration maps a canonical input to a customer-defined field key without embedding a carrier's
schema in the Workflow definition. Activation verifies the required fields and compatible field
types. Runtime request construction fails closed when a required value is absent, too long, or has
an invalid date, amount, or currency shape. Mutation requests receive a deterministic idempotency
key scoped to the Workflow instance, node, and correction iteration, so a queue retry cannot create
a second business mutation. Non-insurance integration operations retain the existing generic
document envelope.

Successful live completions are not trusted solely because the adapter passed an earlier sandbox
run. Before response mappings can change the Document, the queue revalidates the response against
the exact canonical operation shape, semantic bounds, and sensitive-output prohibition used by the
current conformance suite. A missing or invalid response is discarded, recorded with
`InsuranceCanonicalResponseInvalid` or `InsuranceSensitiveOutputDetected`, and immediately moves
that job to `NeedsResolution` without applying any field or participant mapping. The adapter remains
active until a tenant administrator reviews the incident and explicitly suspends it; one malformed
response does not silently disable every Workflow sharing a connection.

The same shared validator checks the canonical request after construction and again before a lease
is returned to a connector. This prevents pre-upgrade or malformed queued envelopes from being
released to an insurer system; they are terminalized as `InsuranceCanonicalRequestInvalid` with the
normal atomic job audit. For claim financials, claim-status updates, and payment-status reads, the
completion boundary also requires the response claim/payment identity to match the exact request.
An otherwise valid response for a different business record is discarded as
`InsuranceResponseCorrelationInvalid` before mappings run.

Canonical array responses use governed connection-operation reductions rather than insurer-specific
Workflow code. Policy lookup maps `policies` through both `Count` and `SingleOrDefault`: the latter
copies `policyId` only for exactly one match and writes its explicit scalar/null fallback for zero or
multiple matches. The Workflow branches on the count and sends every ambiguous result to attention,
so it never chooses an arbitrary insurer policy. Duplicate lookup maps the maximum candidate score
with an explicit numeric zero for a valid empty candidate list. Paths, array sizes, scalar shapes,
typed Document fields, and the complete mapping transaction remain bounded as described in the
unified Document Workflow operations runbook. After the governed claim decision or a required human
approval, the starter invokes `insurance.claim.create`; its canonical response maps the claim ID,
claim number, and status before later generation, signature, and claim-status synchronization.
Before `insurance.claim.status.update`, the starter writes its explicit target status. When the node
does not configure a Document approval-reference override, runtime derives a stable minimum-data
reference from structured records in the current Workflow iteration: a `Proceed` insurer-policy
decision ID, or—after `ManualReview`—an Approved work item completed after that decision. Earlier
evidence-review approvals cannot satisfy the latter rule. A Reject decision, missing decision, or
missing later approval fails closed before a connector job is created.

The tenant-admin Workflow Runtime health response includes
`insuranceContractFailureCount`, a subset of integration jobs requiring attention. The automation
inventory labels the stable failure code as a canonical insurer contract incident. A malformed
queued request cannot be retried because its immutable envelope cannot become compliant; the UI
directs the administrator to correct the Workflow definition and create a new job. Response and
correlation incidents remain reason-gated for audited retry after the adapter or mapping is reviewed.

The same health response proactively evaluates every Active insurer adapter. It reports the number
of Active adapters, a distinct attention count, certificates expiring within 30 days, already
expired certificates, inactive or changed tested connections, obsolete contract/suite bindings,
and the next future certification expiry. Root-cause counts may overlap while the attention count
does not. Workflow Runtime directs administrators to Integrations → Insurer adapters before drift
becomes a failed production job; no credential, endpoint, payload, or signature material is exposed.

`GET /admin/integrations/insurance-connectors/adapters/compliance-assessments` provides the
tenant administrator with the point-in-time evidence behind those counts for every adapter. It
evaluates persisted lifecycle state, connection activity and exact row version, certificate
freshness, signed-evidence presence, current contract and conformance suite, complete operation
coverage, and separately approved financial-action eligibility. Stable issue codes identify each
failed or approaching boundary, while `runtimeEligible` uses the same fail-closed conditions as live
execution. The assessment is read-only: expiry or configuration drift never silently edits a
customer adapter, clears its approval, or appends a lifecycle event. The existing explicit Suspend,
renew-certification, and Activate actions remain optimistic-concurrency-controlled and audited.

## Structured party-reference disclosure

Canonical duplicate-search and claim-create requests contain an empty `partyReferences` array by
default. A Workflow revision may populate it only when a tenant administrator:

1. selects 1–20 participant role codes in `partyReferenceRoleCodesJson`;
2. sets `partyReferenceDisclosureConfirmed` to `true`; and
3. acknowledges the separate activation warning naming the roles and selected certified insurer
   connection.

Changing the operation clears the confirmation. Runtime includes only active participants in the
selected roles whose verification is `Verified`, consent is `Granted` or `NotRequired`, source is
`Api`, `PortalIdentity`, or `Integration`, and explicit `sourceReference` is present. Email
addresses, phone numbers, display names, and contact points are never inferred as party references.
References are deduplicated and bounded to 100 insurer-neutral `system`, `type`, and `value`
records. Integration audit metadata records only the disclosed count, not the identifiers.

## Administration endpoints

All routes require the existing tenant-administrator authorization:

Claim decision governance:

- `GET /admin/integrations/insurance-claim-decisions/policies`
- `PUT /admin/integrations/insurance-claim-decisions/policies/{policyId}/draft`
- `POST /admin/integrations/insurance-claim-decisions/policies/{policyId}/activate`
- `POST /admin/integrations/insurance-claim-decisions/policies/{policyId}/archive`
- `GET /admin/integrations/insurance-claim-decisions/policies/{policyId}/events`
- `POST /admin/integrations/insurance-claim-decisions/evaluate`
- `GET /admin/integrations/insurance-claim-decisions/decisions`

Adapter certification:

- `GET /admin/integrations/insurance-connectors/contract`
- `GET /admin/integrations/insurance-connectors/contract/schema`
- `GET /admin/integrations/insurance-connectors/adapters`
- `GET /admin/integrations/insurance-connectors/adapters/{adapterId}/events`
- `POST /admin/integrations/insurance-connectors/conformance/reference/run`
- `POST /admin/integrations/insurance-connectors/reference-sandbox/provision`
- `POST /admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs/claim`
- `POST /admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs/{jobId}/complete`
- `GET /admin/integrations/insurance-connectors/conformance-sessions`
- `GET /admin/integrations/insurance-connectors/conformance-sessions/{sessionId}`
- `GET /admin/integrations/insurance-connectors/conformance-sessions/{sessionId}/events`
- `POST /admin/integrations/insurance-connectors/adapters/{adapterId}/conformance-sessions`
- `POST /admin/integrations/insurance-connectors/conformance-sessions/{sessionId}/cancel`
- `POST /admin/integrations/insurance-connectors/conformance-jobs/claim`
- `POST /admin/integrations/insurance-connectors/conformance-jobs/{jobId}/complete`
- `PUT /admin/integrations/insurance-connectors/adapters/{adapterId}`
- `POST /admin/integrations/insurance-connectors/adapters/{adapterId}/certify`
- `POST /admin/integrations/insurance-connectors/adapters/{adapterId}/activate`
- `POST /admin/integrations/insurance-connectors/adapters/{adapterId}/suspend`

The reference-sandbox routes are a development and acceptance convenience, not an alternate
production certification boundary. Provisioning is deployment-gated, creates a credential-free
synthetic provider, and signs evidence bound to the exact connection version and dedicated
connector subject. Its agent claim route is filtered by both current tenant and provider; there is
no reference-agent API that can claim across tenants. See
[Reference Insurance Sandbox](reference-insurance-sandbox.md).

Optimistic `expectedVersion` checks prevent one administrator from silently overwriting another
administrator's certification or activation decision.

The Integrations experience exposes this lifecycle under **Insurer adapters**. Tenant
administrators can bind a manifest to an active connection, select the canonical operation profile,
start and cancel durable customer-sandbox sessions, follow per-session job progress, certify only a
server-signed successful session, activate a current certification, and suspend runtime use.
Irreversible payment submission is visibly separate and requires the insurer's business-approval
reference at activation. **Claim policies** remains a separate tab because technical adapter
conformance does not approve carrier coverage, fraud, reserve, or payment-authority rules.

An unchanged active adapter may run a fresh sandbox suite before expiry. Accepting that new signed
attestation moves the adapter back to `Certified`; runtime claims stop until an administrator
explicitly activates the new certification, and any financial-action approval must be supplied
again. Workflow activation, runtime job claim, and completion independently require the active
certified operation, current expiry, signed evidence, and—for approved-payment submission—a bounded
nonblank business-approval reference. This keeps renewal fail-closed even if an inconsistent row
somehow bypasses the database constraint.

Each adapter card also exposes **Certification history**. This tenant-admin view reads the
append-only lifecycle ledger for draft saves, certifications, activations, suspensions, and
revocations. Migration 0154 makes future events point-in-time snapshots of the tenant connection,
adapter code/version, customer system profile, contract/suite, operation set, certification expiry,
evidence hash/signing-key ID, financial-action state, approval reference, reason, actor, and time.
Legacy rows are backfilled with the only available current manifest identity and retain their
original event time. The stored evidence signature is deliberately omitted from the read projection.
