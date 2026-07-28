# Database Migrator

`Contentverse.DatabaseMigrator` applies PostgreSQL SQL migrations in order.

It creates this ledger table:

```text
schema_migrations
```

Each applied migration records:

- migration id.
- SHA-256 checksum.
- applied timestamp.

If an already-applied migration file is edited later, the migrator stops with a checksum mismatch. Create a new migration instead of changing old applied migrations.

## Run

From the repo root:

```powershell
dotnet run --project ContentverseNext\src\Contentverse.DatabaseMigrator -- `
  --connection "Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password"
```

Or use an environment variable:

```powershell
$env:CONTENTVERSE_DB_CONNECTION="Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password"
dotnet run --project ContentverseNext\src\Contentverse.DatabaseMigrator
```

Optional custom migration path:

```powershell
dotnet run --project ContentverseNext\src\Contentverse.DatabaseMigrator -- `
  --connection "Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password" `
  --migrations ContentverseNext\database\migrations
```

## Why This Exists

For SaaS:

```text
deployment pipeline -> migrator -> deploy services
```

For on-prem:

```text
installer/upgrade -> migrator -> start services
```

This prevents customers or developers from manually applying SQL in the wrong order.
