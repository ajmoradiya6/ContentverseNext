# License Format

The first implementation uses an unsigned JSON license for development and internal testing only.

## Current Mode

Configuration:

```json
{
  "License": {
    "Mode": "UnsignedJson",
    "UnsignedJson": {
      "Path": "../../licenses/local-development.license.json"
    }
  }
}
```

The file at `licenses/local-development.license.json` defines:

- tenant ID.
- customer name.
- deployment mode.
- issued/expiry dates.
- enabled feature codes.
- usage limits.
- product plans and their included features.
- named or concurrent seat pools and purchased capacities.
- `signature: null`.

Seat capacity is license data. User assignments are operational data and are therefore not written into the license document.

## Security Rule

Unsigned licenses are not production-safe.

They are allowed for:

- local development.
- internal testing.
- API/schema design.
- demos where license tampering is not a risk.

They are not allowed for:

- paid on-prem customer deployments.
- SaaS billing enforcement.
- production entitlement enforcement.

## Later Signed Mode

The same payload can later be signed.

Future verifiers:

- `SignedJsonLicenseVerifier`
- `SaasControlPlaneLicenseVerifier`

The business code should continue calling only:

```csharp
ILicenseVerifier.CheckEntitlementAsync(tenant, featureName)
```

That keeps the license implementation replaceable.

## Current Trust Level

The unsigned verifier returns:

```text
LicenseTrustLevel.UnsignedDevelopment
```

This makes it visible in API output that the license is not production-trusted.
