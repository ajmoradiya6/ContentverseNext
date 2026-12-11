# Word and Excel collaboration: rollout and future admin settings

Decision recorded: 2026-09-18.

## Status and agreed rollout

This document records the implementation plan. It does not enable collaboration in the application by itself.

For the initial collaboration release, enable automatic collaboration for all users who already have permission to edit an eligible Word or Excel file. Do not introduce an admin settings screen or require invitations in this release. "Enabled for all" does not grant new document access or edit permissions, bypass workflow restrictions, or enable unsupported file formats.

PDF collaboration is out of scope. PDFs continue to use exclusive editing. Existing read-only format restrictions remain in effect; eligibility follows the validated editor and format capabilities.

When the admin settings experience is designed, introduce the policies below to let customers tighten access. Preserve the initial automatic policy for existing tenants unless an administrator explicitly changes it.

## Scope within a document containing multiple files

Collaboration belongs to an individual content item, not the parent document. Identify a session using tenant, document, and content-item IDs, with an authoritative base revision and session generation to prevent stale joins.

Example:

| Content item | Behavior |
| --- | --- |
| PDF 1 | Exclusive editing |
| PDF 2 | Exclusive editing |
| Word 1 | Independent collaboration session |
| Word 2 | Independent collaboration session |
| Excel 1 | Independent collaboration session |
| Excel 2 | Independent collaboration session |

Users editing the same eligible file join the same session. Editing a sibling file uses a different session. Opening a parent document does not create editing sessions for all its files.

## Initial user experience

- View opens a file without joining an editing session.
- Edit starts or joins the shared session for an eligible Word or Excel file.
- Show the active editors of that file, rather than implying every document viewer is editing it.
- Synchronize pending changes before leaving a file; preserve recoverable state if synchronization fails.
- Rejoining users receive the authoritative current state and pending operations as applicable.
- Save and retire idle sessions; enabled collaboration does not mean sessions remain running permanently.
- Validate access on the server when loading, joining, submitting changes, and saving. Coordinate permission revocation with active sessions.

## Future admin settings

Proposed placement: Administration > Document editing > Collaboration. Final navigation can follow the future admin information architecture.

Tenant settings provide defaults. Room settings can explicitly override them; otherwise they inherit the tenant default. Do not add per-file policy overrides initially. Show the effective policy and whether it is inherited.

Provide separate policy selectors for Word and Excel so customers can enable or restrict each independently. PDF has no collaboration selector in this phase.

| Policy | Behavior |
| --- | --- |
| Automatic for authorized editors | Selecting Edit starts or joins collaboration for users with existing edit permission. This is the initial rollout policy. |
| Invitation only | An authorized editor starts collaboration and invites eligible users. Other editors cannot join that live session without an invitation. |
| Disabled | Collaboration is unavailable; the file uses exclusive editing. |

In invitation-only mode, an eligible user may edit alone when no conflicting session exists and invite others into that session. Concurrent uninvited editing of the same file is blocked. Invitations apply to a specific file/session and do not grant repository permissions. Invitations expire when the session ends and can be revoked. Re-invitation does not override a loss of access.

Only administrators authorized for the relevant tenant or room may change its policy. Record policy and invitation changes in the audit trail. Policies are enforced server-side, not only by hiding toolbar controls.

### Changing policy during active editing

A stricter policy blocks newly disallowed joins immediately. Do not discard unsaved edits or abruptly replace the shared draft. Coordinate a server-controlled save and session transition, notify participants, and prevent further unauthorized operations after the transition. Permission revocation must stop new unauthorized operations immediately; preserve already accepted changes. If persistence fails, preserve recoverable state and surface the failure rather than reporting successful closure.

Reverting from collaboration to exclusive editing must not permit both modes to write the same file simultaneously.

## Locking and version-history prerequisites

Current migration 0112 defines a document-level active edit lease. That model must be adapted before independent sibling-file editing is enabled. Do not simply remove leases: replace them with file-level coordination and explicit handling of document-wide actions.

- Each content item has one authoritative editable state: either an exclusive editor or a collaborative session.
- Replacement, deletion, restoration, checkout, and document-wide operations coordinate with affected sessions and locks.
- A PDF lock must not unnecessarily block collaboration on a sibling Word or Excel file.
- A save to Word 1 and a concurrent save to Excel 2 must both survive. The current parent-version concurrency check alone is insufficient for independent file saves; commits must validate the changed file's base revision and atomically compose a parent snapshot that preserves other committed sibling changes.
- Conflicts on the same file must not silently overwrite an active session or a newer revision.

Live synchronization and draft autosaves are distinct from permanent revisions. Do not create a complete historical DOCX/XLSX version for every keystroke or transport message. Keep recoverable shared drafts and create immutable full-file revisions at explicit Save revision actions or defined checkpoint boundaries. Final checkpoint frequency is a separate implementation decision.

Each parent-document version references the exact saved revisions of its content items. Reuse unchanged sibling references rather than copying their file bytes. Historical versions never include mutable live drafts. Record contributors, timestamps, revision comments, and source/base revision information.

Syncfusion's temporary collaboration operation queue is not the permanent audit trail or version history. Restoration creates a new revision and must coordinate with active collaborators.

## Delivery checks

Before enabling the initial rollout, verify:

- Two users editing the same Word file and the same Excel file converge on identical saved content.
- Same-cell edits, row/column insertion and deletion, and formula changes behave consistently in Excel.
- Disconnect, reconnect, late joining, and server restart do not silently lose accepted edits.
- Different files in one document can be saved concurrently without dropping sibling changes.
- PDF editing remains exclusive per file and cannot collide with replacement or restoration.
- Access checks prevent unauthorized and cross-tenant session joins and writes.
- Revision creation, restoration, download, and comparison use reproducible saved states.
- The future policy resolver can support tenant defaults and room overrides without redesigning sessions.

Initially, the policy resolver returns Automatic for authorized editors for eligible Word/Excel files, subject to existing permissions. Later, connect that resolver to persisted admin configuration. Keep this decision in one place rather than hard-coding policy independently across editors.

## Reference documentation

- Syncfusion Collaborator: https://help.syncfusion.com/document-processing/collaborator/overview
- ASP.NET Core collaboration server: https://help.syncfusion.com/document-processing/collaborator/collaboration-server
- Collaboration queue and save behavior: https://help.syncfusion.com/document-processing/collaborator/faq

Validate support against the selected package versions, especially Spreadsheet collaboration, before release. This plan does not imply complete Google Docs or Google Sheets feature parity.
