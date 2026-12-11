# Architecture Decisions

## ADR-001: Modular Core With Worker Services

Decision: ContentverseNext uses a modular Core API and separate worker services for heavy document workloads.

Reason:

- Prevent the old web/server process from becoming responsible for conversion, OCR, previews, indexing, and scanning.
- Keep tenant, license, identity, permissions, repository metadata, workflow, and audit in one consistent policy layer.
- Allow document processing scale-out independently.

## ADR-002: PostgreSQL First, Provider Abstractions Always

Decision: PostgreSQL is the first low-cost production database target.

Reason:

- Runs well on Linux.
- Free/open source.
- Strong relational, JSON, indexing, and queue-starter capabilities.

Boundary:

- Domain code depends on repositories and contracts, not Npgsql.
- PostgreSQL code lives in `Contentverse.Infrastructure.PostgreSql`.

## ADR-003: PostgreSQL Queue First, Replace Later If Needed

Decision: Use `document_processing_jobs` as an initial queue for small deployments.

Reason:

- Cheap and operationally simple.
- Good enough for early SaaS/on-prem deployments.
- Supports `FOR UPDATE SKIP LOCKED` worker dequeue patterns.

Exit criteria:

- Move to RabbitMQ/cloud queue when queue depth, throughput, retries, dead-letter handling, or multi-region requirements exceed PostgreSQL queue comfort.

## ADR-004: Audit Trail Is a Platform Capability

Decision: Compliance audit is a first-class module and repository, not ad hoc logging.

Reason:

- Logs are operational diagnostics.
- Audit events are compliance records.
- Audit events must be queryable by tenant, user, action, entity, and time.

Current coverage:

- Feature checks are audited when PostgreSQL persistence is enabled.

Required coverage:

- identity login/logout/failure.
- document view/download/upload/delete/version changes.
- annotation/redaction changes.
- workflow actions.
- user/role/admin changes.
- license import and entitlement changes.

## ADR-005: Keycloak Is the Identity Broker

Decision: Contentverse validates Keycloak tokens. Keycloak integrates with AD, LDAP, Entra ID, SAML, and local users.

Reason:

- Contentverse avoids custom AD integrations.
- Customers can use existing enterprise identity.
- SaaS and on-prem share the same application identity model.

## ADR-006: Unified Viewer With Capability-Based Provider Routing

Decision (revised): Contentverse presents one product-owned document experience backed by a centralized format registry. Syncfusion is the primary commercial document SDK. Browser-native and explicitly installed specialized handlers cover formats outside Syncfusion.

Provider strengths:

- Syncfusion supplies PDF viewing plus Word and spreadsheet viewing/editing.
- Browser handlers supply safe native image, text, and video preview.
- Specialized adapters may be deployed for scanned images, MSG, DjVu, CAD, or other formats with distinct dependencies.
- Presentation formats are retained as download-only until an approved editable presentation adapter exists.

Routing rules:

- Users select Contentverse features, not a vendor viewer.
- The application-owned catalog defines file families, handlers, and maximum platform capabilities.
- Tenant and room policies may restrict those capabilities but cannot create handlers or enable unsupported actions.
- Routing intersects format support, user permission, paid entitlement, policy, and handler availability.
- Unknown and unsupported formats remain securely storable, downloadable, and versionable.
- Security-sensitive operations fail closed when no approved handler exists.

Annotation boundary:

- Contentverse owns a canonical, versioned annotation model.
- Provider adapters translate between the canonical model and SDK-specific annotation data.
- Provider-only fields are retained as namespaced provider metadata so round trips do not silently lose information.
- Legacy LEADTOOLS XML remains readable during migration, but new domain and API code must not depend directly on vendor XML types.

Licensing boundary:

- Customer entitlements name product capabilities such as document viewing, annotation, unlockable redaction, Office editing, OCR, comparison, split, print, and export.
- Customer licenses do not expose SDK/provider names as feature names.
- Provider SDK license availability is operational configuration and is validated independently from customer entitlements.

Performance and continuity:

- Preserve page, zoom, rotation, selection, document version, and unsaved-state rules across document operations.
- Prefer server-side adapters for conversion, extraction, and format-specific processing while keeping the web shell provider-neutral.
- Cache generated renditions by immutable source/version and processing profile.
- Store annotations separately so an annotation save does not rewrite the document binary.

Compliance:

- Audit the requested capability, selected provider and version, routing reason, fallback, document version, annotation revision, and operation result.
- Redaction states are draft, applied, burned, and verified. Burn and verification operate on a new immutable output; the original is never overwritten.

## ADR-007: Central Platform Configuration With Scoped Overrides

Decision: Store shared customer configuration in the PostgreSQL platform database, not room databases, registry entries, or property files.

Resolution order:

1. Room override.
2. Tenant override.
3. Deployment override.
4. Product default from the configuration definition.

Operational rules:

