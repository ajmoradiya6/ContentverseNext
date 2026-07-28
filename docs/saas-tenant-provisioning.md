# SaaS Tenant Provisioning

## Boundary

`Contentverse.SaasProvisioner` is the first protected control-plane adapter. It is an operator CLI today and calls the same `ISaasTenantProvisioner` contract that checkout and verified billing webhooks can call later.

It is not a customer-facing endpoint. PostgreSQL credentials remain outside the browser, and tenant administrators cannot use the Plan and Members UI to increase purchased capacity or add commercial features.

## Atomic Provisioning

One serializable PostgreSQL transaction creates:

- the SaaS tenant and deployment;
- an optional shared-database Main Room;
- the tenant's Keycloak provider record;
- the canonical initial owner matched by verified email;
- seat-exempt Tenant Administrator system profile;
- Member and Viewer system profiles;
- product-plan and tenant feature entitlements from `SaasControlPlane`;
- the SaaS subscription projection and purchased user capacity;
- Member and Viewer role mappings;
- the initial active owner membership;
- an audited `saas.tenant.provisioned` event;
- the provisioning idempotency record.

No Keycloak password is stored in Contentverse. The owner signs in through Keycloak using the same verified email supplied to the provisioner. The first login links the Keycloak subject to the pre-provisioned canonical user.

## Idempotency

Provisioning takes transaction-scoped advisory locks for the tenant and plan.

- Repeating an identical request returns the original identifiers and makes no changes.
- Reusing the tenant ID with different plan, capacity, owner, identity, feature, or room settings is rejected.
- Reusing a global plan code with a different name, deployment scope, or feature set is rejected.
- A pre-existing tenant that has no matching provisioning operation is never adopted silently.

Migration `0012_saas_provisioning_operations_postgresql.sql` stores the request fingerprint and resulting identifiers.

## Validate A Request

This validates arguments without connecting to PostgreSQL:

```powershell
dotnet run --project tools\provisioning\Contentverse.SaasProvisioner `
  -- --validate-only `
  --connection "Host=localhost;Database=contentverse;Username=contentverse;Password=not-used" `
  --tenant-id customer-a `
  --tenant-name "Customer A" `
  --owner-email owner@example.com `
  --owner-name "Customer Owner" `
  --seats 15 `
  --keycloak-authority http://localhost:8080/realms/contentverse `
  --keycloak-client-id contentverse-web
```

## Provision A Local SaaS Tenant

1. In Keycloak, set the owner's email and enable **Email verified**.
2. Apply database migrations.
3. Set connection and Keycloak values outside the command history.
4. Run the provisioner with the exact verified owner email.

```powershell
$env:CONTENTVERSE_DB_CONNECTION = "Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password"
$env:CONTENTVERSE_KEYCLOAK_AUTHORITY = "http://localhost:8080/realms/contentverse"
$env:CONTENTVERSE_KEYCLOAK_CLIENT_ID = "contentverse-web"

dotnet run --project tools\provisioning\Contentverse.SaasProvisioner `
  -- --tenant-id customer-a `
  --tenant-name "Customer A" `
  --owner-email owner@example.com `
  --owner-name "Customer Owner" `
  --seats 15 `
  --owner-content-role None `
  --feature repository.documents
```

`--owner-content-role None` creates the required seat-exempt administrator. Use `Member` or `Viewer` only when the owner should also consume a paid content-user seat.

Additional licensed feature codes can be repeated:

```powershell
--feature viewer.annotations `
--feature viewer.redaction `
--feature viewer.print
```

Run `--help` for every option. The tool never creates Keycloak credentials and never prints the PostgreSQL connection string.

## Running The SaaS Application

The API deployment profile must be SaaS:

```powershell
$env:Deployment__Mode = "Saas"
dotnet run --project src\Contentverse.Api --launch-profile http
```

The server validates that the selected tenant also has `deployment_mode = 'Saas'`. The existing on-premises tenant will be rejected while this API process runs in SaaS mode.

For local testing, either temporarily run the API on the existing port `5038` after stopping the on-premises API, or start a separate API port and update the Vite proxy target. Do not run SaaS and on-premises API processes against the same public port.

## Future Checkout Integration

The commercial control plane will call `ISaasTenantProvisioner` only after a verified signup or successful checkout decision. Billing webhook processing still needs:

- provider signature verification;
- idempotency keys and event persistence;
- subscription status/capacity updates;
- reconciliation jobs;
- grace-period policy;
- customer billing portal integration.

Those workflows update control-plane-owned subscription data; they do not expose commercial writes to tenant administrators.
