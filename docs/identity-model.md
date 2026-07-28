# Identity Model

The implemented canonical provisioning and group-to-profile administration flow is documented in [access-administration.md](access-administration.md).

ContentverseNext keeps product identity separate from Keycloak and its upstream identity providers.

## Rule

Keycloak tells us who the user is. Contentverse decides what tenant, access profiles, permissions, licenses, and features that user can use.

Active Directory, LDAP, Entra ID, SAML, and other customer directories connect to Keycloak. Contentverse never integrates with those directories directly and does not make Keycloak its internal user model.

## Current Foundation

The first implementation contains:

- `ApplicationUser` - internal product user.
- `ExternalIdentityProvider` - the tenant's Keycloak gateway configuration.
- `ExternalIdentity` - mapping from provider subject/object ID to internal user.
- `IIdentityResolver` - resolves the current product user.
- `KeycloakIdentityResolver` - resolves identity and group claims from a server-validated Keycloak token.
- PostgreSQL schema migration for tenants, users, roles, external providers, external user mappings, license documents, entitlements, limits, and feature flags.

No users, roles, tenants, providers, licenses, or paid features should be hardcoded in application code.

## One Gateway for Both Deployment Models

Keycloak is required for SaaS and on-premises deployments.

- SaaS runs a managed, highly available Keycloak service. Each tenant's Entra ID, Okta, SAML, OIDC, or directory federation is configured through that service.
- On-premises runs Keycloak inside the customer's environment. Keycloak can federate the customer's Active Directory or LDAP and can broker supported cloud identity providers.
- Local development runs the same Keycloak integration used in production.

Contentverse accepts only the Keycloak OIDC token contract. This removes deployment-specific authentication code from the product and keeps authorization behavior identical across Windows and Linux.

## Desired Production Flow

```text
Request token/session
  -> Resolve tenant
  -> Validate Keycloak token
  -> Map provider subject to ApplicationUser
  -> Load roles and permissions
  -> Check tenant license and feature flags
  -> Allow or deny operation
```

## AD/Entra Support Through Keycloak

Keep AD/Entra support behind Keycloak:

```text
Contentverse User
  UserId: 10045
  TenantId: abc-company
  Roles: TenantAdmin, DocumentManager

External Identity
  Provider: Keycloak
  Subject: Keycloak user id
  UPN: john@abc.com
```

Keycloak then supplies the same token and group-claim shape regardless of whether the upstream login came from:

- Keycloak-native users.
- on-premises AD/LDAP.
- Microsoft Entra ID.
- SAML enterprise SSO.
- OIDC providers.

## Database Source of Truth

Production tenant and identity data belongs in database tables, not source code:

- `tenants`
- `external_identity_providers`
- `users`
- `external_user_identities`
- `roles`
- `user_roles`

Production license and feature data belongs in these tables:

- `features`
- `license_documents`
- `tenant_entitlements`
- `tenant_limits`
- `feature_flags`

For SaaS, the control-plane database is authoritative. For on-premises production, `license_documents` will store the signed license payload and signature; editable entitlement rows are cache/materialized state only. During the current development phase, `UnsignedJson` remains enabled until license signing is implemented explicitly.

## Licensing Boundary

Never use AD groups as paid feature authority.

Keycloak group claims may map to access profiles. Access profiles grant permissions. The tenant license grants paid feature availability.

Final decision:

```text
User authenticated
AND user has permission
AND tenant license includes feature
AND feature flag is enabled
AND usage limit is within allowed range
```