- A room belongs to one tenant and deployment.
- Shared-database rooms contain no connection details.
- Dedicated rooms store database metadata plus a secret reference, never a password.
- SMTP profiles are tenant-owned and can be assigned to a room; otherwise the tenant default applies.
- Configuration and SMTP updates use optimistic versions.
- Administrative writes and history reads are audited.
- The local in-process cache has a 30-second maximum lifetime and is explicitly invalidated after local writes.
- PostgreSQL emits `contentverse_configuration_changed`; API and notification-worker listeners invalidate per-tenant caches across processes, with TTL as a reconnect fallback.

## ADR-008: PostgreSQL Email Outbox Before External Messaging

Decision: Queue email in PostgreSQL and deliver it from `Contentverse.Worker.Notification`.

Reason:

- API requests do not block on SMTP latency or failure.
- `FOR UPDATE SKIP LOCKED` supports multiple workers without duplicate claims.
- Idempotency keys prevent duplicate user submissions.
- Leases recover processing jobs after worker crashes.
- Transient failures retry with bounded exponential delay; permanent or exhausted failures dead-letter.
- The queue contract can move to RabbitMQ or a cloud service when measured throughput requires it.

Security:

- SMTP passwords are resolved from secret providers at delivery time and are never copied into the outbox or audit trail.
- Audit metadata excludes recipients, subject, and body.
- Outbox retention and database encryption-at-rest must be configured because message content can be sensitive.

## ADR-009: Product Plans, Access Profiles, and Server-Enforced Seats

Decision: Contentverse uses a small customer-facing plan catalog, tenant access profiles mapped from Keycloak groups, and server-enforced named or concurrent seat pools.

Rules:

- SaaS uses named Member and Viewer users plus optional feature packs and usage allowances.
- On-premises supports Professional Named, Enterprise Named, and Enterprise Concurrent pools plus optional feature packs.
- Keycloak and customer-directory groups choose an access profile; they do not create entitlements.
- The SaaS control plane or signed on-premises license is the authority. PostgreSQL is a projection and operational state store.
- Named assignment and concurrent acquisition lock the seat pool before checking capacity.
- Protected operations require identity, membership, permission, entitlement, seat, feature flag, resource policy, and usage checks.
- Administrative configuration does not consume a document seat; document access and processing do.
- Every assignment, lease transition, entitlement change, and denial is auditable.

Reason:

- It preserves recognizable legacy Contentverse licensing for on-premises customers.
- It gives SaaS customers a direct signup path without concurrent-license administration.
- It lets customers reuse AD/LDAP/Entra groups through Keycloak without trusting directory administrators to grant unpaid capabilities.
- It supports mixed user populations without exposing the internal feature catalog as a complicated price list.

## ADR-010: One Codebase With Server-Controlled Deployment Profiles

Decision: Contentverse uses one codebase with a required server-side `Deployment:Mode` value of `Saas` or `OnPremises`.

Rules:

- Deployment mode is an enum and is selected during SaaS provisioning or on-premises installation.
- Environment configuration is authoritative; public web configuration, browser headers, local storage, and query parameters are not trusted sources.
- The configured mode must match the tenant record and the active entitlement or license document.
- A mismatch fails closed for document operations while preserving authorized recovery administration.
- Workspace bootstrap returns the validated mode plus server-calculated UI capabilities.
- SaaS presents Plan, Members, Invitations, and Billing without exposing seat-pool or license-file terminology.
- On-premises presents license import, Keycloak directory mappings, access profiles, named assignments, concurrent utilization, and diagnostics.
- Keycloak, tenant isolation, entitlements, permissions, feature flags, auditing, and document authorization remain shared.
- Deployment-specific workflows are implemented behind services, not duplicated across controllers or spread through UI conditionals.
- Tenant administration is document-seat exempt, and the final active tenant administrator cannot be removed.

Reason:

- A single product remains testable and migration-friendly while supporting two different customer experiences.
- Server authority prevents a browser or database-only change from switching commercial behavior.
- Capability-based bootstrap data keeps the web client simple without making it an authorization boundary.
- Explicit deployment services avoid long-term divergence between SaaS and on-premises implementations.

## ADR-011: Preserve Legacy Business Intent, Modernize The Implementation

Decision: Legacy Contentverse is treated as evidence for proven domain behavior,
customer workflows, migration requirements, and compatibility—not as the target
architecture for Contentverse Next.

Rules:

- Inspect the legacy implementation and real data formats before replacing a
  core capability.
- Preserve valuable business rules and recognizable user outcomes unless the
  product owner deliberately changes them.
- Reassess every migrated capability for current security, tenant isolation,
  audit, concurrency, accessibility, scalability, and maintainability needs.
- Replace obsolete implementation techniques with modular, tested,
  provider-neutral contracts.
- Keep legacy formats, SDK types, database layouts, and protocols behind
  compatibility adapters; they must not become new public or domain contracts.
- Record intentional behavior changes and migration consequences.

Reason:

- Contentverse has accumulated valuable document-management knowledge since
  1999, but its original technical constraints are not appropriate defaults for
  a modern SaaS and on-premises product.
- Preserving intent while modernizing implementation reduces customer
  disruption without carrying decades of architectural debt into the new code.
