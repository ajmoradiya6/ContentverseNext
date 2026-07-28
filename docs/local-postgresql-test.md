# Local PostgreSQL Test

This machine currently needs PostgreSQL or Docker installed before the DB-backed flow can run.

## Option A: Docker

Install Docker, then:

```powershell
cd ContentverseNext\ops\postgresql
docker compose up -d
```

Run migrations:

```powershell
dotnet run --project ContentverseNext\src\Contentverse.DatabaseMigrator -- `
  --connection "Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password"
```

Start API with PostgreSQL persistence:

```powershell
$env:ASPNETCORE_ENVIRONMENT="PostgreSql"
dotnet run --project ContentverseNext\src\Contentverse.Api --urls http://localhost:5038
```

Import the development license:

The local API launcher sets `Deployment__Mode=OnPremises`. Direct API starts use the `Deployment:Mode` value in `src/Contentverse.Api/appsettings.json`.

```powershell
$license = Get-Content ContentverseNext\licenses\local-development.license.json -Raw
Invoke-RestMethod `
  -Method Post `
  -Uri http://localhost:5038/admin/license/import `
  -ContentType "application/json" `
  -Headers @{
    'X-Contentverse-Tenant-Id'='contentverse-internal'
  } `
  -Body $license | ConvertTo-Json -Depth 8
```

Verify DB-backed entitlement:

```powershell
Invoke-RestMethod `
  -Uri http://localhost:5038/features/repository.documents/status `
  -Headers @{
    'X-Contentverse-Tenant-Id'='contentverse-internal'
  } | ConvertTo-Json -Depth 8
```

Expected result:

```json
{
  "featureName": "repository.documents",
  "isEnabled": true
}
```

## Option B: Existing PostgreSQL

Create database and user manually, then use the same migrator/API commands with your connection string.

## Notes

- `appsettings.PostgreSql.json` switches persistence to PostgreSQL.
- Development and production modes both use Keycloak and require Bearer tokens.
