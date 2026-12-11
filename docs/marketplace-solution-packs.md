# Marketplace Solution Packs

Contentverse remains an industry-neutral document management and Workflow platform. Industry and business-process behavior is delivered as optional, tenant-installed solution packs from Marketplace.

## Product Boundary

- Document Types, the Workflow designer, and the common node catalog are core platform capabilities.
- A pack composes those capabilities; it does not add a second Workflow engine or a separate pack-node palette.
- Pack manifests are declarative, versioned, checksum-identified, and validated before installation.
- Pack manifests cannot contain arbitrary executable code.
- Legacy `InsuranceClaimDecision` workflows remain readable and executable, but that node is hidden from new design and is rejected in new Marketplace manifests.
- Tenant assets created from a pack are editable and are never silently overwritten by a later pack version.

## Installation Lifecycle

1. Before installation, a tenant administrator sees the dependency-ordered setup journey, why every relevant step exists, which assets Contentverse creates automatically, and which selections the administrator must make.
2. The administrator confirms the exact pack version and manifest SHA-256 by choosing **Begin guided installation**.
3. Contentverse records a tenant-scoped installation and append-only installation event.
4. Included Document Type definitions and governed notification templates are created as tenant-owned editable assets and recorded with pack/template provenance.
5. Notification-template provisioning is atomic, idempotent on retry, and refuses to overwrite an unrelated tenant template that already uses the same stable key.
6. The in-product guide starts at review and moves through only relevant steps. Later required steps remain locked until the current dependency is complete.
7. The installation remains `SetupRequired` until every required connection, person/group, and governed resource slot is mapped.
8. New people bindings select real tenant users or groups by stable identifier. Existing role-code bindings remain readable and executable.
9. Connection mappings are validated against tenant ownership, active status, and required allowlisted operations. Credentials remain in the integration vault; the pack stores only connection identifiers.
10. A ready installation can create any number of independent Workflow drafts from any included template.
11. The administrator receives a plain-language route preview and can open each created variation in the existing Workflow Designer.
12. The first created Workflow moves the installation from `Ready` to `Active`.
13. Archiving an installation prevents additional Workflow creation but does not delete or disable tenant-owned assets already created from it.

## Template Instantiation

Every Workflow template references a Document Type template key and may reference logical connection or role slots. Instantiation:

- generates new node, edge, and Workflow identifiers;
- replaces logical connection and role slots with the tenant's configured bindings;
- saves a normal editable tenant Workflow draft;
- records the exact pack code, pack version, template key, and source manifest SHA-256;
- can be repeated for departments, regions, products, or lines of business without coupling the resulting workflows.

If provenance recording fails after Workflow persistence, the API archives the new draft as a compensating safeguard so an untracked Marketplace workflow cannot remain usable.

## First-party Insurance Claims Pack

Version `1.0.0` is retained as an immutable manifest and includes:

- one Insurance Claim Document Type draft;
- Auto claim automation;
- Home and property claim automation;
- Cargo claim automation;
- General claim automation;
- required Claims system connection slot;
- optional signature-provider connection slot;
- required Adjuster and Claim supervisor role slots.

The templates use only common nodes such as Start, Resolve Participant, Evidence Requirement, External Request, Wait for Evidence, Approval, Integration Action, and End. Insurance-specific meaning comes from configuration, document metadata, governed operations, and tenant mappings.

Insurance adapter certification and claim-decision policy administration are shown only inside the installed Insurance Claims pack. They are not global Integration tabs.

Version `1.1.0` keeps the same common-node architecture and adds configured integration actions for policy lookup, coverage validation, and duplicate-claim search. Existing `1.0.0` installations remain pinned until a tenant administrator explicitly reviews and applies an update.

Version `1.2.0` provides complete Auto, Property, Cargo, and General claim automations. Each editable template composes only common Workflow nodes and includes:

- certified policy lookup, exact-policy cardinality, coverage validation, and duplicate search;
- two line-of-business evidence requirements with secure requests, reminders, OCR/extraction, validation, bounded correction, and human exception review;
- deterministic common Decision-node routing for ineligible, automatic, and manual-review paths;
- governed claim creation, decision-letter generation, and provider-neutral signature;
- an explicit payment-required decision, separate payment approval, idempotent approved-payment submission, and payment-status retrieval;
- target claim-status mutation followed by connected-system synchronization;
- explicit failure routes to a Claim supervisor task instead of silent completion.

