# Target Architecture

## Architecture Style

Start as a modular monolith plus isolated workers.

This gives clean code ownership and SaaS readiness without creating too many network hops while the domain is still being rediscovered.

Split into services only where the boundary is already natural:

- API gateway / BFF.
- Identity and tenant management.
- Document processing workers.
- Search and indexing.
- Notification/integration workers.
- License and entitlement service.

Current implementation skeleton follows this model with a core API and separate worker projects for document, PDF, Office, text extraction, and batch scanning workloads.

## Bounded Contexts

Recommended modules:

- `Identity` - users, groups, roles, SSO, MFA, sessions, service accounts.
- `Tenant` - customer account, environment, subscription, deployment mode, limits.
- `Licensing` - signed licenses, entitlements, feature availability, usage limits.
- `Repository` - cabinets, folders, documents, versions, metadata, retention.
- `ViewerAnnotation` - document rendering, annotation model, redaction, digital signature hooks.
- `Workflow` - routing, approvals, assignments, escalations.
- `Ingestion` - scanning, batch import, OCR queueing, file normalization.
- `Search` - text extraction, indexing, query API.
- `Admin` - audit, settings, policy, diagnostics.
- `Integrations` - SharePoint, Azure AD, email, storage providers, Adobe Sign.

## Runtime Components

```
Web Client
  -> API Gateway / BFF
     -> Modular Application API
        -> SQL Server
        -> Object Storage
        -> Message Queue
        -> Search Index
        -> License Evaluator
     -> Document Worker Pool
     -> Indexing Worker Pool
```

## SaaS Model

Use the same codebase for SaaS and on-prem.

The server requires a deployment profile of `Saas` or `OnPremises`. The configured profile is validated against the tenant and commercial entitlement source; the browser cannot select or override it. The validated workspace bootstrap response supplies presentation capabilities so the web client can compose the appropriate administration experience.

- SaaS: Plan, Members, Invitations, Billing, and simple Member/Viewer access.
- On-premises: offline license, Keycloak directory mappings, access profiles, named assignments, concurrent pools, and diagnostics.

Both experiences use the same Keycloak identity foundation, entitlement evaluator, permission model, audit trail, and document authorization pipeline. Deployment-specific workflows sit behind application interfaces rather than creating separate product codebases.

Recommended tenant isolation progression:

- Phase 1: shared database with mandatory `TenantId`, row-level security, strict query filters, and automated tests.
- Phase 2: tenant partitioning for large customers by database/schema/storage account.
- Phase 3: dedicated deployment for regulated or very large customers.

Every table containing customer-owned data must include `TenantId` unless it is global platform metadata. Every request must carry tenant context from authenticated claims, not from a user-editable parameter.

## On-Prem Model

On-prem should run the same services with:

- Single-tenant or multi-tenant mode selected at install time.
- Signed offline license file.
- Local SQL Server.
- Local file/object storage.
- Optional connection to vendor license activation service.
- No dependency on direct internet access for runtime operation unless customer enables cloud integrations.

## Storage

Use object-storage semantics internally:

- SaaS: Azure Blob Storage, S3-compatible storage, or equivalent.
- On-prem: local MinIO/S3-compatible storage, SMB-backed storage, or SQL-backed storage only where unavoidable.

The application should not expose raw server paths to users or workers.

## Unified Viewer and Provider Routing

The web client presents one Contentverse viewer and toolbar. LEADTOOLS and Syncfusion are replaceable providers behind Contentverse contracts; vendor types must not cross into repository, licensing, workflow, or public API models.

```
Contentverse Viewer
  -> Viewer Session API
     -> Capability Router
        -> Syncfusion Provider
        -> LEADTOOLS Provider
     -> Canonical Annotation Service
     -> Rendition/Object Storage
     -> Audit Trail
```

Routing uses content inspection rather than file extension alone. It evaluates:

- MIME type and file signature.
- requested capability.
- tenant feature entitlement.
- provider installation and SDK license state.
- provider health and platform compatibility.
- tenant compatibility overrides.
- document size and performance policy.

Preferred behavior:

- Use Syncfusion for lightweight browser PDF viewing and supported Office/PDF operations.
- Use LEADTOOLS for broad and legacy format support, unlockable redaction, and LEADTOOLS-specific workflows.
- Use LEADTOOLS conversion workers to create standardized renditions when a legacy source can then be viewed efficiently through the lightweight path.
- Keep the original object immutable and retain every generated rendition with its source version and processing profile.

Customers buy Contentverse capabilities, not viewer engines. The router may transition providers when a selected operation requires it, but the user remains in one Contentverse workflow. Provider transitions preserve navigation state and must not discard unsaved annotations.

Annotations are stored in a canonical versioned model with provider adapters. Legacy LEADTOOLS XML and Syncfusion payloads are compatibility formats, not the system of record. Redaction export must remove protected content, create an immutable output, verify the result, and emit compliance audit events.

## Messaging

Use queues for slow or unreliable work:

- OCR.
- PDF conversion.
- thumbnail generation.
- text extraction.
- batch scanning ingestion.
- large imports.
- external integrations.

SaaS can use managed queues. On-prem can use RabbitMQ, SQL-backed jobs, or a bundled queue depending on installation size.

## Observability

Every component should emit:

- structured logs with tenant, user, correlation ID, request ID, document ID where applicable.
- OpenTelemetry traces.
- metrics for latency, queue depth, failed jobs, conversion time, document open time, and license denial counts.
- metrics for viewer provider selection, fallback counts, page render latency, first-page-ready time, annotation save latency, and redaction burn/verification failures.
- health checks for DB, storage, queue, search, and license state.
