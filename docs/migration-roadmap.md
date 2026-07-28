# Migration Roadmap

## Phase 0 - Product Discovery and Hardening

Duration: 4-8 weeks.

Deliverables:

- Map existing modules to bounded contexts.
- Create DB schema inventory and dependency graph.
- Add current-system smoke tests.
- Define document open, annotation save, OCR, indexing, scanning, login, user import, and workflow golden paths.
- Build a representative document corpus covering every supported format, large files, malformed files, password protection, annotations, redactions, signatures, versions, split, print, and export.
- Record LEADTOOLS and Syncfusion capability, fidelity, latency, memory, Linux compatibility, and licensing requirements against that corpus.
- Freeze new legacy patterns: no more direct DB feature unlocks, hard-coded paths, or local-only config.

## Phase 1 - Foundation

Duration: 6-10 weeks.

Deliverables:

- New solution structure under `ContentverseNext/src`.
- Shared platform libraries for tenant context, identity, entitlements, feature flags, audit, logging, storage, and messaging.
- API gateway/BFF skeleton.
- CI pipeline with build, test, static analysis, dependency scanning, and container build.
- Database migrations with seeded platform tables.
- On-prem packaging plan.

## Phase 2 - Strangler Layer

Duration: 8-16 weeks.

Deliverables:

- Wrap existing Java and .NET capabilities behind stable APIs.
- Introduce LEADTOOLS and Syncfusion viewer-provider adapters without changing existing customer behavior.
- Add a capability registry and routing decision log; initially mirror current routing before enabling automatic selection.
- Route selected new UI/API paths through the new gateway.
- Implement central tenant/license/feature checks once and call them from legacy bridges.
- Start writing new code only in new modules.

## Phase 3 - Document Platform

Duration: 12-24 weeks.

Deliverables:

- Replace scattered document conversion APIs with one document-processing contract.
- Move OCR, thumbnails, PDF conversion, Word/Excel/PDF viewing, and text extraction to queue-driven workers.
- Store generated artifacts with lifecycle policies.
- Add document-processing replay and dead-letter handling.
- Implement the product-owned viewer session API and capability router.
- Prefer Syncfusion for supported lightweight PDF/Office paths and LEADTOOLS for broad-format and specialized operations.
- Implement canonical annotation revisions plus lossless LEADTOOLS XML and Syncfusion adapters.
- Preserve page and navigation state during required provider transitions.
- Implement fail-closed redaction with draft, applied, burned, and verified states.
- License Contentverse capabilities rather than vendor viewer names.
- Add automatic provider fallback only for operations proven equivalent by the compatibility corpus.

## Phase 4 - Core Domain Migration

Duration: incremental.

Recommended order:

1. Identity, tenant, and license.
2. Repository metadata and document versions.
3. Viewer and annotation.
4. Search and indexing.
5. Workflow.
6. Integrations.
7. Admin and reporting.

Each migrated context should retire equivalent legacy code paths.

## Phase 5 - SaaS Readiness

Deliverables:

- Tenant isolation tests.
- Load tests for document open, search, upload, OCR, and workflow.
- Provider-routing and failover tests across SaaS and on-prem deployments.
- Performance SLO tests for first-page-ready time, subsequent-page rendering, annotation saves, split, print, export, and redaction processing.
- Backup/restore per tenant.
- Billing/entitlement admin.
- Deployment automation.
- Security review and penetration test.
- Operational runbooks.

## Release Strategy

Use parallel-run migration:

- Existing product remains supported.
- New platform takes over one bounded context at a time.
- Data migration scripts are repeatable and reversible where possible.
- Every migration has a verification report.

Avoid a big-bang cutover.
