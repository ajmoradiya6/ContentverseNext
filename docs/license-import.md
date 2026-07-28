# License Import

The API and offline installer tool support importing an unsigned development license into PostgreSQL.

Offline/local import:

```powershell
.\ops\licensing\Import-LocalUnsignedLicense.ps1
```

The command reads the configured PostgreSQL connection, imports `licenses/local-development.license.json`, and records an audit event. Installers can invoke `Contentverse.LicenseImporter` directly with `--license`, `--connection`, and `--actor` for another environment.

The API rejects an imported license when its `deploymentMode` does not match the server-controlled `Deployment:Mode`. The browser cannot override this check.

Endpoint:

```text
POST /admin/license/import
```

Headers:

```text
X-Contentverse-Tenant-Id: contentverse-internal
```

Body:

```json
{
  "licenseVersion": 1,
  "licenseId": "local-development-license",
  "tenantId": "contentverse-internal",
  "customerName": "Contentverse Internal Development",
  "deploymentMode": "OnPremises",
  "issuedAt": "2026-07-15T00:00:00Z",
  "expiresAt": "2027-07-15T00:00:00Z",
  "features": [
    "repository.documents",
    "viewer.annotations"
  ],
  "limits": {
    "users": 50,
    "storageGb": 100,
    "tenants": 1
  },
  "signature": null,
  "plans": [{
    "planCode": "contentverse-enterprise",
    "displayName": "Contentverse Enterprise",
    "description": "Enterprise document-management capabilities.",
    "features": ["repository.documents", "viewer.annotations"]
  }],
  "seatPools": [{
    "poolCode": "enterprise-named",
    "displayName": "Enterprise Named Seats",
    "planCode": "contentverse-enterprise",
    "seatType": "Named",
    "capacity": 50,
    "leaseDurationSeconds": 300
  }]
}
```

The import writes:

- `tenants`
- `features`
- `license_documents`
- `tenant_entitlements`
- `tenant_limits`
- `product_plans` and `product_plan_features`
- `tenant_plan_entitlements`
- `license_seat_pools`
- `audit_events`

Re-importing the same pool code preserves its database identity and user assignments. The importer rejects capacity reductions below active usage and rejects changing a pool between named and concurrent while it is in use. Unsigned pools omitted by a later license are cancelled rather than silently deleted.

Unsigned import is for development and internal testing. Production on-prem licensing must use the future signed license verifier.
