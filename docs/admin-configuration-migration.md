# Admin Configuration Migration

Migrations `0005` and `0006` provide the database-owned replacement for legacy `CVWeb.properties` administration settings and manual identity-provider SQL.

## Identity providers

Provider IDs are unique within a tenant, not globally. This allows every SaaS tenant to use familiar IDs such as `keycloak` or `entra` without collisions. External user identity links carry `tenant_id` and reference the tenant/provider pair.

TenantAdmin routes:

- `GET /admin/identity-providers`
- `PUT /admin/identity-providers/{providerId}`
- `GET /admin/identity-providers/{providerId}/history`

Updates require `expectedVersion`; use `0` when creating a provider. Disable a provider with `isEnabled: false` instead of deleting identity history. Metadata may contain claim, group and directory mapping information, but credential-shaped fields are rejected. Client credentials are represented only by `clientSecretReference`.

## Configuration catalog

The catalog includes typed definitions for document behavior, OCR, PDF processing, viewer routing, security, signatures, redaction, WOPI, worker endpoints, object storage, notifications and search limits.

TenantAdmin routes:

- `GET /admin/configuration` lists definitions and validation rules.
- `GET /admin/configuration/{settingKey}` resolves an effective value.
- `PUT /admin/configuration/{settingKey}` creates or updates an override.
- `DELETE /admin/configuration/{settingKey}` resets an exact override.
- `GET /admin/configuration/{settingKey}/history` returns append-only history.

Reset exposes the next room, tenant, deployment or product default. PostgreSQL notifications invalidate API and worker caches after inserts, updates and resets.

## Legacy importer

The importer reads Java `.properties` syntax, including escaped separators, Unicode and continued lines. It has an explicit mapping catalog; unknown keys are reported instead of being activated automatically.

Dry-run is the default:

```powershell
dotnet run --project tools/migration/Contentverse.LegacyConfigurationImporter -- `
  --file "C:\path\CVWeb.properties" `
  --tenant contentverse-internal `
  --scope Tenant `
  --actor migration-operator
```

Apply after reviewing the report:

```powershell
dotnet run --project tools/migration/Contentverse.LegacyConfigurationImporter -- `
  --file "C:\path\CVWeb.properties" `
  --tenant contentverse-internal `
  --scope Tenant `
  --actor migration-operator `
  --apply `
  --connection $env:CONTENTVERSE_DB_CONNECTION `
  --report "C:\path\tenant-import-report.json"
```

Use `--scope Deployment --deployment {deploymentId}` for service endpoints and storage settings. Use `--scope Room --room {roomUuid}` only for intentional room overrides.

Importer outcomes:

- `Applied`: an exact-scope override was written with configuration history.
- `Unchanged`: the exact-scope value already matches; no write occurred.
- `SecretReferenceRequired`: a credential was excluded and must be migrated to a secret provider.
- `ScopeNotAllowed`: rerun at the appropriate scope if the setting is still required.
- `Skipped`: no approved mapping exists; review before adding a typed definition.
- `Failed` or `Invalid`: validation or persistence rejected the setting.

Each apply run appends one compliance event without legacy values or credentials. The importer never creates arbitrary configuration definitions.