The version introduces a new `Insurance Claim (complete automation)` Document Type template rather than changing a tenant-owned earlier definition. This allows an upgrade to preserve customized `1.0`/`1.1` Document Types while provisioning the complete schema for future `1.2` Workflow creation.

Required `1.2` setup consists of a certified claims-system connection, a supported signature-provider connection, Adjuster, Claim supervisor, and Payment approver roles, and a tenant-owned governed PDF generation template. Marketplace stores only their tenant-scoped identifiers. Credentials remain in the integration vault, and the generated Workflow is still a normal customer-editable draft.

Connection selection is capability-based. `GET /packs/{packCode}/compatible-connections` evaluates
each tenant connection against the selected pack version's required operations, exact response
mappings, active state, and—when insurance operations are present—current connector certification
and financial-action eligibility. The setup selector presents compatible connections first and
keeps an already selected connection visible with actionable issues if it later becomes ineligible.
In development and acceptance deployments, **Add reference sandbox** provisions the separate
synthetic connector described in [Reference Insurance Sandbox](reference-insurance-sandbox.md).
The sandbox is not part of the pack manifest and can be replaced with a customer connector without
changing any installed Workflow.

Version `1.2.1` adds deterministic payable calculation while preserving every existing `1.2.0` installation and generated customer Workflow. New Workflows created from `1.2.1` calculate the proposed payable amount with common Decision, Approval, and Set Metadata nodes. The default editable expression is `max(0, min(submitted amount, coverage limit) - deductible)`. Missing inputs route to Adjuster review; the expression does not introduce an insurance-only runtime node and remains part of the immutable Workflow version copied into the tenant's editable draft.

Version `1.2.2` closes the output-presence readiness boundary. Pack setup verifies that every required canonical insurer operation is valid and maps every authoritative output consumed by later common nodes, including policy cardinality and identity, coverage and deductible values, duplicate score, created-claim identity/status, payment identity/status, and synchronized final claim status. Missing mappings keep the installation in `SetupRequired` with exact operation and Document-field guidance.

Version `1.2.3` verifies mapping meaning. Each required output declares its canonical direct response path or exact bounded reduction contract, including source array, selected value, operator, and required empty-result value. A connection that populates the correct target field from the wrong canonical response property therefore remains `SetupRequired`. The update preview reports the stronger configuration requirement before application, and the setup panel displays the exact expected binding.

Version `1.2.4` closes the claim-financial and payment-reconciliation gap. After claim creation, each template retrieves authoritative incurred, previously paid, and outstanding-reserve amounts through `insurance.claim.financials.get`. Common Decision rules verify that submitted, limit, deductible, and financial currencies match; the common Set Metadata expression then caps the additional payable amount by the provisional payable, remaining incurred amount, and outstanding reserve. Payment-status reconciliation must return the submitted amount and currency and a configured terminal status before the claim is closed and synchronized. Mismatches route to Claim supervisor attention. Marketplace readiness also requires the connection's explicit sensitive-field mapping policy for governed financial and payment outputs, matching the runtime boundary.

Version `1.2.5` adds governed claimant outcome communication. The pack bundles approved and not-approved email templates, installs them as tenant-owned editable notification assets, and references them from ordinary common `Send Email` nodes. Successful synchronization sends the approved outcome; business rejection or signature/payment decline sends the not-approved outcome. Runtime recipient resolution still uses the normal `claimant` participant role, so no pack-specific node or delivery engine is introduced.

Version `1.3.0` is the current catalog version and introduces the simplified Designer presentation. Each Auto, Property, Cargo, and General Claims starting point contains one collapsed, domain-friendly **Collect and validate claim documents** block. Expanding it reveals the existing common evidence requirement, request, processing, validation, correction, and review nodes; activation and execution still use the same Workflow engine. The block records its requirements, bounded correction rounds, overall deadline, bounded reminders, success route, and human-resolution routes as governed authoring configuration. New installations bind evidence review, exception resolution, and payment approval to real tenant users or groups through stable assignment slots. Existing `1.0.0`–`1.2.5` manifests, installations, activated Workflow versions, and running instances remain unchanged.

