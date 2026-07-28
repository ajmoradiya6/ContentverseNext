# Centralized Configuration

Migration `0002_rooms_configuration_postgresql.sql` provides the first platform-owned replacement for room-specific property files and Windows registry settings.

## Data Ownership

- `deployments` represents one installed on-prem environment or SaaS deployment.
- `rooms` represents the legacy room concept and always belongs to a tenant and deployment.
- `configuration_definitions` is the product-owned setting catalog and supplies type, scope, validation metadata, and optional product default.
- `configuration_values` contains deployment, tenant, or room overrides.
- `configuration_history` is append-only change history.
- `email_profiles` contains reusable tenant SMTP profiles.
- `room_email_profile_assignments` contains optional room-specific profile selection.
- `secret_references` contains provider and locator metadata only. Secret values are never stored in configuration tables or returned by these APIs.

## Resolution

`IConfigurationResolver` resolves room, tenant, deployment, then product default in one PostgreSQL query and caches the result for up to 30 seconds. Successful writes invalidate all cached values for that tenant.

The database publishes `contentverse_configuration_changed` notifications. API and notification-worker hosts listen for these events and invalidate tenant cache entries across processes. The TTL remains a fallback if a notification is malformed or a listener is temporarily reconnecting.

## Administration API

All routes require an authenticated identity mapped to `TenantAdmin`:

- `GET /admin/deployments`
- `PUT /admin/deployments/{deploymentId}`
- `GET /admin/rooms`
- `PUT /admin/rooms/{roomId}`
- `GET /admin/secret-references`
- `PUT /admin/secret-references/{secretReference}`
- `GET /admin/configuration/{settingKey}?deploymentId=...&roomId=...`
- `GET /admin/configuration`
- `PUT /admin/configuration/{settingKey}`
- `DELETE /admin/configuration/{settingKey}?scope=...`
- `GET /admin/configuration/{settingKey}/history`
- `GET /admin/email-profiles`
- `GET /admin/email-profiles/effective?roomId=...`
- `PUT /admin/email-profiles/{profileCode}`
- `PUT /admin/rooms/{roomId}/email-profile`

Every request is tenant-scoped by `X-Contentverse-Tenant-Id`. Repository queries also enforce tenant ownership, so a route cannot attach another tenant's deployment, room, email profile, or secret reference.

Update requests accept `expectedVersion`. New values use `0`; callers send the version last read for updates. A stale version returns HTTP `409` instead of overwriting another administrator's change.

Reset requests remove only the exact override and retain an append-only history entry. Effective resolution then falls back to the next configured scope or product default.

## Remaining Production Work

- Add secret-provider adapters that resolve the registered metadata at runtime.
- Add dynamic dedicated-room data-source routing with bounded connection pools and eviction.
- Add automated PostgreSQL integration tests in CI using an ephemeral database.
