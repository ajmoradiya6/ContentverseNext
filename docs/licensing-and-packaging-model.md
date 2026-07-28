# Licensing and Packaging Model

## Goals

Contentverse Next uses one licensing domain for SaaS and on-premises deployments while keeping the customer-facing offer simple.

- Customers choose a small plan and seat model, not individual switches from a catalog of more than 100 capabilities.
- Customer identity groups determine who receives an access profile. They never create purchase rights.
- The SaaS control plane or an on-premises signed license is the commercial authority.
- PostgreSQL stores product definitions, assignments, active leases, usage, and audit records. Editable rows are never sufficient to unlock an unpaid capability.
- Server-side checks protect APIs, domain operations, and workers. UI visibility is only a usability layer.

## Customer Offer

### SaaS

Offer one browser-first `Contentverse Cloud` plan with named users:

- **Member**: create, edit, organize, search, share, annotate, and use workflows included in the plan.
- **Viewer**: read, search, and participate in explicitly permitted lightweight actions.
- Storage and processing allowances are tenant limits, measured independently from user seats.
- Specialized capabilities such as advanced workflow, high-volume capture, advanced OCR, digital signature, records management, or unlockable redaction are feature packs.

Signup provisions a tenant, administrator, default profiles, and trial/subscription entitlement without requiring the customer to understand concurrent licensing.

The SaaS administration experience uses customer-facing subscription language:

- **Plan and subscription**
- **Members: used of purchased**
- **Invite member**
- **Member or Viewer access**
- **Buy additional users**
- **Billing and usage**

SaaS customers do not see license-file import, named-seat pools, concurrent leases, or Keycloak group-mapping terminology. Keycloak remains the identity platform behind the application, while Contentverse presents an invitation-based member workflow.

### On-Premises

Keep the familiar Contentverse choices:

- **Professional Named**: a named, lightweight seat for view/search and the small professional capability set.
- **Enterprise Named**: a named user with the purchased enterprise capability set.
- **Enterprise Concurrent**: any authorized user may use the enterprise capability set while an active lease is available from the purchased pool.
- Optional feature packs add specialized capabilities without producing a new edition for every combination.

Named and concurrent pools may coexist in one tenant. A user is evaluated against the pool attached to the resolved access profile.

The on-premises administration experience exposes the enterprise controls needed to connect a customer directory and administer an offline license:

- installed license, validity, capacity, and diagnostics;
- Keycloak groups federated from AD, LDAP, Entra ID, SAML, or OIDC;
- group-to-access-profile mappings;
- named-seat assignments;
- named and concurrent utilization;
- offline license import and renewal.

## Deployment Profile

Contentverse uses one codebase and one licensing domain with two deployment profiles:

- `Saas`
- `OnPremises`

This is a deployment profile, not a runtime feature flag. Use an enum so contradictory states such as both SaaS and on-premises being enabled cannot occur.

The server configuration uses:

```json
{
  "Deployment": {
    "Mode": "OnPremises"
  }
}
```

Production packaging overrides the value with `Deployment__Mode=Saas` or `Deployment__Mode=OnPremises`. The value is selected when an environment is installed or provisioned and cannot be changed from the normal tenant administration UI.

The authoritative mode is server-side. It must never be accepted from:

- a browser header;
- local storage;
- a query-string value;
- a user-editable setup dialog;
- public `app-config.json`.

At startup, tenant provisioning, and license import, the platform validates:

```text
configured deployment mode
    == tenant deployment mode
    == entitlement or license deployment mode
```

A mismatch fails closed. Recovery administration remains available to an authorized tenant administrator, but document operations remain unavailable until the mismatch is corrected.

The workspace bootstrap response returns the validated deployment mode and server-calculated administration capabilities. For example:

```json
{
  "administrationExperience": "OnPremises",
  "capabilities": {
    "memberInvitations": false,
    "subscriptionManagement": false,
    "licenseImport": true,
    "groupMappings": true,
    "concurrentSeats": true
  }
}
```

The web client uses these capabilities only to compose the correct experience. API authorization continues to enforce deployment rules, entitlements, permissions, and seats independently of the UI.

### Shared Administration

