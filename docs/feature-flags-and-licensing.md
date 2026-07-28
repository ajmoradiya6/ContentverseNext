# Feature Flags and Licensing

## Critical Rule

Feature flags and paid entitlements are different things.

- Feature flag: controls rollout, experiments, operational kill switches, and environment-specific behavior.
- Entitlement: controls what a customer purchased and is legally/contractually allowed to use.

A customer must not gain paid functionality by editing a database row.

The approved customer packaging, access-profile, and named/concurrent seat model is defined in [licensing-and-packaging-model.md](licensing-and-packaging-model.md).

## Recommended Model

Use three layers:

1. Code-level capability check.
2. Signed entitlement/license check.
3. Runtime feature flag check.

A feature is available only when all required checks pass.

Example:

```
available = capabilityExists
    && identity.HasActiveTenantMembership()
    && access.HasPermission("documents.redact")
    && license.HasEntitlement("workflow.advanced")
    && seats.HasCapacityWhenRequired()
    && flags.Enabled("workflow.advanced", tenantContext)
    && resourcePolicy.Allows(operation, resource)
    && usage.WithinLimit("workflow.advanced.routes")
```

## License Authority

For SaaS:

- Entitlements are managed by central billing/admin systems.
- Tenant entitlement records live in a protected control-plane database.
- Product databases may cache entitlements but must not be authoritative.

For on-prem:

- Ship a signed license file or signed license token.
- The private signing key never ships to customers.
- The server verifies signature using a public key embedded in the product.
- License includes customer ID, deployment ID, expiry, allowed features, limits, maintenance window, and optional hardware or installation fingerprint.
- DB rows may cache evaluation results, but the signed license remains the authority.

## Anti-Tamper Controls for On-Prem

Minimum controls:

- Signed JWT/JWS, COSE, or similar signed license envelope.
- Public-key verification in server code.
- Feature checks performed server-side for every protected operation.
- Auditable license-denied events.
- Optional periodic reactivation for subscription customers.
- Grace period when activation server is unreachable.
- License cache encrypted using OS-protected storage where possible.

Avoid:

- plain feature rows in the application DB as authority.
- client-side-only checks.
- hard-coded feature booleans in UI.
- one global admin table that unlocks paid features.

## Feature Flag Storage

Recommended tables for runtime configuration:

- `FeatureFlag`
- `FeatureFlagRule`
- `FeatureFlagTarget`
- `FeatureFlagAudit`

These tables control rollout, not purchase rights.

Recommended entitlement tables:

- `TenantEntitlementCache`
- `LicenseDocument`
- `LicenseEvaluationAudit`

For SaaS, entitlement source is the control plane. For on-prem, entitlement source is the signed license file.

## OpenFeature

Use OpenFeature as the application-facing API:

- It gives a stable SDK contract.
- Providers can differ for SaaS and on-prem.
- The app code avoids vendor lock-in.

Provider choices:

- SaaS: LaunchDarkly, Azure App Configuration, Unleash, or a custom provider backed by the control plane.
- On-prem: local provider backed by DB/config plus signed entitlements.

## Enforcement Pattern

Every paid feature needs:

- API authorization policy.
- Domain service guard.
- UI visibility check.
- Background job guard.
- Audit log on denial.
- Tests proving DB-only edits cannot unlock the feature.

UI checks improve usability; server-side domain checks enforce the contract.