## Cross-industry Reference Packs

The catalog also includes four independent `1.0.0` starting points: **Transportation Operations**, **Accounts Payable**, **Contract Management**, and **Employee Onboarding**. Each pack installs one tenant-owned Document Type and offers one editable Workflow variation. The Designer initially shows one domain-friendly reusable block, while expansion reveals the same common `RepeatUntil`, `HumanTask`, and `Approval` nodes used by every industry.

All four examples use the governed bounded-repeat contract: three attempts, a seven-day overall deadline, a one-day delay and reminder interval, no more than two reminders, and explicit satisfied, limit-reached, timed-out, and needs-attention exits. Installation asks the administrator to bind the action owner, reviewer, and exception owner to stable tenant user or group IDs. No industry-specific runtime node, adapter, role name, or second execution model is introduced.

The published block labels demonstrate that domain language remains presentation and configuration: **Collect and validate delivery documents**, **Review and approve an invoice**, **Review and correct contract terms**, and **Collect and validate onboarding information** all compile to common Workflow capabilities.

## Pack Updates

1. An installed pack reports an update only when the catalog contains a newer semantic version.
2. The administrator reviews a preview of added, changed, and removed Workflow, Document Type, and notification templates before applying it.
3. Updates are forward-only and require the exact target version, manifest SHA-256, and current installation `rowVersion`.
4. Existing tenant-owned Workflows, Document Types, and notification templates are preserved without modification, including assets created from a template that the new version removes.
5. Newly added Document Type and notification templates are materialized as tenant-owned editable assets. Newly created Workflows use the updated templates and record the new version and checksum in their provenance.
6. Required connection and role mappings are revalidated against the target manifest. An installation returns to `SetupRequired` only when the new version introduces configuration that is not yet satisfied.

This deliberately avoids a merge engine for customer-edited assets: an update changes the pack templates available for future creation, never the customer's existing documents or automations.

## API Surface

Tenant-administrator routes are under `/admin/marketplace`:

- `GET /packs`
- `GET /packs/{packCode}`
- `GET /packs/{packCode}/setup-preview`
- `GET /packs/{packCode}/compatible-connections`
- `GET /installations`
- `GET /installations/{installationId}`
- `GET /installations/{installationId}/setup-plan`
- `GET /installations/{installationId}/update-preview`
- `GET /resources/generation-templates`
- `POST /packs/{packCode}/install`
- `PUT /installations/{installationId}/configuration`
- `POST /installations/{installationId}/update`
- `POST /installations/{installationId}/workflows`
- `POST /installations/{installationId}/archive`

All repository operations enforce tenant correlation. Installation configuration uses optimistic concurrency through `rowVersion`.

## Pack Authoring Rules

- Use stable lowercase pack codes and semantic, immutable version identifiers.
- Use stable template and slot keys.
- Use only common Workflow node types.
- Reference connections through `connectionSlotKey`, never hard-code a customer connection identifier.
- Prefer stable user/group assignment slots through `assignmentSlotKey`; retain `roleSlotKey` only for immutable legacy pack versions.
- Reference governed tenant resources through `resourceSlotKey`; do not ship placeholder resource identifiers as customer configuration.
- Bundle every notification template referenced by a `Send Email` or `Send SMS` node and use a new stable key when published content must change.
- Declare the minimum operations required by each connection slot.
- Namespace Document Type codes and field keys using supported lowercase identifiers.
- Keep template defaults safe: drafts may be created, but activation remains subject to normal Workflow and integration preflight validation.
- Publish a new immutable version for every manifest change; never edit an already distributed version.

## Database

Migration `0159_marketplace_solution_packs_postgresql.sql` creates tenant-scoped installations, asset provenance, and append-only Marketplace events. Migration `0160_marketplace_resource_bindings_postgresql.sql` adds tenant-owned governed resource bindings without storing resource content or credentials. Apply migrations with `Contentverse.DatabaseMigrator` before deploying the Marketplace-enabled API.
