# PostgreSQL Persistence

ContentverseNext now has repository interfaces and PostgreSQL implementations for the platform foundation.

## Current Persistence Contracts

- `ITenantRepository`
- `ITenantEntitlementRepository`
- `IAuditTrail`
- `IDocumentRepository`
- `IDocumentJobQueue`
- `IObjectStorage`
- `IEmailNotificationQueue`

## PostgreSQL Implementations

Project:

```text
src/Contentverse.Infrastructure.PostgreSql
```

Implemented:

- `PostgreSqlTenantRepository`
- `PostgreSqlTenantEntitlementRepository`
- `PostgreSqlLicenseVerifier`
- `PostgreSqlAuditTrail`
- `PostgreSqlDocumentRepository`
- `PostgreSqlDocumentJobQueue`
- `PostgreSqlLicenseImportService`
- `PostgreSqlEmailNotificationQueue`
- `PostgreSqlConfigurationChangeSubscription`
- `PostgreSqlSecretValueResolver`

## Enable PostgreSQL

Set:

```json
{
  "Persistence": {
    "Provider": "PostgreSql"
  },
  "ConnectionStrings": {
    "Contentverse": "Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password"
  }
}
```

When PostgreSQL is enabled, feature entitlement checks come from `tenant_entitlements` instead of the local unsigned JSON license file.

## Audit Trail

Compliance audit events are written to `audit_events`.

Current API auditing:

- feature checks.
- license import.
- deployment, room, configuration, SMTP profile, and secret-reference administration.
- email notification queue, delivery, and failure outcomes.

Required future audit coverage:

- login success/failure.
- document open/view/download.
- document upload/delete/version change.
- annotation create/update/delete.
- redaction.
- workflow route/approve/reject.
- license import.
- admin user/role changes.
- integration configuration changes.

## Queue

`document_processing_jobs` is a PostgreSQL-backed queue starter.

`email_notification_jobs` is the durable notification outbox. It supports idempotent enqueue, leased dequeue with crash recovery, delayed retry, bounded attempts, and dead-letter status.

This is cost-effective for early deployments. Later it can be replaced with RabbitMQ or a cloud queue through `IDocumentJobQueue` without changing domain code.
