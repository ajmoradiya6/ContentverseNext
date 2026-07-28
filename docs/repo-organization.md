# Repo Organization

## Proposed Layout

```
ContentverseNext/
  docs/
  src/
    Contentverse.Platform/
    Contentverse.Api/
    Contentverse.Web/
    Contentverse.Identity/
    Contentverse.Tenant/
    Contentverse.Licensing/
    Contentverse.Repository/
    Contentverse.ViewerAnnotation/
    Contentverse.Workflow/
    Contentverse.Ingestion/
    Contentverse.Search/
    Contentverse.Integrations/
    Contentverse.DocumentWorkers/
    Contentverse.LegacyBridge/
    Contentverse.Tests/
  database/
    migrations/
    seeds/
  ops/
    docker/
    kubernetes/
    windows-service/
    onprem-installer/
    terraform/
  tools/
    migration/
    diagnostics/
```

## Rules

- Source code only belongs under `src`.
- Generated files do not belong in source control.
- One shared build system per stack.
- Each module owns its domain models and persistence mappings.
- Cross-module communication goes through interfaces/events, not direct table access.
- No service should depend on raw local paths supplied by users.
- No feature entitlement should be controlled by application DB rows alone.
- Every public API has OpenAPI documentation.
- Every background job has retry, idempotency, dead-letter, and audit behavior.

## Suggested Solution Structure

For .NET:

```
ContentverseNext.sln
Directory.Build.props
Directory.Packages.props
src/Contentverse.Api
src/Contentverse.Platform
src/Contentverse.Modules.*
src/Contentverse.Workers.*
tests/Contentverse.Tests.*
```

Use central package management to prevent the current mixed package-version problem.

## Branching

Use trunk-based development with short-lived feature branches.

Recommended branch types:

- `feature/*`
- `fix/*`
- `migration/*`
- `release/*`

## CI Quality Gates

Minimum required gates:

- compile all projects.
- unit tests.
- integration tests using disposable DB.
- API contract tests.
- formatting/lint checks.
- dependency vulnerability scan.
- container image scan.
- license compliance check.
