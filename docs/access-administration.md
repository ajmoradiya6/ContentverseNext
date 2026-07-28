# Identity Provisioning and Access Administration

## Runtime Identity Flow

1. ASP.NET validates the Keycloak access token signature, issuer, audience, and expiry.
2. The external resolver reads `sub`, user details, groups, realm roles, and client roles from the validated principal.
3. PostgreSQL verifies that the configured identity provider is enabled for the request tenant.
4. The external subject is linked to one canonical `users.user_id` UUID. Existing inactive users remain inactive.
5. Exact external group identifiers are resolved through active group mappings to active access profiles.
6. Profile permissions are unioned and returned with the canonical user.
7. Paid operations still require the separate entitlement, seat, feature-flag, resource-policy, and usage checks. The current development license is unsigned; production signing remains a later hardening step.

The Keycloak subject and directory group values are never accepted from request headers or JSON bodies. They come only from the validated server-side principal.

## Keycloak Group Claims

Configure Keycloak to emit the tenant's groups in the `groups` token claim. Contentverse compares each claim value with `external_group_id` using an exact match.

For production directory federation, emit an immutable directory or Keycloak group identifier. Store the readable name/path in `external_group_path` only as display metadata. The standard Keycloak group-path mapper can be used for development, but a renamed path then requires a mapping update.

Realm roles are exposed to the mapping resolver as `realm:<role>`. Client roles are exposed as `client:<client-id>:<role>`. Prefer group identifiers for customer-managed access profiles and reserve roles for controlled bootstrap or platform administration.

## Secure Bootstrap

The source configuration contains no default user, group, or administrator mapping.

For a new tenant:

1. Configure an installer-controlled Keycloak group or role in `Identity:Keycloak:RoleMappings` through deployment configuration or environment variables.
2. Map it temporarily to `TenantAdmin`.
3. Sign in and create the first database access profile containing `platform.tenant-admin` and `licensing.manage`.
4. Create a database group mapping from the permanent administrator group to that profile.
5. Verify the administrator receives the database permissions from `/identity/me`.
6. Remove the bootstrap role mapping from deployment configuration.

Static role mappings are accepted only while the tenant has no active database group mappings. Once any active mapping exists, the canonical resolver discards configured bootstrap roles and database profiles become authoritative.

Alternatively, the installer can register the first customer-controlled administrator group directly without storing a permanent bootstrap role:

```powershell
.\ops\keycloak\Register-InitialAccessAdministrator.ps1 `
  -TenantId 'contentverse-internal' `
  -ExternalGroupId '/Contentverse/Admins'
```

The command accepts customer data as parameters, grants only `platform.tenant-admin` and `licensing.manage`, records profile and mapping history, emits an audit event, and refuses to create a second active mapping for the same external group. Subsequent administration is performed through the Licensing & Access UI.

Local development uses Keycloak as well. There is no Windows-local identity mode or direct AD/LDAP integration in Contentverse; those directories are federated by Keycloak.

## Administration API

All endpoints are tenant-scoped and require `licensing.manage` or `platform.tenant-admin`.

| Method | Endpoint | Purpose |
|---|---|---|
| `GET` | `/admin/access/permissions` | List product permissions currently available under tenant entitlements. |
| `GET` | `/admin/access/seat-pools` | List named/concurrent pools and current utilization. |
| `GET` | `/admin/access/profiles` | List access profiles and permissions. |
| `PUT` | `/admin/access/profiles/{profileCode}` | Create or update a profile with optimistic version checking. |
| `GET` | `/admin/access/profiles/{id}/history` | Read profile history. |
| `GET` | `/admin/access/group-mappings` | List external group mappings. |
| `PUT` | `/admin/access/group-mappings/{id}` | Create or update a mapping with optimistic version checking. |
| `GET` | `/admin/access/group-mappings/{id}/history` | Read mapping history. |
| `GET` | `/admin/access/users` | Find provisioned canonical users. |
| `GET` | `/admin/access/seat-pools/{id}/named-assignments` | List active named assignments. |
| `POST` | `/admin/access/seat-pools/{id}/named-assignments/{userId}` | Assign a named seat atomically. |
| `DELETE` | `/admin/access/seat-pools/{id}/named-assignments/{userId}` | Release a named seat. |

Profile saves reject unknown permissions and permissions whose required feature is not in the tenant's active entitlement projection. This improves administration safety but does not replace runtime license enforcement. The current unsigned license is intentionally suitable only for development and controlled testing.

Named assignment locks the seat pool, validates the canonical user and active license period, checks capacity, and inserts within one transaction. Repeating the same assignment is idempotent.

## Administration UI

The web route `/administration/access` provides entitlement-aware views for overview metrics, access profiles, external group mappings, and named-seat assignments. Navigation requires the resolved `licensing.manage` or `platform.tenant-admin` permission. Profile and mapping saves use optimistic versions and the audited administration API; the browser never writes access tables directly.

## Audit

The platform records:

- initial canonical-user provisioning;
- access-profile changes and version history;
- external group-mapping changes and version history;
- named-seat assignment and release;
- seat authorization decisions and denials.

Tokens, passwords, and session secrets are not written to access administration history or audit metadata.