Both deployment profiles share:

- Keycloak authentication;
- tenant isolation;
- tenant-administrator permissions;
- entitlement and permission evaluation;
- feature flags;
- audit trail;
- PostgreSQL licensing projections;
- document-operation authorization.

Tenant administration is seat-exempt. A tenant administrator consumes a paid content seat only when the administrator is also assigned document access and performs a seat-consuming document operation.

At least one active tenant administrator must always remain. The system blocks removal or deactivation of the final administrator and provides an audited server-side recovery procedure.

### Deployment-Specific Services

Deployment-specific behavior is selected behind application interfaces instead of being scattered through controllers and React components:

```text
ISubscriptionAdministrationService
    -> SaaS subscription, invitation, member, and billing workflows

IOnPremisesLicenseAdministrationService
    -> offline license, directory mapping, seat pool, and diagnostics workflows
```

The services share the same entitlement evaluator and authorization decision model. This prevents the SaaS and on-premises products from becoming separate implementations.

## Product Catalog and Customer Configuration

The product team owns:

- plans and their included capabilities;
- feature packs and their included capabilities;
- permission definitions;
- which plans and packs can be sold in SaaS or on-premises deployments.

A tenant administrator owns:

- access profiles, within the tenant's purchased maximum;
- Keycloak/AD group-to-profile mappings;
- named-seat assignments where applicable;
- operational feature flags that do not change purchase rights.

An access profile is a reusable assignment such as `Enterprise Author`, `Professional Viewer`, or `Records Manager`. It combines permissions with a purchased plan and seat pool. It cannot include a feature that the tenant is not entitled to use.

Use immutable provider group IDs from Keycloak claims or directory lookup. Group display names and paths are metadata because administrators can rename them.

## Runtime Decision

The platform makes one server-side decision for every protected operation:

```text
allowed = authenticated
    && activeTenantMembership
    && permissionGrantedByResolvedProfile
    && capabilityIncludedInActiveSignedEntitlement
    && seatAvailableWhenOperationConsumesASeat
    && runtimeFeatureFlagEnabled
    && resourcePolicyAllowsOperation
    && usageLimitNotExceeded
```

Evaluation fails closed when entitlement trust, tenant identity, or seat state cannot be established.

Group mappings grant no license by themselves. A database administrator who inserts a new group mapping, profile permission, feature flag, or cached entitlement still cannot pass signed entitlement validation.

## Seat Rules

### Named

- A named assignment consumes one seat until it is explicitly released or the governing license expires.
- Assignment is made to the canonical Contentverse user ID, not an email address or directory display name.
- The assignment operation locks the seat pool and rejects allocation when active assignments equal the purchased quantity.

### Concurrent

- A protected document operation acquires or renews a short-lived lease.
- The pool row is locked while counting and allocating leases so two servers cannot oversubscribe the final seat.
- Heartbeats extend the lease while the user remains active.
- Logout releases the lease promptly; expiry recovers seats after browser, network, or server failure.
- Repeated acquisition by the same user and session is idempotent.

Administrative configuration that does not open or process customer documents does not consume a document seat. Document view, create, edit, annotation, print, export, scan, workflow work, and processing operations consume the relevant seat.

## License Authority

### SaaS

The protected control plane is authoritative. The product database receives signed or authenticated materialized entitlement state for low-latency checks. Billing webhooks are inputs to an idempotent subscription workflow, not direct feature-table edits.

### On-Premises

The customer imports a signed license envelope containing at least:

- tenant and deployment identity;
- validity period and maintenance terms;
- plan, feature-pack, and feature entitlements;
- seat pools and quantities;
- storage and processing limits;
- license identifier and issuance version.

Only Contentverse holds the private signing key. The application contains or securely receives the public verification key. Database records are a rebuildable projection of the verified document.

Unsigned licenses remain development-only and must be rejected when production enforcement is enabled.

## Audit and Compliance

Record entitlement imports, profile and group mapping changes, named assignments, concurrent acquisition/renewal/release, and denied authorization decisions. Decision records include tenant, canonical user, operation, feature, permission, reason code, selected profile/pool, and timestamp, but exclude tokens and secrets.

