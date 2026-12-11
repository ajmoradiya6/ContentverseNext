# Repository permissions

ContentverseNext uses one repository-permission model for SaaS and on-premises deployments. Deployment mode changes where identities and licenses come from; it does not change repository authorization semantics.

## Model

- **Permission** — one operation such as browse, read, create, modify, download, share, delete, or manage access.
- **Role** — a reusable bundle of permissions. Contentverse supplies protected built-in roles and tenant administrators can create multiple custom roles.
- **Group** — a collection of users. SaaS can use Contentverse-native groups. On-premises can additionally synchronize mapped directory groups. Synchronizing a group does not grant access by itself.
- **Assignment** — applies a role to a group or user at one repository location.
- **Security scope** — a room or folder that has explicit assignments. A folder without its own scope inherits the closest parent folder scope, then the room scope.

The repository hierarchy is:

```text
Room
└── Folder
    └── Child folder
        └── Additional child folders...
```

Documents use the effective permission of their containing folder. There is deliberately no cabinet or drawer layer.

The authorization contract is intentionally limited to two directly secured location types:

- A **room** owns access for the room root, including documents filed directly in the room.
- A **folder** either inherits its nearest parent policy or becomes a restricted location with explicit assignments. Its descendants inherit that effective policy until another restricted folder is reached.
- A **document never owns an access list**. It always uses its room-root or containing-folder location. Retired document-level grants are retained only as read-only audit data and are never consulted by runtime authorization.

Access mode is explicit in the API and UI. `Inherit` means a folder has no local security scope and follows its nearest parent folder or room. `Restricted` means the room or folder owns direct group/user assignments. Rooms are always restricted because they cannot inherit from another repository location. Saving restricted access and resetting a folder to inherited access are separate operations, and invalid combinations are rejected before persistence.

Rooms and restricted folders expose the same permission vocabulary, including Browse, Read, document and folder creation, modification, check-in/out, annotation, deletion, download/export, print, sharing, workflow participation, and access management. Product entitlements remain an outer limit on these repository permissions.

## Administration experience

Global permission setup is under **Administration > Access & Permissions**:

- **Room access** is the default view and lists every active room, configuration state, group assignments, direct-user exceptions, and restricted-folder count. It opens the shared access dialog for the selected room.
- **Permission roles** manages built-in and custom permission bundles.
- **Groups** manages Contentverse-native group membership and displays synchronized directory groups.

Administrators can also open the same Room access view from **Administration > Configuration > Room Access**. The page loads one tenant-scoped summary rather than issuing a request per room, so it remains usable for organizations with many rooms. It explicitly explains that assigning a product seat does not grant repository entry.

Repository-specific access is opened from **Manage access** in a room or folder context menu. The shared dialog shows whether access is inherited, the source location, and the effective assignments in a read-only list before any change is made. **Customize access** copies those assignments into an editable draft and creates a local boundary only when saved. **Reset to parent** deletes the local boundary and resumes inheritance. The dialog also states that documents filed directly in a room follow room access, while documents in a folder follow that folder's effective access; documents do not have separate access lists.

Every restricted room or folder must retain at least one allowed assignment with **Browse** and at least one allowed assignment with **Manage repository access**. The API enforces both safeguards, while the dialog shows whether the draft is safe and disables saving until both requirements are met. This prevents all-deny, invisible, or unmanaged access boundaries even when a client bypasses the web UI.

Tenant administrators can also use **Administration > Rooms > room actions > Manage repository access**. This recovery entry remains available when an access list hides the room from the administrator's Documents workspace; it grants administration authority, not automatic permission to read documents.

The recovery dialog's **Repository location** selector contains the room root and every active child folder, including folders hidden from the administrator's Documents workspace. A folder marked **Unique access** does not receive later room-level changes. The administrator can update that folder's assignments or choose **Reset to parent** to remove its local boundary and resume parent inheritance.

