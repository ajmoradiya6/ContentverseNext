# Reference Insurance Sandbox

The Contentverse reference insurance sandbox is a separate connector option for development,
demonstrations, and acceptance testing. It is not embedded in the Insurance Claims solution pack,
does not represent an insurer system of record, and cannot move real money. The pack continues to
depend only on canonical capability names, so the same installed workflows can later bind to a
certified customer-built, partner-built, or vendor-native connector.

## Marketplace workflow

1. Install the **Insurance Claims** pack.
2. Create a dedicated non-human OAuth client and note its immutable token `sub`. For local Keycloak,
   the idempotent bootstrap described below creates the client and prints the subject. In pack
   configuration, enter that subject and select **Add reference sandbox**. This option is visible only where
   `ReferenceInsuranceSandbox:ProvisioningEnabled` is true.
3. Contentverse creates or refreshes an `insurance-reference-sandbox` connection with all eight
   canonical operations and the exact governed response mappings required by Pack 1.2.5.
4. Contentverse runs the in-process deterministic conformance suite, signs evidence bound to the
   dedicated connector subject and current connection version, then activates the adapter.
5. Marketplace compatible-connection discovery shows only connections whose operation mappings,
   certification, and synthetic or customer-approved financial-action state satisfy the slot.
6. Select the sandbox connection and finish the remaining role, signature-provider, and governed
   generation-template configuration.

Production deployments should leave provisioning disabled. A production Insurance Claims pack is
bound to a separately certified customer or vendor connector; no Workflow template changes are
required when that binding changes.

## Agent

`src/Contentverse.Reference.InsuranceSandboxAgent` is the reference implementation of the tenant
connector-agent protocol. It authenticates as a dedicated non-human identity, sends
`X-Contentverse-Tenant-Id`, claims only reference-sandbox jobs for that tenant, executes the
canonical operation locally, and completes the exact lease. It cannot claim another provider's
jobs and has no cross-tenant claim API.

### Local Keycloak identity bootstrap

After local Keycloak is running, initialize the dedicated service-account identity once:

```powershell
.\ops\keycloak\Initialize-LocalReferenceInsuranceSandboxIdentity.ps1
```

The script creates or reconciles the confidential client, service account, API audience, and
required identity claims. It requests a client-credentials token and fails unless the issued token
contains the expected audience, canonical `sub`, email, verified-email flag, and preferred username.
It prints the non-secret connector subject needed by Marketplace and writes the OAuth values to the
git-ignored local file
`.local\reference-insurance-sandbox-agent-secrets.json`. The script is idempotent; pass
`-RotateSecret` only when the local client secret must be replaced.

The credential file contains a live local client secret. Do not commit, share, or use it outside
the local development environment.

For a continuously running agent, configure OAuth client credentials through environment variables
or .NET user secrets, never in `appsettings.json`. The agent caches tokens only in memory, refreshes
before expiry, bounds token-response size, and retries authentication after a rejected token:

```powershell
$env:Contentverse__BaseUri = 'http://localhost:5038'
$env:Contentverse__TenantId = 'customer-a'
$env:Contentverse__OAuth__TokenEndpoint = 'http://localhost:8180/realms/contentverse/protocol/openid-connect/token'
$env:Contentverse__OAuth__ClientId = 'contentverse-reference-insurance-sandbox'
$env:Contentverse__OAuth__ClientSecret = '<dedicated-client-secret>'
dotnet run --project src\Contentverse.Reference.InsuranceSandboxAgent
```

A static access token remains available for a short local session:

```powershell
$env:Contentverse__BaseUri = 'http://localhost:5038'
$env:Contentverse__TenantId = 'customer-a'
$env:Contentverse__AccessToken = '<dedicated-connector-access-token>'
dotnet run --project src\Contentverse.Reference.InsuranceSandboxAgent
```

For a supervised local process, use the bounded start script. The token is inherited only by the
child process and is not written to the PID or log files:

```powershell
.\ops\local\Start-LocalReferenceInsuranceSandboxAgent.ps1 `
  -TenantId 'customer-a' `
  -AccessToken '<dedicated-connector-access-token>' `
  -Restart
```

The same launcher supports automatically refreshed OAuth client credentials:

```powershell
.\ops\local\Start-LocalReferenceInsuranceSandboxAgent.ps1 `
  -TenantId 'customer-a' `
  -TokenEndpoint 'http://localhost:8180/realms/contentverse/protocol/openid-connect/token' `
  -ClientId 'contentverse-reference-insurance-sandbox' `
  -ClientSecret '<dedicated-client-secret>' `
  -Restart
```

For the local identity created by the bootstrap, prefer the secret-file parameter so the client
secret is not included in the PowerShell command line:

```powershell
.\ops\local\Start-LocalReferenceInsuranceSandboxAgent.ps1 `
  -TenantId 'customer-a' `
  -OAuthSecretsPath '.\.local\reference-insurance-sandbox-agent-secrets.json' `
  -Restart
```

The access token's canonical `sub` must exactly equal the connector subject entered during
Marketplace provisioning. The administrator's subject is rejected, keeping configuration and job
execution identities separate. Operational deployments should supervise the agent as an ordinary
worker service.

## Synthetic behavior

The adapter implements:

- policy lookup and coverage validation;
- duplicate-claim lookup and claim financials;
- idempotent claim creation and status update;
- idempotent synthetic payment submission and payment-status lookup.

Identifiers, timestamps, amounts, and statuses are deterministic and contain no personal data.
The synthetic financial activation reference is
`REFERENCE-SANDBOX-SYNTHETIC-ONLY`; it is valid only because this provider never calls a payment
rail. Customer connectors must still supply their own governed business approval and pass the
normal customer-sandbox certification lifecycle.

## API

- `POST /admin/integrations/insurance-connectors/reference-sandbox/provision`
- `POST /admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs/claim`
- `POST /admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs/{jobId}/complete`
- `GET /admin/marketplace/packs/{packCode}/compatible-connections?version={version}`

The provision route is tenant-administrator-only and deployment-gated. Job routes require an active
authenticated connector identity and enforce tenant, provider, worker, attempt, lease, canonical
request, canonical response, correlation, and current-certification boundaries.
