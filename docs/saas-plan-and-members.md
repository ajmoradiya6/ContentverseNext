# SaaS Plan And Members

## Purpose

The SaaS administration experience is intentionally simpler than on-premises licensing. Customers see one purchased user capacity, members, invitations, and two content-access levels. They do not see license files, named/concurrent pools, Keycloak groups, or access-profile internals.

The server-controlled `Deployment:Mode` selects this experience. A SaaS tenant must also have `deployment_mode = 'Saas'`; a request cannot switch modes with a browser header.

## Customer Model

- **Tenant administrator** manages the tenant, plan projection, and members.
- **Member** can view and manage documents and consumes one user seat.
- **Viewer** can view documents and consumes one user seat.
- Administration by itself does not consume a user seat.
- A tenant administrator who is also a Member or Viewer consumes one seat.
- A pending invitation containing Member or Viewer access reserves one seat.
- A suspended content member remains allocated and continues consuming one seat.
- Removing a member releases the seat.
- The final active tenant administrator cannot be demoted, suspended, or removed.

The application enforces the last-administrator rule in both the repository and PostgreSQL trigger.

## Room Model

- An organization and a room are separate concepts. Creating an organization never creates a room.
- After signup, the owner may create a room or skip room setup and return later.
- Rooms are simple workspaces commonly aligned to a company, department, client, matter, or security boundary.
- New rooms inherit organization configuration. Explicit room overrides are optional and store only the changed values.
- Content access uses one of three scopes: no rooms, selected rooms, or all current and future rooms.
- Invitations capture the intended room scope before acceptance. Accepting an invitation copies that scope into the membership atomically.
- Tenant administrators remain seat-free unless they are also assigned Contributor or Viewer content access.
- The organization owner is protected from suspension, removal, or administrator demotion.
- Archiving a room removes it from active workspaces without deleting its documents, configuration, assignments, or audit history.
- With one accessible room, the UI selects it directly. With multiple accessible rooms, users may select a room or a permission-filtered **All rooms** view.
- Uploads and room-specific configuration always require a concrete room; **All rooms** is a browsing and search context only.

The API derives accessible room IDs from the authenticated tenant membership. The browser cannot expand an **All rooms** request by submitting arbitrary room IDs.

## Identity

Keycloak remains the identity platform for SaaS and on-premises deployments.

For SaaS:

1. A direct public signup authenticates through Keycloak and can create one organization in `Setup` status.
2. The direct-signup user becomes that organization's seat-exempt tenant administrator. No document seat or personal room is created.
3. A tenant administrator invites an email address from **Members & Access**.
4. The invitation is stored with a hashed, single-use token and queued through the durable email outbox.
5. The invited user opens `/invite/{token}` and authenticates through Keycloak.
6. Contentverse requires Keycloak's `email_verified` claim and an exact invitation-email match.
7. The invitation is accepted atomically while the tenant-scoped canonical identity is linked.
8. Invitation signup creates only the invited membership. It does not create a personal organization or tenant-administrator access.
9. Effective permissions come from the active organization's SaaS membership, not Keycloak group mappings.

An existing user may belong to multiple organizations. Roles never cross tenant boundaries. The organization chooser shows every linked active membership and switching organizations causes the workspace bootstrap to recalculate permissions.

For on-premises deployments, Keycloak group mappings and named/concurrent licensing continue to use the separate **Licensing & Access** experience.

## Subscription Authority

`saas_subscriptions` is an operational projection. `source` is fixed to `SaasControlPlane`.

Tenant administrators can:

- view plan status and purchased capacity;
- invite users within available capacity;
- assign Member, Viewer, and tenant-administrator access;
- suspend or remove users;
- revoke pending invitations.

Tenant administrators cannot:

- increase `purchased_seats`;
- change subscription status;
- create commercial feature entitlements;
- activate unpaid features;
- edit the control-plane source.

