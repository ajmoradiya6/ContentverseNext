# Cost-Effective Stack

## Short Recommendation

For cheap Linux hosting and lowest license cost, do not make SQL Server the default database for the new product.

Recommended default stack:

- Backend: `.NET 10 LTS` / ASP.NET Core.
- Frontend: `React + TypeScript`.
- Primary database: `PostgreSQL`.
- Cache/session/rate limit: `Valkey`.
- Search: start with PostgreSQL full-text search; add `OpenSearch` only when needed.
- Queue/background jobs: start with PostgreSQL-backed jobs or RabbitMQ; add Kafka only if scale requires it.
- Object/document storage: S3-compatible storage; for on-prem use MinIO only after license review, or filesystem/S3-compatible alternatives.
- Identity/SSO: `Keycloak` for enterprise identity, or ASP.NET Core Identity for a simpler first version.
- Deployment: Docker Compose for small/on-prem installs; Kubernetes only for larger SaaS scale.
- Observability: OpenTelemetry + Prometheus + Grafana + Loki.

This keeps licensing cost close to zero. The real cost becomes server CPU, RAM, disk, backup storage, monitoring, and engineering time.

## Database Choice

### Best Default: PostgreSQL

Use PostgreSQL for the new SaaS/on-prem product.

Why:

- Free and open source with a permissive license.
- Runs well on Linux.
- Strong JSON, full-text search, partitioning, indexing, extensions, row-level security, and multi-tenant patterns.
- Excellent support in .NET through Npgsql and Entity Framework Core.
- Easier to host cheaply than SQL Server.

Recommended use:

- New product schema.
- Feature flag tables.
- Tenant/account/license metadata.
- Workflow and audit tables.
- Document metadata.
- Search-light workloads using full-text search.

### Keep SQL Server Compatibility

Keep SQL Server support where needed for existing customers and migration.

SQL Server Express is free and can be used for small production workloads, but it has hard limits. SQL Server Express is not a good default for SaaS because of database size, memory, CPU, and operational limits.

Use SQL Server only for:

- Existing customer deployments.
- Legacy bridge/migration mode.
- Customers who specifically require SQL Server.

### MariaDB/MySQL

MariaDB is also free/open source and cheap to host, but PostgreSQL is a better default for this product because of stronger relational + JSON + full-text + row-level-security capabilities.

## Cost Tiers

### Cheapest Start

One Linux VM:

- ASP.NET Core API.
- React static files served by Nginx or the API.
- PostgreSQL on the same VM.
- Local disk/object storage.
- Background worker process.
- Caddy or Nginx reverse proxy with Let's Encrypt.

Use only for dev, demo, pilot, or very small customers.

### Practical Small Production

Two or three small Linux VMs:

- App VM.
- PostgreSQL VM.
- Storage/worker VM.

Add automated backups, monitoring, and restore testing.

### SaaS Growth

Split only when needed:

- Managed PostgreSQL if budget allows.
- Object storage service or S3-compatible storage.
- Worker pool.
- OpenSearch for heavy search.
- Kubernetes only when there are enough services/customers to justify it.

## Free/Cheap Enterprise Components

| Need | Recommended low-cost option | Notes |
|---|---|---|
| Backend API | .NET / ASP.NET Core | Free, fast, Linux-friendly. |
| Frontend | React + TypeScript | Free, widely supported. |
| Database | PostgreSQL | Best default. |
| Existing DB compatibility | SQL Server Express / Standard optional | Express is free but limited. |
| Identity/SSO | Keycloak | Free enterprise IAM with OIDC/SAML/LDAP. |
| Cache | Valkey | Open Redis-compatible cache. |
| Search | PostgreSQL FTS first, OpenSearch later | Avoid OpenSearch cost until needed. |
| Queue | PostgreSQL jobs first, RabbitMQ later | Keep simple initially. |
| Object storage | Filesystem first, S3-compatible abstraction | Avoid locking to one storage provider. |
| Reverse proxy | Nginx or Caddy | Caddy simplifies HTTPS. |
| Logs | Loki or file logs first | Add central logs as deployments grow. |
| Metrics | Prometheus + Grafana | Free, standard. |
| Tracing | OpenTelemetry | Vendor-neutral. |
| CI | GitHub Actions/GitLab CI/self-hosted runner | Start with free tier/self-hosted. |
| Containers | Docker/Podman | Keep deployment repeatable. |

## Where Not To Over-Spend Early