High-volume decision records require configurable retention and partitioning before production scale. Security and commercial audit records must follow the product retention policy and be exportable without exposing document content.

## Implementation Plan

### Completed Foundation

- [Implemented] PostgreSQL product plans, permissions, access profiles, group mappings, seat pools, named assignments, and concurrent leases.
- [Implemented] Atomic named assignment and concurrent lease repositories.
- [Implemented] Canonical user provisioning from validated Keycloak tokens.
- [Implemented] Keycloak group-to-access-profile resolution.
- [Implemented] Effective permission calculation without trusting client-supplied roles or groups.
- [Implemented] Tenant-administrator APIs and the initial on-premises Licensing and Access UI.
- [Implemented] Unsigned development-license import with plan and seat-pool projection.

Unsigned licenses remain the selected development mode until license signing is explicitly scheduled.

### Phase 1 - Trusted Deployment Boundary

- [Implemented] Add required `Deployment:Mode` server configuration with `Saas` and `OnPremises` values.
- [Implemented] Validate configured mode against the tenant record and unsigned license imports.
- [Implemented] Remove `X-Contentverse-Deployment-Mode` as an authoritative browser input.
- [Implemented] Remove deployment-mode selection from local storage and normal user-facing setup.
- [Implemented] Return validated `administrationExperience` and capability values from workspace bootstrap.
- [Implemented] Add configuration, tenant mismatch, license mismatch, and fail-closed tests.

Tenant validation uses a short server-side cache to avoid a PostgreSQL read on every request. Signed-license and SaaS control-plane validation will extend the same boundary when those entitlement sources are implemented.

### Phase 2 - Administrator Safety Boundary

- [Implemented for SaaS] Separate tenant-administrator permissions from all document permissions.
- [Implemented for SaaS] Ensure the system tenant-administrator profile cannot require a paid document seat.
- [Implemented for SaaS] Block removal, deactivation, or unmapping of the final active tenant administrator.
- Add an audited server-side administrator recovery operation.
- [Implemented for SaaS] Ensure suspended commercial entitlements allow recovery administration but deny document operations.

### Phase 3 - Deployment-Specific Administration

- Preserve and refine the current on-premises license, access-profile, Keycloak mapping, named assignment, and concurrent-utilization experience.
- Add a read-only Users and Identity view showing Keycloak users, groups, Contentverse profiles, effective permissions, and seat status.
- [Implemented] Add separate SaaS Members & Access and Subscription & Billing experiences with purchased capacity, invitations, Member/Viewer access, suspension, removal, seat release, and hosted Checkout.
- [Implemented] Keep deployment-specific UI composition behind validated workspace bootstrap capabilities.
- [Implemented for SaaS] Audit invitation, invitation acceptance, member changes, and revocation.

### Phase 4 - Unified Authorization and Seat Enforcement

- Introduce one policy decision service implementing the runtime formula above.
- Apply it to document APIs, viewer routing, background jobs, workflows, exports, printing, annotation, scanning, and administration.
- Acquire or renew concurrent seats by canonical user so one user consumes one concurrent seat across tabs and devices.
- Replace manual role checks and add denial decision audits.
- Add end-to-end tests proving that UI manipulation or direct database edits cannot unlock unpaid operations.

### Phase 5 - Commercial Automation

- [Implemented foundation] Add an atomic, idempotent SaaS tenant provisioner for the control plane.
- [Implemented foundation] Add Stripe-hosted SaaS checkout, signed subscription webhooks, replay protection, catalog mapping, and subscription projection updates.
- Add automated reconciliation, grace-state policy, customer portal changes, refunds, invoices, and billing diagnostics.
- Implement signed on-premises licenses while retaining unsigned licenses only for explicitly configured development environments.
- Add license renewal, offline activation, expiry warnings, support diagnostics, and disaster-recovery procedures.

### Phase 6 - Operational Hardening

- Add PostgreSQL lease-contention and failover tests.
- Add tenant-isolation, tamper, clock-skew, outage, and recovery tests.
- Add metrics for seat utilization, denied operations, entitlement refresh, invitation state, and license expiry.
- Define retention and partitioning for high-volume authorization decisions and commercial audit records.
