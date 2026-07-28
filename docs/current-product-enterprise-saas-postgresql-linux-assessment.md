# Current Product Enterprise, SaaS, PostgreSQL, and Linux Assessment

Date: 2026-07-15

This assessment reviews the existing Contentverse codebase in `Hotfix7_branch_1.3.0` for enterprise readiness, SaaS readiness, PostgreSQL readiness, Linux friendliness, and on-prem compatibility.

## Executive Summary

The current product is strong in core document-management capability, but it is not currently SaaS-ready or Linux-first. It is primarily an on-prem, Windows-oriented product with SQL Server/Oracle assumptions spread across the Java core, CVWeb, Word/Excel services, and document processing services.

The right direction is not a direct lift-and-shift. We should preserve the core domain concepts and workflows, then rebuild them behind clean platform contracts in `ContentverseNext`:

- Tenant catalog and tenant context as first-class platform concepts.
- PostgreSQL as the primary application database.
- Keycloak as identity broker for AD, LDAP, Entra ID, SAML, and local users.
- Object storage abstraction instead of server-local document paths.
- Job queue and worker model for PDF, Office, OCR, text extraction, batch scanning, and conversion.
- License and feature entitlement controlled by signed license/control-plane records, not editable feature names.
- Audit trail as a platform service, not optional logging.
- Linux/container hosting as the default runtime target.

## Current Architecture Shape

The repository currently contains several independently deployable components:

- `CVWeb` - Java web application.
- `ContentverseCore` - Java server/core code.
- `document-service` - .NET document viewer/conversion service using LEADTOOLS and related libraries.
- `WordService` - .NET Word editing/collaboration service using Syncfusion.
- `ExcelService` - .NET Excel editing/collaboration service using Syncfusion.
- `PdfService` - .NET PDF viewer service using Syncfusion.
- `TextExtractor` - .NET OCR/text extraction service.
- `PDFUtility` - Python PDF/DJVU utility.
- `CV_Batch_Scanning` and `CV_FileManager` - .NET services.

This is already partly service-oriented, but the services still share assumptions through database procedures, room/database connection names, Windows paths, and direct service URLs.

## Main Blockers For SaaS

### 1. Tenant Model Is Not Centralized

Current behavior is closer to room/database routing than a SaaS tenant platform.

Examples:

- `CVWeb/src/main/java/com/computhink/service/MultiTenantConnectionProviderImpl.java` dynamically creates Hikari pools per room/database.
- Tenant selection depends on `roomName`, `dbDetails`, and global static maps such as `CVConstaint.sharedDataSource`.
- Word and Excel collaboration services pass `roomName` and `dbConnectionName` through SignalR/controller code.

This can work on-prem, but SaaS needs a platform-owned tenant catalog:

- `tenants`
- `tenant_domains`
- `tenant_database_bindings`
- `tenant_storage_bindings`
- `tenant_identity_providers`
- `tenant_entitlements`
- `tenant_limits`

Each request must resolve tenant context from trusted inputs such as hostname, JWT claim, API key, or signed service token. It should not depend on client-supplied room names alone.

### 2. Database Access Is SQL Server/Oracle Oriented

SQL Server is embedded in multiple layers:

- `CVWeb/src/main/resources/spring.properties` uses `com.microsoft.sqlserver.jdbc.SQLServerDriver` and SQL Server JDBC URLs.
- `CVWeb/src/main/java/com/computhink/service/MultiTenantConnectionProviderImpl.java` builds SQL Server JDBC URLs directly.
- `ContentverseCore/Build/Source/Java/Server/com/computhink/database/DatabaseEngineProfile.java` has SQL Server/Oracle/MySQL support but no PostgreSQL profile.
- `WordService/src/DatabaseHelper.cs` and `ExcelService/DatabaseHelper.cs` support SQL Server and Oracle stored procedure execution only.
- Several appsettings files include SQL Server connection strings and `sa` credentials.

For PostgreSQL friendliness, the new platform should not call database-specific stored procedures directly from UI services. It should use typed repositories and application services over PostgreSQL, with migrations managed through versioned SQL.

### 3. Stored Procedure Coupling

The Word and Excel services call stored procedures through `CommandType.StoredProcedure`. This is a major migration cost because SQL Server stored procedures do not move cleanly to PostgreSQL without rewriting.