- Do not start with Kubernetes for the first rebuild unless deployment scale already requires it.
- Do not use Kafka unless RabbitMQ/PostgreSQL-backed jobs are insufficient.
- Do not use OpenSearch on day one if PostgreSQL full-text search is enough.
- Do not buy SQL Server for the new core unless a paying customer requires it.
- Do not use paid feature-flag SaaS initially; build an OpenFeature-compatible provider backed by PostgreSQL.
- Do not use paid identity SaaS initially; Keycloak or ASP.NET Core Identity can cover most needs.

## Paid Items That May Still Remain

Some costs may remain because of the document-management product domain:

- Syncfusion, LEADTOOLS, Aspose, OCR, PDF, Office document libraries.
- Windows-only document conversion dependencies if any existing library requires Windows.
- Large storage and backup volume.
- Email/SMS provider.
- Antivirus/scanning engine.
- Code signing certificate.
- Support and monitoring.

These should be reviewed separately. Commercial document libraries may cost more than the database.

## Architecture Rule

Design the code so expensive components are replaceable:

- `IDocumentStorage` for filesystem/S3/Azure Blob.
- `ISearchIndex` for PostgreSQL/OpenSearch.
- `IQueue` for PostgreSQL jobs/RabbitMQ/cloud queue.
- `IFeatureFlagProvider` for local DB/Unleash/LaunchDarkly.
- `ILicenseVerifier` for SaaS control-plane/on-prem signed license.
- `IDatabaseProvider` where SQL Server compatibility is required.

This lets the same product run cheap for small customers and scale up for enterprise customers.

## Enterprise Migration Friendliness

The zero-license stack is enterprise-migration friendly if the product is designed with replaceable infrastructure from day one.

Recommended migration paths:

| Start cheap | Later enterprise option | Migration difficulty if abstracted early |
|---|---|---|
| PostgreSQL self-hosted | Managed PostgreSQL, AlloyDB, Aurora PostgreSQL, EnterpriseDB | Low |
| PostgreSQL only | SQL Server optional customer deployment | Medium, because SQL dialect and migrations must be tested |
| PostgreSQL full-text search | OpenSearch / Elasticsearch-compatible service | Medium |
| Local filesystem storage | S3, Azure Blob, MinIO, enterprise NAS | Low |
| PostgreSQL-backed jobs | RabbitMQ, cloud queue, Kafka | Medium |
| ASP.NET Core Identity | Keycloak, Auth0, Entra ID, Okta | Medium |
| Local feature flag provider | Unleash, LaunchDarkly, cloud config service | Low if OpenFeature is used |
| Docker Compose | Kubernetes / OpenShift | Medium |
| File logs | Loki, ELK/OpenSearch, Datadog, Splunk | Low if structured logs are used |
| Self-hosted PostgreSQL backups | Managed backups/PITR/replication | Low to medium |

Rules that keep migration easy:

- Keep business logic away from database-specific SQL.
- Use migrations for every schema change.
- Test against PostgreSQL now and keep SQL Server compatibility only where required.
- Store documents through `IDocumentStorage`, never through raw local paths in domain code.
- Put search behind `ISearchIndex`.
- Put queues behind `IQueue`.
- Put feature flags behind OpenFeature-style APIs.
- Put paid feature checks behind `ILicenseVerifier`, not direct DB reads.
- Use OpenTelemetry so monitoring can move from free tools to paid enterprise tools.
- Package services as containers even if first deployment uses Docker Compose.

Avoid these lock-ins:

- PostgreSQL-specific stored procedures for core business behavior.
- Raw SQL scattered across controllers/services.
- Hard-coded filesystem paths.
- Direct dependency on one cloud provider's SDK in domain logic.
- Feature checks implemented differently in UI, API, and workers.
- Background jobs that cannot be retried or replayed.

The best strategy is not to avoid enterprise tools forever. It is to start cheap, then replace infrastructure one piece at a time when customer count, uptime requirements, or compliance demands justify the cost.

## Source Notes

- Microsoft says SQL Server Express is free and intended for desktop, web, and small server applications, but SQL Server Express has scale limits including 10 GB max relational database size in SQL Server 2022 docs.
- PostgreSQL is released under a liberal open-source license and grants use, copy, modify, and distribution without fee.
- MariaDB Server states it remains free and open-source software licensed under GPLv2.
- .NET is free and open source with no licensing costs.
- Keycloak is open-source identity and access management with OIDC, OAuth 2.0, SAML, LDAP/AD federation, and admin UI.
