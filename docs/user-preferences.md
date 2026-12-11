# Central User Preferences

Migration `0004_user_preferences_postgresql.sql` replaces username-named CSV preference files with tenant-safe PostgreSQL records.

## Ownership and resolution

Authenticated identities are linked to a canonical UUID in `users` through `external_user_identities`. The configured identity provider must already exist and be enabled for the request tenant. The application never trusts a username supplied by the client.

Effective values are loaded in one query using this order:

1. User override for the selected room.
2. Tenant-wide user override.
3. Room administrator default from `configuration_values`.
4. Tenant administrator default.
5. Deployment administrator default for the selected room.
6. Product default from `configuration_definitions`.

The result set is cached for 30 seconds. Local writes invalidate the user's cache immediately; PostgreSQL notifications invalidate the tenant cache in every API instance.

## API

All routes require an authenticated, active user:

- `GET /api/me/preferences?roomId={roomId}`
- `PUT /api/me/preferences/{preferenceKey}`
- `DELETE /api/me/preferences/{preferenceKey}?roomId={roomId}&expectedVersion={version}`
- `GET /api/me/preferences/{preferenceKey}/history?roomId={roomId}`

A `PUT` body contains `roomId`, `value`, and `expectedVersion`. Use expected version `0` to create an override. A stale version returns HTTP `409`. Reset deletes only the user's override, exposing the next administrator or product default.

Preference changes and history access append compliance events to `audit_events`. Value history is also retained in `user_preference_history`. Generic preference storage never accepts secret configuration.

## Deliberate exclusions

- Redaction passwords and provider credentials belong in authentication or secret-provider workflows.
- Scanner names and local download paths are device settings, not roaming user preferences.
- Notification toast mode is a roaming tenant-scoped user preference. `All`, `ActionRequired`, and `Off` control only temporary in-application alerts; the notification center always retains the full inbox.
- Desktop alerts are a roaming tenant-scoped opt-in preference. When enabled, action-required notifications use the browser's operating-system notification API only while Contentverse is open in a background tab. Browser permission is requested only from the notification settings UI.
- Notification toasts remain visible while the pointer or keyboard focus is inside them, respect reduced-motion preferences, and keep a permanent copy in the notification center after dismissal.
- Permissions, dashboard restrictions, and feature access belong in authorization and licensing.
- Service URLs and logging levels are deployment configuration.

## Identity provider prerequisite

Before a user can be provisioned, register the tenant's Keycloak provider through platform administration or migration seed data. Its `provider_id` must match the configured Keycloak provider ID. Unknown providers are rejected rather than automatically trusted.