Resetting unique folder access requires an explicit confirmation that identifies the folder, the number of local assignments being removed, and the effect on inheriting child folders. The reset is an atomic server operation with an expected-version check. After saving or resetting from Documents, the workspace refreshes immediately so newly visible folders do not remain hidden by stale client state.

Tenant administrators and licensing/security administrators can change repository access. A user with the product-level document-management entitlement can also be delegated access administration at a room or folder through a role containing `repository.access.manage`.

## Security behavior

- No group, role, room scope, or access assignment is silently granted during migration.
- A security scope is created only after an authorized administrator explicitly saves access.
- A direct user `No access` assignment is supported for exceptional exclusions.
- Changes are versioned for optimistic concurrency and written to the audit trail.
- Product entitlements and repository roles remain separate. A repository role cannot grant a feature that the subscription or product role does not provide.
- Tenant and security administrators can manage ACLs but do not automatically bypass them when reading or changing content.
- Room and folder assignments are deny-by-default. `No access` overrides every matching allow role.
- A location without a configured room scope is denied. Product seats, SaaS room membership, tenant administration, and on-premises directory membership do not independently bypass repository access.
- Database triggers independently enforce that every assignment, security scope, and custom role stays inside one tenant, providing defense in depth behind API validation.

## Migration safeguards

Migration `0125_repository_location_permission_model_postgresql.sql` makes the model forward-only without silently broadening access:

- persisted security scopes are explicitly marked `Restricted`; an inherited folder remains represented by the absence of a local scope;
- `folder.create` is added independently from `document.create` and assigned to the appropriate built-in roles;
- existing document-level grants are copied to `legacy_document_access_grants_archive` for review;
- new or updated document-level grants are rejected during the compatibility window;
- `repository_permission_migration_report` exposes empty restricted scopes and pending legacy-grant reviews per tenant.

No legacy document grant is automatically translated into a room or folder assignment because the old subjects and location inheritance may not have an equivalent safe mapping. Deployment must review the migration report before document-level compatibility logic is retired.

Migration `0127_repository_location_authorization_cutover_postgresql.sql` performs the final deny-by-default cutover. It refuses to run while any active room lacks a room scope, any restricted scope is empty or lacks Browse/access-management coverage, any legacy grant is unarchived, or any archived grant remains pending review. After those checks pass, database and application read paths evaluate documents exclusively through their room or containing folder. Retired rows remain immutable for audit and rollback but have no authorization effect.

## Verification

- The same repository decision engine is used for SaaS native groups and on-premises directory groups.
- Automated browser coverage checks the administrator access report, what-if simulation, and five-stage decision trace in both deployment modes.
- PostgreSQL integration coverage confirms simulations are non-persistent and the database tenant-boundary trigger is enabled.
- `GET /health/ready` is the production rollout gate. With PostgreSQL persistence it returns `503 Not Ready` until migration 0127 is applied, the legacy review archive exists, every active room is configured, and every restricted scope has assignments with Browse and access-management coverage. `GET /health/live` remains a process-liveness check.
- The Room access administration view displays the same tenant-scoped readiness result and actionable blockers. `RepositoryPermissions:RequireCutoverForReadiness` defaults to `true`; disabling it is intended only for controlled setup environments and does not relax authorization decisions.

## Implementation status

The implementation provides schema, persistence, APIs, role/group administration, room/folder access editing, inheritance resolution, concurrency checks, auditing, and runtime enforcement.

Runtime checks cover room discovery, folder and document listings, search and export, document upload and version changes, repository copy/move/lifecycle operations, document viewing and download, viewer print/annotation/export operations, workflow document access, assistant and MCP reads, external signatures, CRM/ERP/accounting delivery, and Teams sharing. Document-specific grants are retired and are not read by any runtime authorization path.

The web client loads effective permissions for the selected location so repository management and access-administration actions reflect the current inherited policy. Server-side checks remain authoritative.

All eight planned permission phases are implemented. Production deployment remains operationally blocked until the target database passes the readiness gate and the cutover migration is applied.