Recommended strategy:

- Do not port all stored procedures one-for-one.
- Identify procedures by business capability.
- Rebuild those capabilities as application services/repositories.
- Use PostgreSQL functions only for small, data-local operations where they are clearly useful.
- Keep the database primarily relational and migration-controlled.

### 4. Windows Runtime Assumptions

Several services contain Windows-only assumptions:

- `WordService/src/Program.cs` writes logs to `C:\Program Files\Apache Software Foundation\Tomcat 9.0\logs`.
- `ExcelService/Program.cs` writes logs to the same Windows path and references a Windows PFX path in commented HTTPS setup.
- Both Word and Excel use `.UseWindowsService()`.
- `PDFUtility/service.py` and `PDFUtility/exec.bat` use `C:\Program Files\Python312\...` and `C:\temp`.
- `document-service/appsettings.json` contains absolute `D:\...` paths for deployment location, LEADTOOLS DLL directory, and license files.
- `ContentverseCore` contains Windows registry/ODBC code such as `ODBCPreferences.java`.

For Linux friendliness:

- Replace absolute paths with configuration and mounted volumes.
- Use `Path.Combine` / `Path.Join`, never hard-coded slash style.
- Log to stdout/stderr by default; let containers/systemd/cloud collect logs.
- Use `UseWindowsService()` only conditionally, or move to generic worker hosting.
- Package native libraries per OS through container images.

### 5. Secrets Are In Source Files

Current configs contain database credentials, Azure client secrets, Syncfusion license registration, LEADTOOLS license paths, and service credentials.

This is not enterprise-ready.

Required target:

- No secrets in source-controlled appsettings.
- Use environment variables, Kubernetes secrets, Docker secrets, HashiCorp Vault, Azure Key Vault, or customer-provided on-prem secret stores.
- Provide `appsettings.example.json` only.
- Add secret scanning to CI.

### 6. CORS and Service Boundaries Are Too Open

`document-service/appsettings.json` has permissive CORS settings:

- `CORS.Origins: "*"`
- `CORS.Headers: "*"`
- `CORS.Methods: "*"`

SaaS must not expose internal document services openly. Internal worker/document services should be private network services. Public APIs should validate JWTs and tenant entitlements.

### 7. Feature Licensing Must Be Tamper Resistant

The current approach should not allow a customer to insert a feature row in the database and unlock paid functionality.

Target model:

- SaaS: entitlements come from a vendor control plane and are synchronized/signed.
- On-prem: entitlements come from a signed offline license document.
- Runtime checks must validate signature/trust level before allowing paid capabilities.
- DB rows are cache/projection only, not the source of trust.

The initial unsigned development license in `ContentverseNext` is acceptable only for local development.

## What We Should Preserve

The current product has valuable domain behavior that should not be lost:

- Rooms/repositories/cabinets/document hierarchy.
- Document viewer and annotation workflows.
- Office editing and collaboration concepts.
- PDF conversion, OCR, text extraction, preview generation.
- Batch scanning.
- File manager and document import/export flows.
- Existing customer database knowledge and migration paths.
- On-prem AD/LDAP customer identity expectations.

The revamp should preserve these as domain capabilities while replacing the platform foundations.

## Target SaaS And On-Prem Architecture

Recommended architecture:

- `Contentverse.Api` - public API/gateway for tenant-aware product operations.
- `Contentverse.Web` - modern frontend.
- `Contentverse.Identity` integration through Keycloak, not direct AD inside application code.
- `Contentverse.Repository` module - documents, folders, metadata, versions, retention.
- `Contentverse.Search` module - text index and query integration.
- `Contentverse.Workflow` module - routing, approvals, tasks.
- `Contentverse.Licensing` module - signed license/control-plane entitlement evaluation.
- `Contentverse.Audit` module - immutable audit events.
- Worker services:
  - document processing
  - PDF/rendering
  - Office conversion/editing integration
  - OCR/text extraction
  - batch scanning/import

Recommended deployment modes:

- SaaS: one shared platform database with tenant isolation, plus object storage and worker pools.
- Enterprise SaaS: optional dedicated database/schema/storage per large customer.
- On-prem: same services deployed through Docker Compose, Kubernetes, or systemd, with signed offline license.

