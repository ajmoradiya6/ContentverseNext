# Folders and document lifecycle

## Purpose

Contentverse folders provide familiar File Explorer-style navigation without coupling the logical hierarchy to physical storage paths.

- A folder belongs to exactly one tenant and one room.
- A document belongs to exactly one room and may be placed at the room root or in a folder.
- Folder and document moves update PostgreSQL metadata only.
- Encrypted document objects remain in immutable version-based object keys.
- Tenant and room authorization is evaluated before every read or mutation.

## Lifecycle

Folders support `Active` and `Archived`. Documents support `Active`, `Archived`, existing internal processing states, and governed soft-deletion through `Deleted`.

Archiving is non-destructive. A folder can be archived only when it has no active child folders or active documents. Archived documents retain all versions, artifacts, audit events, encryption metadata, and legal history.

Delete is deliberately non-destructive: it removes the document from active and archived repository views while retaining versions, workflow evidence, audit events, encryption metadata, and encrypted objects. A document with a running workflow cannot be deleted. Physical object disposal remains disabled until retention expiry, legal-hold evaluation, and an administrator-governed purge process are implemented.

## Concurrency and naming

- Folder and document mutations require the current `row_version`.
- Stale mutations return a conflict and require refresh.
- Active sibling folder names are unique without case sensitivity.
- Folder and document names are metadata; they do not become object-storage paths.

## Access control

- Active members with room access can browse.
- Folder creation and lifecycle mutations require `documents.manage`.
- SaaS users must have access to the requested room.
- On-premises uses the same API contract through its Keycloak identity mapping.
- Every create, rename, move, archive, restore, and delete operation writes an audit event.

## UI behavior

- Folder-first list and grid views
- Breadcrumb and parent navigation
- Room-wide search
- Persistent list/grid preference
- Upload into the current folder
- Document details without leaving the repository
- Rename, copy, cut, paste, archive, restore, and document delete actions
- Archived-item filtering
- Click selects one item.
- `Ctrl`/`Cmd` + click toggles individual items.
- `Shift` + click selects a contiguous visible range.
- `Ctrl`/`Cmd` + `A` selects the visible page, up to the batch limit.
- Click and drag on blank list/grid space draws a Windows-style selection rectangle.
- `Ctrl`/`Cmd` + drag adds intersecting items to the current selection.
- The toolbar and context menu operate on the full selection.
- Rename and Open remain single-item operations.

## Batch operations

- Copy, move, archive, restore, and document delete accept between 1 and 100 selected items.
- Delete accepts documents only. Folder deletion is not exposed.
- `Delete` opens the destructive confirmation directly; Archive and Restore remain separate lifecycle choices.
- Deleted documents are excluded from both active and archived repository views.
- A batch is committed in one PostgreSQL transaction. Any invalid, stale, or
  conflicting item rolls back the complete batch.
- Every mutation checks the supplied row version for optimistic concurrency.
- Selecting both a parent folder and one of its descendants in the same batch is
  rejected because the operation would otherwise be ambiguous.
- Pending cut items use reduced opacity. Refresh or a successful move clears the
  clipboard and restores normal opacity.
- A batch has one operation ID and produces both a batch audit event and
  per-item audit events.
- Cross-room copy and move are not supported.

## Rollout

1. Run migrations through `0018_repository_folders_and_document_lifecycle_postgresql.sql`.
2. Restart the API.
3. Restart the React development server if hot reload is not active.
4. Verify room access with an administrator and a restricted member.
5. Keep physical purge disabled until retention, legal-hold, and governed disposal policies are complete.
## Room Boundary Invariant

Repository folders and documents are permanently isolated by room. Copy, cut, move, and paste operations accept one `roomId` that scopes both the source and destination. There is no destination-room parameter, and the repository validates every source and destination query against the same tenant and room.

Cross-room operations are intentionally unsupported. Content must be exported and ingested as a new document through an explicitly authorized workflow if it ever needs to cross a room boundary.