Tenant administrators start the initial subscription from **Subscription & Billing**.
Stripe-hosted Checkout collects payment details. Contentverse changes paid capacity
only after signature verification and idempotent processing of a Stripe subscription
webhook. Reconciliation, customer-portal changes, and billing diagnostics remain
commercial-control-plane work.

## API

The SaaS deployment maps only these administration endpoints:

- `GET /admin/saas/overview`
- `POST /admin/saas/invitations`
- `DELETE /admin/saas/invitations/{invitationId}`
- `PUT /admin/saas/members/{userId}`
- `GET /admin/saas/rooms`
- `POST /admin/saas/rooms`
- `PUT /admin/saas/rooms/{roomId}/status`
- `GET /admin/saas/audit`
- `GET /admin/saas/billing/`
- `POST /admin/saas/billing/checkout`
- `POST /api/billing/stripe/webhook`
- `GET /api/saas/organizations`
- `POST /api/saas/organizations`
- `GET /api/saas/invitations/{token}`
- `POST /api/saas/invitations/{token}/accept`

The on-premises `/admin/access/*` endpoints are not mapped in SaaS mode. The SaaS endpoints are not mapped in on-premises mode.

All endpoints resolve the authenticated canonical user and require active tenant-administrator access. Invitation, revocation, member-change, identity-provisioning, and invitation-acceptance events are audited.

## Database

Migration `0011_saas_subscriptions_members_invitations_postgresql.sql` adds:

- `saas_subscriptions`
- `saas_access_roles`
- `saas_memberships`
- `saas_member_invitations`
- capacity and status indexes
- final-active-administrator protection

The migration does not modify current on-premises tenants, licenses, group mappings, or seat pools.

Migration `0013_saas_onboarding_postgresql.sql` adds:

- zero-seat `Setup` subscriptions for direct signup;
- hashed, single-use invitation tokens;
- the idempotent direct-signup identity-to-organization registry.

Migration `0014_saas_billing_postgresql.sql` adds:

- environment-specific Stripe product and price mappings;
- hosted Checkout session records;
- a signed provider-event replay ledger;
- Stripe customer, subscription, price, period, and cancellation projections.

Migration `0015_saas_room_access_and_lifecycle_postgresql.sql` adds:

- room descriptions and archival state;
- protected organization ownership;
- selected-room and all-current-and-future membership access;
- invitation room assignments;
- tenant-bound room-assignment validation.

Migration `0016_backfill_existing_saas_room_access_postgresql.sql` preserves existing SaaS content access by converting prior implicit tenant-wide access to explicit all-room access.

## Current Delivery Boundary

Implemented:

- subscription projection and capacity calculation;
- separate SaaS APIs and UI selected by trusted bootstrap capabilities;
- Member and Viewer assignments;
- seat-exempt administration;
- invitation reservation, expiry, revocation, one-time-link acceptance, and verified-email enforcement;
- direct-signup organization creation and organization selection;
- invitation signup without an unwanted personal organization;
- suspension, removal, optimistic concurrency, and seat release;
- final-administrator protection;
- subscription-state-aware document access;
- audit records for administration and invitation acceptance.
- Stripe-hosted initial subscription Checkout;
- signed webhook validation and replay-safe seat synchronization;
- separate Members & Access and Subscription & Billing administration screens.
- optional room onboarding and simple room creation;
- Contributor, Viewer, and administrator-only invitation presets;
- selected-room and all-current-and-future assignment;
- room summaries on members and pending invitations;
- room archival and restoration;
- organization-default configuration guidance;
- permission-filtered room selection and aggregate document browsing;
- administration audit-trail UI.

Next commercial-control-plane work:

- [Implemented as an operator/control-plane adapter] idempotent initial tenant provisioning;
- [Implemented] plan pricing and customer-facing checkout after setup;
- subscription quantity changes and Stripe customer portal;
- checkout provider integration;
- signed webhook ingestion and idempotency;
- subscription reconciliation and grace-period policy;
- customer billing portal and billing diagnostics;
- invitation resend and delivery-status UI.

See `saas-tenant-provisioning.md` for the provisioning contract and local operator workflow.