## PostgreSQL Strategy

Use PostgreSQL as the primary new database.

Recommended tenant storage models:

- Phase 1: shared database, shared schema, every tenant-owned table has `tenant_id`.
- Phase 2: optional schema-per-tenant for large enterprise customers.
- Phase 3: optional database-per-tenant for strict isolation or regulated customers.

Use PostgreSQL features carefully:

- `uuid` primary keys.
- `jsonb` for flexible metadata only, not for core relational relationships.
- `timestamptz` for all timestamps.
- Row-level security can be added later, but application-level tenant enforcement must exist first.
- Use migration files as the source of truth.
- Avoid SQL Server-specific behavior such as `TOP`, `IDENTITY`, `GETDATE`, `NVARCHAR(MAX)`, `WITH (NOLOCK)`, temp table heavy procedures, and bracket quoting.

## SQL Server Migration Strategy

We can reuse a majority of the knowledge and data from SQL Server, but not the SQL Server-specific implementation directly.

Recommended approach:

1. Inventory SQL Server schema, tables, procedures, triggers, jobs, indexes, constraints.
2. Classify each table:
   - platform identity/config
   - tenant/repository
   - document metadata
   - document binary/path references
   - audit/history
   - workflow
   - temporary/cache
3. Create canonical PostgreSQL schema in `ContentverseNext/database/migrations`.
4. Build extraction scripts from SQL Server.
5. Transform into canonical import format.
6. Load into PostgreSQL using idempotent import jobs.
7. Verify row counts, referential integrity, document hash checks, and audit continuity.

Do not migrate all old stored procedures. Migrate the business behavior into services and tests.

## Linux-Friendly Technology Decisions

Recommended:

- .NET 9/10 LTS-era APIs for services and workers.
- PostgreSQL for application DB.
- Keycloak for identity brokerage.
- MinIO for low-cost object storage on-prem; S3-compatible storage for SaaS.
- Redis or PostgreSQL-backed queues initially; RabbitMQ/NATS later if throughput requires it.
- OpenTelemetry for traces/metrics/log correlation.
- Docker Compose for on-prem small installs; Kubernetes optional for larger deployments.
- Nginx/Caddy/Traefik as reverse proxy.

Document processing caution:

- LEADTOOLS, Syncfusion, Aspose, OCR, and Office conversion libraries must be validated on Linux containers before committing to full Linux support.
- If any required library is Windows-only for a feature, isolate it behind a worker boundary so the rest of the platform still runs on Linux.

## Enterprise Readiness Gaps

High priority:

- Secret management.
- Tenant isolation.
- Signed license enforcement.
- Centralized authorization.
- Audit trail on all sensitive operations.
- Immutable/deletable policy for compliance logs.
- Structured logging and correlation IDs.
- Health checks/readiness checks.
- Database migrations and rollback strategy.
- Backup and restore runbooks.
- Background job retries, dead-letter handling, and idempotency.
- Object storage abstraction and document integrity hashes.

Medium priority:

- Rate limiting per tenant.
- Per-tenant limits and quotas.
- Admin UI for tenant/license/feature state.
- Metrics dashboards.
- Disaster recovery testing.
- Upgrade and migration automation.

## Immediate Recommendations

1. Keep `ContentverseNext` as the new platform root.
2. Do not retrofit all current services directly.
3. Build the document repository flow first in the new platform:
   - tenant-aware document metadata
   - object storage abstraction
   - upload/download APIs
   - audit trail
   - worker job creation
4. Add a SQL Server schema inventory tool.
5. Add a PostgreSQL migration/import design for existing rooms/repositories/documents.
6. Build compatibility adapters only where needed to call old services during transition.
7. Move Word/Excel/PDF processing behind worker/service contracts.
8. Make Linux containers the default packaging target.
9. Keep on-prem as the same architecture with local PostgreSQL, local object storage, local Keycloak, and signed offline license.

## Bottom Line

The current application is enterprise on-prem oriented, but not yet enterprise SaaS-ready. It can be migrated in an enterprise-friendly way if we do not try to directly port all old code and stored procedures. The best path is to preserve the product domain and rebuild the platform foundation around PostgreSQL, tenant isolation, Keycloak, signed licensing, audit, object storage, and worker-based document processing.
