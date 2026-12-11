# Contentverse Forms Implementation Plan

Status: **Implementation in progress — Phases 0 through 7 completed**

Last updated: **2026-08-18**

## Implementation progress

| Phase | Status | Notes |
| --- | --- | --- |
| Phase 0 — Foundations and compatibility proof | **Completed** | Shared naming validation/preview, provider-neutral filing-path policy, compound-document planning proof, and concurrent folder-creation coverage are implemented and verified. |
| Phase 1 — Forms catalog and canonical domain | **Completed** | Canonical Forms module, PostgreSQL schema/repository, authorized audited APIs, Operations navigation, catalog, creation/duplication/archive flows, and editor shell are implemented. |
| Phase 2 — Web Form Designer | **Completed** | Canonical schema registry and server validator, full field palette, pages/canvas/properties, bounded AND/OR rules, undo/redo, autosave recovery, and shared responsive preview renderer are implemented and verified. |
| Phase 3 — PDF layout and generation | **Completed** | Encrypted templates, provider-neutral placements, Syncfusion design adapter, AcroForm discovery, replacement diagnostics, deterministic flattened preview, and evidence footer are implemented. |
| Phase 4 — Mapping, destination, validation, publish | Completed | Frozen governed publication configuration, exact previews, diagnostics, and version-safe publishing are implemented. |
| Phase 5 — Public hosting and uploads | **Completed** | Hosted intake, Cloudflare Turnstile, local ClamAV streaming, durable quarantine, and the PostgreSQL adversarial suite are implemented and verified. |
| Phase 6 — Submission finalization | **Completed** | Durable compound-document finalization, workflow start, receipts, cleanup, and pre/post-commit recovery now pass live PostgreSQL and encrypted filesystem-object-store validation. |
| Phase 7 — Operations and reuse | **Completed** | Submission operations, reuse, invitations, branding, distribution, secure embedding, and custom-domain lifecycle are complete. |
| Phase 8 — Hardening and rollout | **In progress** | Threat-model baseline, anonymous request limiting, security regression coverage, and the WCAG 2.2 AA implementation audit/remediation are complete; scale, resilience, recovery, deployment, rollout, and final human approval remain. |

## Purpose

Contentverse Forms gives a Contentverse customer a secure, branded external
intake surface for its own customers, applicants, vendors, citizens, patients,
or partners. An external respondent completes a published form and optionally
uploads supporting files. One successful submission creates one governed
Contentverse compound document containing:

1. the completed form PDF as the first content item;
2. every supporting upload as a subsequent ordered content item;
3. one Document Type and one validated set of index-field values;
4. one Document Type-controlled document name;
5. one resolved repository destination, including safely created folders; and
6. an optional existing workflow selection.

Forms is an intake channel. It does not replace the existing Workflow Builder.
The form ends when the governed document has been committed; the selected
workflow controls everything that happens afterward.

## Non-negotiable product decisions

- **Forms is a first-class product area**, not hidden under Templates.
- **Templates are reusable starting points**, accessible from Forms.
- **One submission creates one Contentverse document**, not one document per
  uploaded file.
- **The completed form PDF is content item 1.** Supporting uploads retain their
  original formats and follow in configured order.
- **The Document Type is authoritative** for its index schema, required fields,
  field types, multi-file policy, maximum size, and document naming pattern.
- **The form maps values into Document Type fields** but cannot invent index
  fields or bypass `DocumentMetadataValueValidator`.
- **The form owns its intake destination configuration**: base room, optional
  base folder, and an optional index-driven path relative to that base. The
  implementation reuses the existing safe Capture destination-path behavior.
- **Missing destination folders are created atomically and safely.** Repository
  folder names remain PostgreSQL metadata; they never become object-store paths.
- **Workflow remains optional and separate.** A form may select one compatible
  assigned workflow or explicitly select no workflow.
- **Published versions are immutable.** Editing a published form creates a new
  draft. Every submission permanently references the exact published version.
- **Contentverse owns the canonical form model.** Syncfusion types and payloads
  remain adapter formats and do not cross repository, workflow, public API, or
  persistence boundaries.
- **The internal Forms UI must look and behave like Contentverse Next.** It uses
  the existing `AppShell`, semantic tokens, typography, shared components,
  density, tabs, tables, dialogs, icons, and responsive behavior.
- **The public form is customer-facing but not a second design system.** It uses
  the same control grammar and accessibility rules with an approved tenant
  branding layer limited to logo, primary accent, organization name, and footer.

## Goals

1. Let an authorized customer administrator create a responsive web form from
   blank, a customer-owned template, or an existing PDF.
2. Publish the form through a Contentverse-hosted URL; later add invitation
   links, embedding, QR codes, and custom domains without changing the form
   definition or submission contract.
3. Collect typed values, consent, signatures, and bounded supporting files from
   external respondents who do not need Contentverse accounts.
4. Map form values, fixed values, generated values, and safe system values into
   an active Document Type.
5. Resolve the Document Type naming pattern and a safe destination folder path
   only after index validation succeeds.
6. Generate a readable completed PDF and commit it together with supporting
   files through the existing encrypted compound-document service.
7. Provide submission status, receipt/reference, retry, quarantine, operational
   monitoring, audit, and idempotent recovery.
8. Support SaaS and on-premises deployments through the same contracts.

## Explicit non-goals

- Rebuilding workflow decisions, approvals, assignments, timers, escalations,
  or internal task forms inside Form Designer.
- Providing a general-purpose website builder, CMS, survey analytics product,
  payment platform, or arbitrary JavaScript/CSS execution environment.
- Letting anonymous respondents browse Contentverse repositories, Document
  Types, users, rooms, folders, or workflows.
- Flattening every supporting file into one physical PDF or discarding original
  file formats.
- Allowing a form to override Document Type field validation, uniqueness,
  maximum document size, room availability, security, retention, or workflow
  compatibility.
- Storing form submissions or upload bytes directly in PostgreSQL.
- Using original filenames, folder names, index values, or respondent values to
  construct encrypted object-store keys.
- Silently updating a published form, submission, or running workflow after a
  definition changes.

## Current Contentverse foundations to reuse

The implementation must extend existing capabilities instead of introducing a
parallel Forms-specific repository or design system.

### UI foundations

- `docs/ui-design-system.md` is the authoritative visual direction.
- `docs/ui-component-standards.md` defines component sizes and behavior.
- `src/Contentverse.Web/src/index.css` owns semantic tokens and shared classes.
- `AppShell` owns authenticated navigation, tenant context, top bar, global
  search, assistant context, user identity, responsive sidebar, and permissions.
- Existing `page-heading`, `heading-actions`, `admin-panel`, `app-tabs`,
  `admin-data-table`, `field`, `form-error`, `inline-error`, `inline-notice`,
  `status`, `button`, `icon-button`, `dialog`, `admin-loading`, and
  `admin-empty` patterns are the starting point.
- Lucide icons are already standard.
- Syncfusion components use the Tailwind 3 theme and component-scoped style
  imports. Syncfusion Material styling and internal-selector overrides are
  prohibited.

### Document and repository foundations

- `DocumentContentService.CreateAsync` already plans multiple original
  artifacts as multiple ordered content items in one document.
- `documents`, `document_versions`, `document_content_items`, content-item
  versions, revision snapshots, artifacts, and encrypted objects already model
  compound documents.
- `DocumentMetadataValueValidator` and Document Type repositories already own
  typed metadata validation, defaults, required fields, select options,
  uniqueness, and canonical JSON values.
- `CaptureDestinationPath` already validates index placeholders, maximum depth,
  maximum segment length, unsafe values, missing values, and path injection.
- `FindOrCreateFolderPathAsync` already creates missing repository folders under
  a tenant/room/base-folder boundary, uses PostgreSQL transaction advisory locks,
  and prevents duplicate sibling creation during concurrent intake.
- `IEncryptedObjectStore` already supplies chunked AES-256-GCM storage with
  hashes, opaque keys, atomic object writes, and tenant isolation.
- The document job queue and processing workers already provide the pattern for
  durable, retryable, idempotent background work.

### Document Type and workflow foundations

- Document Types already define one current governed definition, room scope,
  metadata fields, naming pattern, `AllowMultipleFiles`, maximum document size,
  and assigned workflow eligibility.
- Document creation already accepts an exact workflow selection and commits it
  with the document.
- The viewer already handles compound content items and Syncfusion PDF form
  fields/signatures.
- Syncfusion React PDF Viewer `34.1.33` is already installed. `FormFields` is
  active in the viewer; Form Designer will add the `FormDesigner` module only
  in the dedicated PDF form-design surface.

## Foundation correction before Forms

Naming behavior is currently split: Document Types contain a naming pattern,
while Capture Profiles also store a channel-specific document name pattern.
Forms must not introduce a third naming engine.

Before Forms finalization is implemented, introduce a provider-neutral shared
`DocumentNamingPolicy` in the repository/document-type boundary:

- Accept the active/frozen Document Type naming pattern.
- Resolve validated Document Type metadata tokens such as `{policyNumber}`.
- Support a small, documented set of system tokens such as
  `{submissionReference}`, `{submittedDate:yyyyMMdd}`, and `{documentTypeCode}`.
- Reject unknown tokens, missing required token values, separators, control
  characters, and names exceeding repository limits.
- Provide a preview endpoint using sample values.
- Return a structured validation result, not only a formatted string.
- Be used by Forms first and then adopted by Capture through a separate,
  backwards-compatible migration milestone.

Existing Capture profiles remain readable. Their current `{date}`, `{sessionId}`,
`{pageCount}`, and `{candidate}` patterns are not silently reinterpreted. A later
explicit migration can map them into approved naming profiles.

## Terminology

| Term | Meaning |
| --- | --- |
| Form | Stable tenant-owned identity shown in the Forms catalog. |
| Form version | Immutable published definition or mutable current draft. |
| Web layout | Responsive external form rendered from the canonical schema. |
| PDF layout | Field placement over a customer-provided PDF template. |
| Publication | Access policy and URL exposing one current published version. |
| Submission | Durable respondent transaction and exact version snapshot. |
| Submission package | The staged form PDF and uploads before document commit. |
| Completed form PDF | First content item generated from the submitted version. |
| Supporting upload | Original external file added as a later content item. |
| Destination pattern | Index-driven folder path relative to a configured base. |
| Submission reference | Tenant-scoped non-secret public receipt identifier. |

## Information architecture and routes

### Authenticated navigation

Add **Forms** under the existing **Operations** navigation group because it is
an operational intake channel used by document managers. Do not add a second
sidebar or a nested Forms application shell.

```text
Operations
  Capture & Scan
  Cloud Import
  Forms
  Processing Jobs
  Advanced Search
```

Authenticated routes:

```text
/forms
/forms/new
/forms/:formId
/forms/:formId/design
/forms/:formId/submissions
/forms/:formId/submissions/:submissionId
/forms/templates
```

`/forms` uses the normal `AppShell`. Form-wide settings remain inside the form
editor; do not create a separate Forms administration shell.

### Public routes

Public routes must be declared before the authenticated catch-all and must not
initialize the authenticated workspace or expose tenant bootstrap data.

```text
/f/:publicationKey
/f/:publicationKey/continue/:resumeToken
/f/:publicationKey/receipt/:receiptToken
```

`publicationKey`, `resumeToken`, and `receiptToken` are high-entropy opaque
values. Raw IDs, tenant IDs, room IDs, form IDs, submission IDs, repository
paths, workflow IDs, and Document Type IDs are not exposed in public URLs.

Later host mapping may serve the same route through a tenant custom domain:

```text
https://forms.customer.example/property-claim
```

The host and slug resolve to the same opaque publication record. They do not
change submission semantics.

## Internal UI specification

### Visual continuity requirement

Forms must look as though it was always part of Contentverse Next. A pull
request is not complete if the screen is functionally correct but visually
resembles a third-party form builder or a separate product.

Required internal UI rules:

- Wrap every authenticated page in the existing `AppShell`.
- Use `access-page`/standard page padding and the existing `page-heading`.
- Use a `24px/32px` page title, Inter, normal Contentverse text colors, and the
  existing white/light-neutral surface model.
- Use one primary action per surface with `.button.button--primary`.
- Use `36px` standard controls, `38px` form inputs, `44px` to `48px` table rows,
  `6px` to `8px` radii, subtle borders, and no heavy shadows.
- Use `app-tabs` for editor sections; do not introduce a large decorative
  stepper, ribbon, gradient header, or floating marketing toolbar.
- Use tables for the Forms and Submissions catalogs.
- Use cards only for the three genuine creation choices and small summary
  metrics, matching existing Contentverse capability/scope cards.
- Use shared compact Radix dialogs for rename, duplicate, archive, pause,
  delete-draft, and publish confirmation.
- Use Lucide `FileInput`, `Files`, `Upload`, `Eye`, `Save`, `Send`, `Copy`,
  `Archive`, `Pause`, `Play`, `ExternalLink`, `ShieldCheck`, and `Settings`
  icons at `16px` or `18px`.
- Use the existing status component for Draft, Published, Paused, Retired,
  Processing, Completed, Needs attention, Quarantined, and Failed.
- No new hard-coded color values when a semantic token exists.
- No nested cards, purple page backgrounds, gradients, glass effects, large
  radii, oversized headings, ornamental illustrations, or separate fonts.
- Every new shared pattern must be added to
  `docs/ui-component-standards.md`; local CSS may provide structure but must
  consume the existing tokens.

### Forms catalog

The default `/forms` screen follows the Document Types catalog pattern:

```text
Forms                                      [Refresh] [New form]
Create and publish secure external document-intake forms

[Forms 18] [Published 11] [Drafts 5] [Needs attention 2]

Organization forms                         [Search forms]
-------------------------------------------------------------------
Form                 Access       Submissions   Status       Updated
Property Claim       Verified     184           Published    Today
Vendor Registration  Public       47            Published    Aug 15
Customer Complaint   Public       12            Paused       Aug 10
```

Use one full-width row selection target with a trailing chevron, identical in
interaction density to Document Types and other administration tables. Row
overflow provides Duplicate, Pause/Resume, Copy link, Archive, and View
submissions only when authorized and valid for the current state.

### Create form dialog

`New form` opens one normal Contentverse dialog. After name and description,
the user chooses one of three start modes:

1. **Blank web form**
2. **Upload PDF**
3. **Use template**

Do not create a multi-page onboarding wizard. The action creates a draft and
opens the editor immediately.

### Form editor shell

The form editor keeps the normal AppShell and heading. Its stable header is:

```text
[Back] Property Damage Claim
Draft · Saved moments ago                  [Preview] [Save] [Publish]
```

Use Contentverse `app-tabs`:

```text
Design | Data mapping | Destination | Access | Review
```

Only the **Design** tab uses a three-pane workspace. Other tabs use the normal
single-column/two-column Contentverse settings layout and `admin-panel` surface.

### Design tab

Desktop layout:

```text
+----------------+--------------------------------+------------------+
| Add fields     | Form canvas                    | Field settings   |
| Search         |                                |                  |
| Basic          | Customer information           | Label            |
| Choice         | [Policy number             ]   | Required         |
| Documents      | [Customer name             ]   | Help text        |
| Agreement      |                                | Validation       |
| Layout         | Supporting documents           | Index mapping    |
|                | [Drop files or browse      ]   |                  |
+----------------+--------------------------------+------------------+
```

- Left palette: `220px` to `252px`, quiet group labels, search, compact rows.
- Canvas: dominant white surface on `--bg-page`, maximum readable form width,
  no decorative browser/device chrome.
- Properties: `300px` to `340px`, visible labels, contextual settings only.
- Pane borders, selection, focus, drag target, and disabled states reuse semantic
  tokens. The selected field uses `--primary-soft`, not a colored glow.
- Drag-and-drop is optional convenience. Keyboard users can select **Add** from
  each palette row and reorder through explicit Move up/Move down controls.
- Autosave is debounced but never hides failures. `Saved`, `Saving`, `Offline`,
  and `Save failed` states appear in the stable header.
- Undo/redo covers the current unsaved editing session.

Tablet collapses the field palette into an Add-fields drawer and properties
into a right overlay. Mobile provides list-based field editing rather than a
compressed three-pane canvas. All functionality remains keyboard accessible.

### Web form fields for the first release

- Short text
- Long text
- Number
- Currency
- Date
- Date/time
- Email
- Phone/text pattern
- Dropdown
- Radio group
- Checkbox group
- Yes/No
- File upload
- Multiple-file upload
- Signature
- Initials
- Consent checkbox
- Heading
- Instructions
- Section
- Page break

Repeating tables, address composites, calculated fields, external lookups, and
document reference fields are later phases. The canonical model reserves them
without exposing incomplete controls.

### PDF form design

PDF-based forms use the existing Syncfusion React PDF Viewer with Tailwind 3.
Add `FormDesigner` to the dedicated design route together with existing
`FormFields`, `Toolbar`, `Magnification`, `Navigation`, `ThumbnailView`, and
required services.

- Do not expose Syncfusion branding, terminology, or raw property dialogs as the
  overall product workflow.
- Keep the Contentverse editor header and tabs around the viewer.
- Use the supported Syncfusion Form Designer toolbar for PDF placement rather
  than recreating PDF field handles.
- Customize the supported toolbar item list to the approved first-release field
  types; do not override Syncfusion internal selectors.
- Translate `formFieldAdd`, move, resize, delete, and property-change events into
  canonical Contentverse field-placement commands.
- Store page-relative placement, stable canonical field key, and presentation
  settings. Syncfusion runtime IDs are not stable domain IDs.
- Existing AcroForm fields may be discovered and offered for explicit mapping.
  Do not automatically map them based only on labels.
- The uploaded template is an immutable encrypted form-version asset. Replacing
  the PDF creates a new draft and requires placement review.

### Data mapping tab

After the user selects an active Document Type, show a compact mapping table:

```text
Index field          Type       Required   Source                 Status
Policy Number        Text       Yes        Form: policyNumber     Mapped
Claim Number         Sequence   Yes        System: sequence       Mapped
Customer Name        Text       Yes        Form: customerName     Mapped
Submission Date      Date/time  Yes        System: submittedAt    Mapped
Submission Source    Select     No         Fixed: External Form   Mapped
```

Allowed sources:

- compatible form field;
- Document Type default;
- fixed value validated against the field type;
- safe system value;
- auto-sequence owned by the normal repository validator;
- calculated value from the bounded form rule engine in a later phase.

Sensitive index fields are labelled and never included in path/name previews,
audit details, public receipts, URLs, or browser logs unless policy explicitly
allows the particular use. The first release rejects sensitive-field use in a
destination path.

### Destination tab

```text
Document Type        [Insurance Claim]
Room                 [Claims]
Base folder          [Incoming]
Folder path pattern  Claims/{policyNumber}/{incidentYear}/{claimNumber}
Workflow             [Claims Processing] or [No workflow]
```

Behavior:

- Only active Document Types available in the selected room are shown.
- `AllowMultipleFiles` must be true when the form contains any upload field or
  when the completed PDF plus any other original would create multiple items.
- The maximum document size validation includes the generated PDF estimate plus
  all uploaded originals; the server enforces the authoritative actual total.
- The folder path is relative to the base folder and uses Document Type field
  keys. It is validated with `CaptureDestinationPath.ValidatePattern`.
- A preview uses entered sample metadata and shows each segment separately.
- Missing values produce a clear publish error; no fallback folder is silently
  chosen after publication.
- The Document Type naming pattern is shown read-only with a resolved preview.
  Form Designer does not define a second document naming pattern.
- The selected workflow must still be assigned and compatible at publish time
  and submission-finalization time.

Example:

```text
Base folder: Incoming
Pattern:     Claims/{policyNumber}/{incidentYear}/{claimNumber}
Preview:     Incoming / Claims / P-108882 / 2026 / CLM-2026-008421
```

### Access tab

First release:

- Public link with CAPTCHA/rate limiting.
- Verified email with one-time code.
- Publication enabled/paused state.
- Optional start/end availability.
- Optional maximum total submissions.
- Tenant-controlled allowed file types and sizes.
- Confirmation title/message and receipt-email toggle.

Later:

- Invitation-only, single-recipient, single-use links.
- Resume later.
- Embed origin allowlist.
- Custom domains.
- QR code download.
- Prefill through server-side invitation claims.

Never prefill sensitive values in query strings or fragment parameters.

### Review and publish tab

The review screen is a flat list of actionable checks grouped by:

- Design and accessibility
- Required field/rule validation
- Document Type/index mapping
- Compound-document allowance and size
- Naming pattern resolution
- Destination path resolution
- Room/folder create permission
- Workflow compatibility
- Access/security policy
- PDF template/placement readiness

Publishing is disabled while any error exists. Warnings require acknowledgement
but do not use a separate wizard. Publish opens the standard compact confirmation
dialog explaining that a new immutable version will become active.

## Public form UI specification

The public respondent must never see the authenticated AppShell, repository
navigation, tenant selector, administration controls, internal IDs, workflow
names, or Document Type terminology.

The public form frame uses:

- the same Inter font, base control heights, `field` label behavior, focus
  treatment, validation placement, radii, and semantic success/error colors;
- a centered white form surface over `--bg-page` with a restrained maximum
  width and no marketing hero layout;
- tenant logo, organization name, approved accent color, privacy/terms links,
  and support contact;
- one primary action per step;
- logical pages only when the form requires them;
- progress text such as `Step 2 of 4`, not an ornamental progress graphic;
- Save/continue only when that access mode is implemented;
- explicit upload progress and per-file retry;
- a review step before final submission for forms with declarations, signature,
  or uploads; and
- a final receipt containing the safe submission reference and received-file
  count, not repository paths or internal IDs.

Tenant accent colors are normalized to an accessible semantic accent set. A
customer-provided value that fails contrast does not override focus, error,
warning, success, or text colors.

## Canonical form definition

Persist a provider-neutral, versioned JSON definition alongside relational
query fields. JSON schema versioning is independent of product release version.

Illustrative shape:

```json
{
  "schemaVersion": "1.0",
  "title": "Property Damage Claim",
  "pages": [
    {
      "pageKey": "claim",
      "title": "Claim details",
      "elements": [
        {
          "elementKey": "policyNumber",
          "kind": "shortText",
          "label": "Policy number",
          "required": true,
          "helpText": "Enter the policy number shown on your policy.",
          "validation": { "maximumLength": 40 }
        },
        {
          "elementKey": "supportingFiles",
          "kind": "fileUpload",
          "label": "Supporting documents",
          "required": false,
          "upload": {
            "maximumFiles": 10,
            "maximumBytesPerFile": 26214400,
            "allowedMediaTypes": ["application/pdf", "image/jpeg", "image/png"],
            "contentItemName": "Evidence_{originalFileName}"
          }
        }
      ]
    }
  ],
  "rules": [],
  "pdfLayout": null
}
```

Do not persist arbitrary HTML, CSS, expressions, JavaScript, SQL, URLs, or
provider component instances in the definition.

## Domain model and persistence

Create `Contentverse.Modules.Forms` with domain models, validators, repository
contracts, publishing rules, submission state transitions, token hashing, and
mapping commands. PostgreSQL infrastructure remains in the existing
infrastructure project.

Use the next available migration numbers at implementation time. Do not reserve
fixed numbers in this plan.

### `forms`

- `form_id uuid primary key`
- `tenant_id text not null`
- `form_code text not null`
- `name text not null`
- `description text null`
- `status text` (`DraftOnly`, `Published`, `Paused`, `Archived`)
- `current_draft_version_id uuid null`
- `current_published_version_id uuid null`
- `row_version bigint not null`
- `created_by`, `updated_by`, `created_at`, `updated_at`
- tenant-scoped case-insensitive uniqueness on `form_code`

### `form_versions`

- `form_version_id uuid primary key`
- `form_id`, `tenant_id`
- `version_number integer not null`
- `lifecycle text` (`Draft`, `Published`, `Superseded`, `Retired`)
- `schema_version text not null`
- `definition_json jsonb not null`
- `definition_hash text not null`
- `pdf_template_object_id uuid null`
- frozen destination configuration: room, base folder, Document Type ID and row
  version, workflow ID/version selection, destination pattern
- frozen mapping JSON and access-policy JSON
- `published_by`, `published_at`, `created_at`, `updated_at`, `row_version`
- unique `(form_id, version_number)`
- at most one mutable draft and one active published version per form

### `form_publications`

- `publication_id uuid primary key`
- `tenant_id`, `form_id`, `current_form_version_id`
- `publication_key_hash text not null`
- `slug text null`
- `access_mode text` (`Public`, `VerifiedEmail`, later `InvitationOnly`)
- `status text` (`Active`, `Paused`, `Expired`, `Revoked`)
- availability window and submission limit
- brand-profile reference, custom-host reference, embed-origin policy
- row version and audit timestamps

Only the hash of opaque public/invitation/resume/receipt tokens is persisted.

### `form_submissions`

- `submission_id uuid primary key`
- `tenant_id`, `form_id`, `form_version_id`, `publication_id`
- `reference text not null`
- `status text`
- encrypted/staged response locator or encrypted sensitive-value envelope
- canonical non-sensitive response JSON where allowed by policy
- respondent verification identity hash/claims, not raw access tokens
- exact destination and mapping snapshot hashes
- generated PDF object/artifact reference until finalization
- resulting `document_id uuid null`
- failure code, safe failure detail, retry count, next attempt
- idempotency key hash
- submitted/created/updated/completed timestamps
- unique tenant reference and idempotency constraints

### `form_submission_uploads`

- `upload_id uuid primary key`
- `submission_id`, `field_key`, `ordinal`
- sanitized display filename and original filename metadata
- declared/detected media type
- expected/committed byte count
- plaintext SHA-256
- encrypted staged object locator
- status (`Pending`, `Uploading`, `Scanning`, `Ready`, `Quarantined`, `Rejected`)
- scan result code, timestamps, row version
- unique `(submission_id, field_key, ordinal)`

If reusable upload chunks are modeled separately, they must follow Capture's
encrypted checkpoint pattern and be removed after consolidation or expiry.

### `form_submission_events`

Append-only operational timeline for public-safe and administrator-visible
submission transitions. Do not use it as a replacement for the central audit
trail. Sensitive response values and filenames are excluded from central audit
details.

### Optional later tables

- `form_templates`
- `form_brand_profiles`
- `form_invitations`
- `form_resume_sessions`
- `form_custom_domains`
- `form_lookup_sources`

Do not create them before the corresponding phase needs them.

## State machines

### Form version

```text
Draft -> Published -> Superseded -> Retired
```

- Only Draft is editable.
- Publishing freezes definition, mappings, access, PDF template, destination,
  and hashes.
- Publishing a later version changes the publication pointer atomically and
  marks the previous version Superseded.
- Existing submissions remain bound to the prior version.

### Publication

```text
Active <-> Paused
Active/Paused -> Expired
Active/Paused/Expired -> Revoked
```

Revoked is terminal. Republishing creates or reactivates through an explicit
audited action; old opaque keys are never reused after revocation.

### Submission

```text
Draft
  -> Uploading
  -> Submitted
  -> Validating
  -> Rendering
  -> Finalizing
  -> Completed

Validating/Rendering/Finalizing
  -> NeedsAttention | FailedRetryable | FailedTerminal

Uploading/Submitted
  -> Expired
```

`Completed` means the Contentverse document transaction committed. A respondent
must not receive a success receipt merely because the browser uploaded data.

## Mapping and validation rules

1. Form field keys are stable after first publication.
2. The server validates every submitted value against the frozen form version.
3. The mapping layer converts to `DocumentMetadataInput` canonical JSON.
4. The existing Document Type validator applies required fields, defaults,
   types, options, auto-sequence, uniqueness, and sensitivity.
5. Name and folder patterns resolve only from the validated canonical result.
6. A mapping may not use an upload field as an index-field scalar.
7. Hidden fields are not automatically trusted. A server-evaluated rule decides
   whether a field is applicable, required, and accepted.
8. Client-provided calculated, hidden, system, fixed, reference, sequence, date,
   or identity values are ignored and recomputed by the server.
9. Publish-time compatibility is repeated at finalization because Document
   Types, rooms, folders, permissions, and workflow assignments can change.
10. The exact form version remains evidence even if finalization requires
    administrator remediation.

## Dynamic destination-path behavior

Reuse `CaptureDestinationPath` and `FindOrCreateFolderPathAsync`; extract them
into a provider-neutral repository filing service only if dependency direction
requires it.

Pattern example:

```text
xyz/{indexField1}/qwerty/{indexField2}
```

Resolved example:

```text
xyz/ABC123/qwerty/Chicago
```

Required behavior:

- Treat `/` or `\` in the pattern as intended segment separators.
- Treat a separator, `.`/`..`, control character, empty value, or overlong value
  inside a resolved index value as invalid, never as another path level.
- Maximum 20 created levels and 255 characters per segment, matching the
  existing repository behavior.
- Validate every token against the selected Document Type at edit and publish.
- Do not allow unresolved tokens or silent fallback values.
- Resolve under one configured room and optional base folder only.
- Revalidate that the base folder remains active and in the same room.
- Use the service actor configured for the form intake boundary, never the
  anonymous respondent, for governed repository mutations.
- Use the existing advisory-lock transaction so concurrent matching submissions
  find or create one folder chain.
- Audit each folder creation through the repository audit boundary and associate
  it with the form submission operation ID.
- Keep logical folder paths separate from opaque encrypted object keys.

## Compound-document assembly

For a successful submission:

```text
Document
  Name: resolved Document Type naming pattern
  Room/folder: resolved destination
  Document Type: frozen/revalidated type
  Index values: canonical validated mapping result
  Content item 1: Completed Form.pdf
  Content item 2: first ready upload from first upload field
  Content item 3: next upload
  ...
  Workflow: exact compatible selection or none
```

Ordering is deterministic:

1. completed form PDF;
2. upload fields in form-definition order;
3. files inside each upload field in committed upload order.

Each upload field may define a bounded content-item display-name pattern such as
`Police_Report_{originalFileName}`. This pattern affects only the content item,
not the overall Contentverse document name or object key. It cannot contain a
path separator.

The completed PDF contains:

- organization/form title;
- submitted display values allowed in the rendered record;
- declaration and consent text from the exact version;
- signature/initial images and signing timestamp where used;
- submission reference and submitted timestamp;
- a supporting-file manifest with safe display filenames and categories; and
- form name, version number, and definition hash in a compact evidence footer.

Web forms render to PDF from a controlled Contentverse template. PDF-layout
forms fill the immutable PDF template through Syncfusion's server-side PDF
library. The final archival policy may flatten the completed copy while the
original published template and submission evidence remain immutable.

Call `DocumentContentService.CreateAsync` once with all originals so it creates
one document revision with multiple content items. Do not create the primary
document and then add uploads one by one; that would expose partial revisions
and amplify audit/version noise.

## Upload architecture

### Public upload flow

1. The public runtime requests a short-lived upload session bound to a draft
   submission, published version, field key, allowed media types, count, and
   remaining byte budget.
2. The API returns an opaque upload capability and server offset.
3. Small files stream once; files at or above the existing Capture threshold
   use durable encrypted `4 MB` checkpoints.
4. Each retry resumes from the authoritative server offset.
5. Completion verifies expected length, plaintext SHA-256, declared type, and
   detected type, then consolidates to one encrypted staged object.
6. Malware/content scanning runs before the upload becomes `Ready`.
7. Submission is accepted only when every required upload is Ready and no upload
   is pending, quarantined, or rejected.
8. Finalization streams staged originals into `DocumentContentService`; it never
   materializes all files in API memory.
9. Successful document commit schedules staged-object cleanup. Terminal or
   abandoned submissions follow an audited retention/cleanup policy.

### Upload policy

- Tenant policy sets absolute maximum file count, per-file size, total
  submission size, and media types. A form can only narrow these limits.
- The initial recommended limits are 20 files per field, 100 files per
  submission, tenant-configured per-file size, and a server-configured total.
- Executables, scripts, archives with executable content, HTML, and ambiguous
  active content are denied by default.
- Filenames are display metadata only and are normalized for length and unsafe
  characters.
- MIME sniffing cannot broaden the allowlist; a mismatch is rejected or
  quarantined.
- Duplicate hashes are recorded but do not automatically discard legitimate
  repeated evidence.
- Image metadata handling and HEIC conversion are explicit later policies; the
  original remains preserved when accepted.

## Public access and security model

### Tenant resolution

Public endpoints resolve tenant and form only through the hashed opaque
publication/invitation token or a verified custom-host mapping. They do not
trust client-supplied tenant headers, tenant query parameters, form IDs, room
IDs, or Document Type IDs.

### Threat controls

- Endpoint-specific rate limits by publication, IP reputation bucket, and
  verified identity where present.
- CAPTCHA/bot challenge for public mode, behind a provider abstraction so SaaS
  and on-prem can use different providers or a tenant-approved self-hosted one.
- Email one-time codes are hashed, short-lived, attempt-limited, single-purpose,
  and delivered through the existing notification worker.
- Same-site cookies or one-time anti-replay tokens protect draft mutation.
- Strict CSP, no arbitrary scripts, and a configured `frame-ancestors` policy.
- Embed mode requires an explicit origin allowlist.
- HTML/rich-text values are not accepted in the first release; instructions are
  stored/rendered as sanitized structured text.
- Uploaded content is never executed or rendered inline before scanning.
- File downloads from submission administration use normal authenticated
  repository authorization after finalization.
- Public receipts expose only safe reference, form title, submitted timestamp,
  and file count unless verified access allows more.
- Access tokens, OTPs, publication keys, resume tokens, signed query values,
  response values, sensitive metadata, and filenames are excluded from logs.
- Central audit events record hashes/IDs and outcomes, not sensitive answers.
- Public endpoints have bounded request bodies, timeouts, cancellation, and
  concurrency controls.
- Availability and anti-abuse controls fail closed for new submissions without
  losing already committed upload checkpoints.

### Service actor

Each publication uses a tenant-owned Forms intake service identity with only the
minimum rights required to create the configured Document Type in the configured
room/base destination and start the selected workflow. The respondent never
receives those permissions. Publishing verifies the effective rights; finalizing
revalidates them. Revoking rights moves affected submissions to Needs Attention.

## API surface

All APIs require OpenAPI documentation, explicit request limits, ProblemDetails
errors with stable codes, cancellation, audit, and contract tests.

### Authenticated management APIs

```text
GET    /api/forms
POST   /api/forms
GET    /api/forms/{formId}
PATCH  /api/forms/{formId}/draft
POST   /api/forms/{formId}/duplicate
POST   /api/forms/{formId}/preview
POST   /api/forms/{formId}/validate
POST   /api/forms/{formId}/publish
POST   /api/forms/{formId}/pause
POST   /api/forms/{formId}/resume
POST   /api/forms/{formId}/archive
GET    /api/forms/{formId}/versions
GET    /api/forms/{formId}/submissions
GET    /api/forms/{formId}/submissions/{submissionId}
POST   /api/forms/{formId}/submissions/{submissionId}/retry
POST   /api/forms/{formId}/submissions/{submissionId}/resolve
GET    /api/forms/destination-options?roomId=...
POST   /api/forms/patterns/preview
```

Use row-version concurrency on form/draft/publication mutations.

### Public APIs

```text
GET    /api/public/forms/{publicationKey}
POST   /api/public/forms/{publicationKey}/verification/start
POST   /api/public/forms/{publicationKey}/verification/confirm
POST   /api/public/forms/{publicationKey}/submissions
PATCH  /api/public/forms/{publicationKey}/submissions/{draftToken}
POST   /api/public/forms/{publicationKey}/submissions/{draftToken}/uploads
HEAD   /api/public/forms/{publicationKey}/submissions/{draftToken}/uploads/{uploadToken}
PUT    /api/public/forms/{publicationKey}/submissions/{draftToken}/uploads/{uploadToken}
POST   /api/public/forms/{publicationKey}/submissions/{draftToken}/uploads/{uploadToken}/complete
DELETE /api/public/forms/{publicationKey}/submissions/{draftToken}/uploads/{uploadToken}
POST   /api/public/forms/{publicationKey}/submissions/{draftToken}/submit
GET    /api/public/forms/{publicationKey}/receipts/{receiptToken}
```

Opaque capability tokens bind every public mutation to publication, form
version, submission, field, upload, expiry, and allowed action.

## Permissions, feature flag, and licensing

Add fine-grained permissions rather than treating every tenant administrator as
an unrestricted forms operator:

- `forms.view`
- `forms.manage`
- `forms.publish`
- `forms.submissions.view`
- `forms.submissions.retry`
- `forms.branding.manage` (later)
- `forms.domains.manage` (later)

Repository destination selection additionally requires the existing effective
repository create/manage permission at the configured location. Public
finalization uses the scoped service actor described above.

Add:

- feature flag: `forms.external-intake`
- licensed feature code: `forms.external-intake`

The API is authoritative. Hidden navigation alone is not entitlement control.
Record tenant-scoped feature usage for active publications, submissions,
completed documents, upload bytes, and failures without recording response data.

## Audit events

Add explicit audit actions or stable event names for:

- `form.created`
- `form.draft.saved`
- `form.version.published`
- `form.publication.paused`
- `form.publication.resumed`
- `form.publication.revoked`
- `form.archived`
- `form.template.created`
- `form.submission.started`
- `form.submission.submitted`
- `form.submission.completed`
- `form.submission.failed`
- `form.submission.retry_requested`
- `form.submission.resolved`
- `form.upload.completed`
- `form.upload.quarantined`
- `form.destination_folder.created`
- `form.document.created`

Audit details include tenant, actor/service actor, form and exact version,
publication, submission ID/reference, resulting document ID, destination folder
ID, workflow/version when selected, outcome, operation/trace ID, counts, hashes,
and safe error code. They exclude raw answers, tokens, OTPs, signature images,
sensitive field values, and file bytes.

## Background processing and reliability

Introduce durable jobs using the existing queue contract:

- `RenderCompletedFormPdf`
- `ScanFormSubmissionUpload` (or reuse the approved malware scanning job)
- `FinalizeFormSubmission`
- `ExpireFormSubmissionDrafts`
- `CleanupFormSubmissionStaging`
- `SendFormReceipt`

Initially place handlers in the closest existing worker (`Document` for PDF
render/finalization and `Notification` for mail). Create a dedicated
`Contentverse.Worker.Forms` only when isolation, scaling, or deployment evidence
requires it; do not add a worker solely for naming symmetry.

Every job must:

- claim with a lease;
- be idempotent by tenant/submission/job type;
- resume after process restart;
- use bounded streams and concurrency;
- distinguish retryable, needs-attention, quarantined, and terminal failures;
- retry transient failures with bounded backoff;
- dead-letter repeated failures;
- preserve the exact form-version/configuration snapshot;
- avoid duplicate document creation through a unique finalization ownership key;
- link the resulting document before marking Completed; and
- clean staged objects only after durable commit evidence exists.

If the worker crashes after the document commits but before the submission row
updates, recovery must find the document by an immutable form-submission marker
and link it instead of creating another document. Follow Capture's finalized
document recovery pattern.

## Observability and administration

### Submission administration

The form's **Submissions** tab uses the normal Contentverse table:

```text
Reference       Submitted       Files   Status           Document
FRM-2026-00421  Today 10:42     5       Completed        Open
FRM-2026-00420  Today 10:31     2       Processing       —
FRM-2026-00419  Today 09:58     3       Needs attention  Review
```

Opening a submission shows a flat operational detail layout:

- safe submission summary;
- exact form/version/publication;
- processing timeline;
- upload names, sizes, hashes, scan status, and category;
- resolved/missing index mapping;
- resolved destination preview;
- resulting document link;
- workflow selection/outcome;
- safe failure and authorized retry/resolve action;
- central audit link.

Do not build a parallel document viewer inside Forms. Once completed, **Open
document** navigates to the existing viewer.

### Health endpoint and Processing Jobs

Add a tenant-scoped Forms intake health endpoint and integrate form jobs into
the existing Processing Jobs surface:

- active publications;
- drafts/uploads awaiting expiry;
- rendering/finalization queue depth and oldest age;
- completed/failed/quarantined counts;
- staged encrypted bytes;
- malware scanner availability;
- receipt-delivery failures;
- dead letters and recent safe error codes.

Metrics must be bounded by tenant and must not label by form field values,
respondent email, filename, or public token.

## Phased implementation

Each phase ends with build, unit, integration, contract, accessibility, and
visual verification appropriate to its scope. Do not begin public intake before
the frozen-version, token, upload, and finalization invariants are tested.

### Phase 0 — Shared governance and naming foundation

Objective: remove ambiguity before Forms creates documents.

Deliverables:

1. Document the shared naming-token grammar and invalid-character behavior.
2. Implement provider-neutral `DocumentNamingPolicy` and preview validation.
3. Preserve existing Capture naming behavior; add compatibility tests.
4. Expose active Document Type details/mappings needed by Forms without leaking
   persistence models.
5. Confirm `DocumentContentService.CreateAsync` creates one document with the
   form PDF and N supporting originals in deterministic order.
6. Extract/reuse `CaptureDestinationPath` through an appropriate shared
   repository filing contract if Forms cannot depend on Capture.
7. Add tests for safe folder creation, concurrency, missing token, injection,
   base-folder validation, and same-room enforcement.
8. Define Forms permissions, feature flag, licensed feature, and service actor.

Exit criteria:

- One shared naming implementation is ready for Forms.
- A test proves one API/service command creates one compound document with the
  expected ordered items and metadata.
- A test proves two simultaneous identical path resolutions create one folder
  chain.
- Existing Capture tests remain green.

### Phase 1 — Forms domain, persistence, and catalog UI

Objective: establish versioned tenant-owned Forms with native Contentverse UI.

Deliverables:

1. Add `Contentverse.Modules.Forms` domain/contracts/validators.
2. Add migrations for `forms`, `form_versions`, and `form_publications` with
   tenant boundaries, row versions, immutable version constraints, and indexes.
3. Add authenticated catalog/create/read/save/duplicate/archive APIs.
4. Add React models, API hooks, lazy routes, permission route, feature gating,
   and Forms navigation under Operations.
5. Build `/forms` catalog matching the Document Types table/panel patterns.
6. Build the New form dialog with Blank, Upload PDF, and Template choices;
   Template may show `Coming later` until Phase 7 rather than a dead control.
7. Build the editor header and empty tab surfaces using AppShell/app-tabs.
8. Add audit events, optimistic concurrency, loading/empty/error/permission
   states, responsive behavior, and baseline screenshots.

Exit criteria:

- An authorized user creates, saves, duplicates, lists, opens, and archives a
  draft without any public endpoint.
- An unauthorized user cannot access APIs by calling them directly.
- Desktop/tablet/mobile screenshots pass against the approved visual baseline.
- No new font, palette, shell, generic button system, or card system exists.

### Phase 2 — Responsive web form designer and preview

Objective: build the canonical no-code designer without submission side effects.

Deliverables:

1. Define JSON schema `1.0` and migration/validation registry.
2. Build field palette, canvas, contextual properties, ordering, page/section
   structure, keyboard operations, undo/redo, and debounced explicit autosave.
3. Implement first-release field types and server-side definition validation.
4. Implement basic server-evaluable rules: Show/Hide, Enable/Disable, and
   Required/Optional with simple AND/OR conditions and no arbitrary expressions.
5. Build Contentverse-owned responsive renderer used by designer preview and
   later public runtime.
6. Add desktop/tablet/mobile preview and local sample values.
7. Add WCAG checks for labels, duplicate keys, keyboard order, hidden required
   fields, choice-group labels, error summary targets, and color-independent
   status.
8. Add autosave conflict/recovery and unsaved-change navigation behavior.

Exit criteria:

- A keyboard-only user can build, reorder, edit, preview, and save a form.
- Server validation rejects malformed or unsupported definition JSON even when
  bypassing the browser.
- Preview and public renderer use the same rendering components and rules.
- UI remains visually native at all supported widths.

Implementation result (completed 2026-08-18):

- Added the canonical `1.0` schema registry, migration boundary, stable-key and
  element/rule validation, bounded validation settings, and server-side rule
  evaluator. Draft saves and dedicated validation/preview APIs share this
  authority, preventing browser-only enforcement.
- Added the native three-region designer with searchable click/drag palette,
  pages, field ordering, contextual properties, choices, upload limits,
  validation, conditional AND/OR rules, keyboard operations, undo/redo, and
  debounced autosave with conflict recovery and navigation protection.
- Added the shared Contentverse renderer and desktop/tablet/mobile preview with
  local sample values. The renderer is provider-neutral and is the component
  boundary to be reused by the Phase 5 public runtime.
- Verified the production web build, an isolated API compile, and all 15 Forms
  module tests. Authenticated screenshot baselines remain part of the broader
  staged accessibility/visual regression gate in Phase 8.

### Phase 3 — PDF form designer and completed-PDF rendering

Objective: support existing customer PDFs without making Syncfusion the domain.

Deliverables:

1. Add encrypted PDF template upload to the form draft/version boundary.
2. Add the dedicated Syncfusion PDF design surface using Tailwind 3 and
   `FormDesigner`/`FormFields`.
3. Translate Syncfusion field events and bounds into canonical PDF placement.
4. Discover existing AcroForm fields and provide explicit map/import review.
5. Add PDF template replacement with placement diagnostics.
6. Implement background `RenderCompletedFormPdf` for both web and PDF layouts.
7. Include evidence footer, reference, version/hash, submitted timestamp,
   consent/signature, and supporting-file manifest.
8. Verify flattening policy and original-template preservation.

Exit criteria:

- A customer can upload a PDF, place/map supported fields, preview it, and
  generate a deterministic completed PDF from test data.
- Provider IDs do not appear in database/public contracts.
- Syncfusion UI stays inside the Contentverse editor shell and uses the approved
  component theme without internal CSS overrides.

Implementation result (completed 2026-08-18):

- Added encrypted, tenant-scoped PDF-template storage on mutable draft versions,
  including file-signature validation, size/page limits, SHA-256 metadata,
  optimistic concurrency, replacement cleanup, and audit events. Published form
  versions remain immutable.
- Added a lazily loaded PDF design surface inside the existing Contentverse form
  editor. It uses Syncfusion `FormDesigner` and `FormFields` only as the viewer
  adapter; saved field keys, page numbers, normalized bounds, source mappings,
  and replacement status remain provider-neutral canonical JSON.
- Added AcroForm discovery and explicit source-field mapping, click-to-place and
  draw-to-place behavior, move/resize/property/remove synchronization, template
  replacement review diagnostics, and completed-PDF sample preview.
- Added deterministic server rendering that fills mapped fields or draws values
  at canonical placements, flattens the result, preserves the original encrypted
  template, and adds the submission reference, submitted time, exact version,
  definition hash, and supporting-file manifest as evidence.
- Verified all 17 Forms module tests, all 100 API tests, the production web build,
  the API build with zero warnings, PDF structure/flattening, and a rendered A4
  visual sample. The development sample shows Syncfusion's trial watermark;
  production rendering requires the deployed Syncfusion license key.
- The renderer is ready for the durable submission job. Queueing it from a real
  submission is intentionally wired in Phase 6, when the frozen publication,
  response, uploads, and idempotent finalization record exist.

### Phase 4 — Document Type mapping, destination, and publish validation

Objective: freeze a complete governed publication configuration.

Deliverables:

1. Build Document Type selection and typed index-field mapping.
2. Support form, fixed, safe-system, default, and auto-sequence mapping sources.
3. Build destination room/base-folder selection and safe path-pattern editor.
4. Add shared name/path preview with sample values.
5. Add compatible workflow/no-workflow selection using existing assignment
   rules and exact workflow version.
6. Enforce `AllowMultipleFiles`, max size, room scope, base folder, mapping,
   naming, destination, and workflow requirements.
7. Build Review tab diagnostics and Publish confirmation.
8. Freeze definition, assets, mapping, destination, access policy, hashes, and
   exact dependencies into an immutable published version.

Exit criteria:

- Publishing fails for any unmapped required field, invalid name/path token,
  incompatible type, unavailable room/folder, single-file Document Type,
  incompatible workflow, or inaccessible service destination.
- The UI previews the exact name and logical folder chain.
- Updating a published form creates a new draft without changing prior versions.

### Phase 5 — Public hosting, verification, and secure uploads

Objective: accept an external submission into encrypted staging without creating
a repository document yet.

Deliverables:

1. Add anonymous public route and minimal public bootstrap separated from the
   authenticated workspace.
2. Add publication token hashing, rotation/revocation, availability, pause, and
   access-mode enforcement.
3. Add Public and Verified Email access modes, OTP delivery, CAPTCHA abstraction,
   and rate limiting.
4. Add submission draft state and opaque mutation capability.
5. Add encrypted streaming/chunked uploads, resume, progress, per-file retry,
   allowlist, detected type, hash, scan/quarantine, and expiry.
6. Add public renderer, multi-step progress, review, accessible validation
   summary, signature/consent, and upload UI.
7. Add submission idempotency and final Submit command that freezes the answers
   and queues validation/rendering.
8. Add public-safe error pages for unavailable, paused, expired, verification
   failed, upload rejected, and temporary processing failure.

Exit criteria:

- An external user without a Contentverse account can complete a published
  form and upload allowed files through an opaque URL.
- Cross-tenant token substitution, field tampering, count/size bypass, path
  injection, replay, upload-offset tampering, and unscanned submission tests fail
  closed.
- No repository document is created from an incomplete/unsubmitted form.

Implementation progress (2026-08-18):

- Added migration `0119_form_public_submissions_postgresql.sql` for tenant-bound,
  expiring submission drafts and encrypted staging-object metadata. The draft
  mutation secret and publication secret are stored only as SHA-256 hashes.
- Added an anonymous `/api/public/forms/{opaque-key}` boundary which resolves the
  tenant only after a global opaque-key hash match and enforces publication state,
  availability window, version, and submission limit without trusting tenant data
  from the browser.
- Added Public and Verified Email starts. Verified Email uses a six-digit,
  attempt-limited, expiring challenge delivered through the existing durable email
  queue, followed by a separate short-lived verification capability.
- Added 24-hour submission drafts, opaque mutation capability, partial answer
  saving, frozen-version field allowlisting, conditional required-field validation,
  and an idempotent final Submit transition. Submit creates no repository document.
- Added encrypted streaming staging uploads through `IEncryptedObjectStore`, with
  canonical field validation, configured count/size/media allowlists, server caps,
  filename normalization, basic file-signature detection, SHA-256 evidence, and a
  fail-closed rule that prevents submission while any upload is not Ready.
- Added the unauthenticated `/f/{opaque-key}` responsive customer page outside the
  Contentverse workspace shell. It reuses the canonical form renderer and current
  Contentverse colors, typography, fields, buttons, notices, and mobile behavior.
- API compile and the production web build pass with zero compile errors.
- Added migration `0120_form_public_access_and_resumable_uploads_postgresql.sql`.
  OTP challenges, one-time verification capabilities, and rate windows now live in
  PostgreSQL, survive API restarts, and work consistently across API nodes. OTP
  codes use a challenge-specific 100,000-iteration PBKDF2 hash; IP addresses and
  public secrets are not stored in plaintext.
- Replaced the hosted page's one-shot transport with a resumable protocol: initialize
  an upload, send encrypted 4 MB chunks at the server-authoritative next offset,
  and complete into one encrypted staging object. Exact chunk replays are
  idempotent, conflicting offset replays fail, the assembled length and detected
  signature are revalidated, and temporary encrypted chunk objects are removed.
- Added visible per-file progress and three-attempt automatic retry. A lost response
  can safely replay the same chunk because the server compares offset, length, and
  plaintext SHA-256 before acknowledging it.

Phase 5 exit criteria are met. Deployment-specific Turnstile keys, hostname
allowlists, and a private signature-updated `clamd` service remain operator-owned
production configuration rather than application implementation.

Staging safety progress (2026-08-18):

- Added migration `0121_form_upload_scanning_and_retention_postgresql.sql` with
  durable scan attempts, retry scheduling, leases, terminal scan evidence, and
  cleanup indexes.
- Upload completion now produces `Quarantined`, never `Ready`. A leased background
  sweep decrypts the bounded staging object only for the registered local
  `IFormMalwareScanner`; Clean promotes it to Ready, infected rejects it, and
  scanner unavailability leaves it quarantined with exponential retry.
- The default adapter deliberately makes no external network transfer and fails
  closed. An explicit development-only clean bypass exists but is disabled by
  default and is accepted only in the Development environment.
- Added periodic expiry handling for drafts, uploads, OTP challenges, verification
  capabilities, rate windows, final staging objects, and incomplete chunk objects.
  Object deletion completes before its database locator is removed.
- Added capability-protected upload status and cancellation endpoints. The public
  UI shows transport progress separately from security scanning, reports rejection,
  and lets the respondent cancel an unfinished or quarantined upload.

Respondent completion progress (2026-08-18):

- Added migration `0122_form_submission_completion_preferences_postgresql.sql`
  so the frozen submit command durably records the respondent's receipt preference
  for Phase 6 delivery after the repository document commits.
- Added a mandatory save-and-review step before final submission, with safe answer
  formatting, Ready supporting-file summary, Back to form, and an explicit
  Confirm and submit action. The configured confirmation title/message now powers
  the success state.
- Replaced signature placeholders with responsive mouse, pen, and touch capture plus
  a typed electronic-signature option. Drawings persist normalized bounded strokes,
  not image blobs; the server rejects malformed, excessive, out-of-range, or
  incomplete signature payloads.
- Added a receipt-email opt-in only when the published access policy enables it.
  This records intent but deliberately sends no success receipt before Phase 6
  completes the Contentverse document.
- Added `IFormCaptchaVerifier` and a default fail-closed implementation. CAPTCHA is
  bypassed only when the tenant-wide requirement is off; enabling the requirement
  without an approved provider returns a public-safe unavailable response.
- Added the production Cloudflare Turnstile adapter and hosted widget. Siteverify
  validation enforces the fixed `contentverse_form` action, optional exact hostname
  allowlisting, the 2,048-character token bound, single-use widget reset, bounded
  outbound timeouts, and safe rejected-versus-unavailable responses. The secret key
  never crosses the server boundary.
- Added a local ClamAV `clamd` adapter using the framed `INSTREAM` protocol. It
  streams bounded decrypted staging content in configurable chunks, maps only
  `OK` and `FOUND` to terminal verdicts, and leaves connection, timeout, size, and
  protocol failures quarantined for durable retry. Port 3310 is never exposed by
  Contentverse and no uploaded content is sent to a cloud malware service.
- Added deployment configuration and verification guidance in
  `docs/forms-public-security-adapters.md`.
- Replaced raw server messages in the hosted page with stable, respondent-safe
  guidance for validation, pending scans, unavailable forms, OTP, CAPTCHA, and
  retryable failures.

Adversarial security verification progress (2026-08-18):

- Extracted capability hashing/comparison, response validation, signature bounds,
  and resumable-upload offset/replay decisions into shared production policies so
  endpoint, repository, and test behavior cannot drift.
- Added focused tests for publication/capability substitution, OTP binding,
  unknown-field injection, partial-versus-final required validation, malformed and
  out-of-range signatures, exact chunk replay, conflicting replay, gaps, overlap,
  overflow, and content-hash mismatch. The Forms module suite passes 33 of 33 tests.
- Added a conditional PostgreSQL integration test covering durable rate limits,
  single-use verification capabilities, quarantine enforcement, Clean-to-Ready
  promotion, and exact final-submit idempotency. The API test project builds with
  zero warnings and errors. All three Forms PostgreSQL integration tests passed
  against the isolated migrated schema on 2026-08-18.
- Added eight adapter tests covering accepted, rejected, unavailable, wrong-host,
  and wrong-action Turnstile responses plus ClamAV byte streaming, clean/infected
  verdicts, and daemon unavailability. All eight pass.
- Phase 6 receipt delivery remains intentionally outside Phase 5: no receipt is
  sent and no repository document is created until durable finalization commits.

### Phase 6 — Finalization into one Contentverse document

Objective: turn the submitted package into the exact governed compound record.

Deliverables:

1. Implement durable validation/render/finalization jobs and recovery markers.
2. Revalidate frozen form schema, mappings, active Document Type, room scope,
   metadata, uniqueness, multi-file policy, actual total size, base folder,
   service actor, and workflow compatibility.
3. Resolve the Document Type-controlled name from canonical metadata.
4. Resolve and atomically find/create the destination folder chain.
5. Render the completed form PDF.
6. Stream the PDF first and Ready uploads afterward in deterministic order into
   one `DocumentContentService.CreateAsync` command.
7. Commit one document/revision with classification and exact workflow
   selection, then start workflow through the existing governed path.
8. Link the document to the submission, mark Completed, issue receipt token,
   send optional receipt email, and clean staging.
9. Recover idempotently when a crash occurs before or after document commit.

Exit criteria:

- One submission produces exactly one Contentverse document.
- Content item 1 is the completed form PDF; all uploads follow in configured
  order and original format.
- Document Type/index values, name, folder, workflow, hashes, and audit are
  correct.
- A crash/retry cannot create a duplicate document.
- Respondent success is returned only after durable document commit.

Implementation progress (2026-08-18):

- Added migration `0123_form_submission_finalization_postgresql.sql` with durable
  leases, attempts, retry scheduling, safe failure codes, resulting document and
  version linkage, destination linkage, completion time, and staging-cleanup state.
- Added a leased finalization worker with bounded batches and exponential retry.
  The submission ID is also the requested document ID, providing a deterministic
  idempotency boundary. A retry after repository commit detects and adopts the
  existing document instead of creating another version or document.
- Revalidates the frozen Document Type row version, active room scope, canonical
  metadata, required values, uniqueness hashes, total package size, active base
  folder, and exact assigned workflow version before repository creation.
- Reserves auto-sequence values before resolving the Document Type naming pattern
  and destination pattern. The existing document commit path accepts only positive
  pre-reserved sequence values, while all other intake paths retain atomic sequence
  generation inside the repository transaction.
- Reuses `RepositoryFilingPath` and the existing advisory-lock-backed
  `FindOrCreateFolderPathAsync`, so paths such as
  `xyz/{indexField1}/qwerty/{indexField2}` create or reuse one safe folder chain.
- Generates `Completed Form.pdf` for both uploaded-PDF forms and forms designed
  entirely in the web designer. It then creates one compound document with that
  PDF first and clean supporting files ordered by form field, upload time, and ID.
- Commits classification and frozen workflow selection through
  `DocumentContentService.CreateAsync`, queues the durable document-created
  workflow start, and attempts immediate start without weakening retry behavior.
- Deletes encrypted staging objects only after the document exists, atomically
  links the result and marks the submission Completed, and hands expired staging
  rows to the existing retention reconciliation sweep.
- Added capability-protected 30-day receipt status. The hosted page shows a
  processing state until durable document commit, then displays the configured
  success content and stable submission reference. Verified-email respondents
  can receive an idempotently queued completion receipt.
- Added safe completion/failure audit events without storing answers, tokens,
  signatures, sensitive index values, or file contents in audit metadata.
- Removed nested transaction statements from Forms migrations `0119` through
  `0123`; the database migrator already owns each migration transaction. A clean
  isolated PostgreSQL schema now migrates successfully through `0123` using the
  normal migrator and records every checksum in its ledger.
- Added an opt-in live PostgreSQL test that drives the public HTTP contract from
  bootstrap through answers, encrypted upload, malware-scan readiness, submit,
  receipt polling, and finalization. It verifies one document/revision, the
  generated PDF plus supporting file, canonical metadata, the resolved
  `customers/AdaCorp/1` folder path, `FORM-AdaCorp-1` naming, exact workflow
  start, one idempotent receipt-email job, and expired staging ownership.
- The same live test injects an expired Processing lease before commit and a
  lost-link Processing state after commit. Both recover to Completed, attempts
  advance, and document, revision, content-item, workflow-instance, and email-job
  counts remain unchanged. The test passed against PostgreSQL and the encrypted
  filesystem provider on 2026-08-18.
- Forms tests pass 36 of 36; Syncfusion template and web-form PDF tests pass 2 of
  2; API compilation and the production web build pass.

Phase 6 exit criteria are met. Follow-on operational work belongs to Phase 7:

- Add administrator retry/resolution UI and operational job visibility in Phase 7;
  terminal failures already enter `NeedsAttention` and are audit-visible.

Local environment note: the existing shared development database was deliberately
left unchanged because its migration ledger reports pre-existing checksum drift for
`0113_workflow_document_version_handoff_postgresql`. Phase 6 was validated in the
separate `forms_phase6_test` schema instead of bypassing or rewriting that ledger.

### Phase 7 — Submission operations, templates, invitations, and branding

Objective: make Forms operationally reusable and customer-deployable.

Implementation progress (2026-08-18):

- Completed the tenant-scoped submission list with form, status, failure-code,
  reference, and respondent search/filtering.
- Completed submission detail with upload status, resulting-document link, and a
  redacted operational timeline that does not expose submitted answers.
- Completed row-version-protected retry from `NeedsAttention` and governed
  acknowledgement of an already committed document; both actions write the
  immutable Forms operation ledger and the central audit trail.
- Completed form finalization and quarantined-upload visibility in the existing
  Processing Jobs surface, including queue health, automatic refresh, and direct
  navigation to the relevant form's Submissions tab.
- Added PostgreSQL migration `0124_form_submission_operations_postgresql.sql`
  and a repeatable live PostgreSQL integration test covering list, invalid
  resolution rejection, retry, job visibility, committed resolution, and
  timeline history.
- Reused the existing Contentverse shell, tabs, panels, table density, status
  treatments, semantic tokens, and responsive breakpoints; no separate Forms UI
  language was introduced.
- Completed Save as template and Create from template with tenant-scoped,
  immutable snapshots of the form definition, mapping, access policy,
  destination, exact workflow reference, and PDF metadata. New forms are
  independent drafts, while encrypted PDF objects remain safely reference-aware.
- Added migration `0125_form_reusable_templates_postgresql.sql`, audited template
  creation APIs, the template picker inside the existing New form dialog, and a
  live PostgreSQL test for tenant isolation, immutability, snapshot independence,
  governance preservation, and PDF-backed template reuse.
- Completed Invitation only publication mode with tenant-authorized creation,
  email delivery, immediate copy-link action, expiry, optional single-use policy,
  revocation, recipient binding, and server-side prefill validated against the
  frozen published definition.
- Invitation capabilities are hashed at rest. Single-use consumption is
  row-locked, the invited mailbox must pass a rate-limited six-digit verification,
  prefill is withheld until that verification succeeds and is then inserted
  atomically into the encrypted draft, and a
  separate 24-hour access capability permits the existing upload/submit pipeline
  without revealing the publication key or placing prefill values in the URL.
- Added migration `0126_form_invitations_postgresql.sql`, the existing-style
  Access-tab invitation panel, invited-customer route, audit actions, cleanup,
  and live PostgreSQL coverage for replay prevention, revocation, invalid prefill,
  recipient normalization, and short-lived access resolution.
- Completed one reusable tenant customer-brand profile in the existing Forms
  Access tab. Administrators set the organization name, constrained primary
  color, optional support message/link, and an encrypted PNG/JPEG logo once;
  the readable foreground is selected automatically and HTTPS is required for
  support links.
- New publications attach the tenant profile automatically, avoiding an extra
  publication choice. Public and invitation-only forms render the organization
  identity, accent, protected logo, and support footer while the authenticated
  Contentverse shell remains unchanged. Existing publications can opt in by
  republishing once.
- Added migration `0127_form_brand_profiles_postgresql.sql`, optimistic
  concurrency, protected public logo delivery, signature/size/media validation,
  replaced-object cleanup, central audit events, and unit coverage for accessible
  foreground selection and safe support links.
- Completed persistent general-link distribution in the existing Access tab with
  Copy, Open form, Download QR, and deliberate Replace link actions. The same
  sharing panel is available after reopening a published form; invitation-only
  publications continue to use recipient-specific invitation links instead.
- Public capabilities remain SHA-256 hashed for runtime lookup. Authorized link
  recovery uses tenant/form-bound ASP.NET Data Protection ciphertext backed by
  the configured durable key ring, so PostgreSQL does not store the public key
  in plaintext. Replacing a link atomically revokes the previous URL and QR code,
  uses optimistic concurrency, and writes the central audit trail.
- Added migration `0128_form_publication_distribution_postgresql.sql`, legacy
  publication upgrade handling, and server-generated downloadable SVG QR codes
  that encode the browser-visible public origin rather than assuming the API and
  web application share a host.
- Completed secure website embedding in the existing Share with customers panel.
  Administrators enter exact origins one per line and receive a copyable iframe
  snippet only after the allowlist is saved. Wildcards, paths, credentials,
  query strings, non-web schemes, and non-local HTTP origins are rejected;
  origins are normalized, deduplicated, capped at 20, concurrency protected,
  and centrally audited.
- The iframe points to a small API-served embed shell because the React client
  and API can be deployed on separate origins. That shell resolves the same
  opaque active publication, rejects invitation-only or unconfigured embeds,
  emits a publication-specific `frame-ancestors` CSP, applies no-store,
  nosniff, referrer, permissions, and sandbox restrictions, and frames the
  normal hosted form without changing submission semantics.
- Reused the `embed_origins_json` publication column reserved in migration
  `0117_forms_catalog_foundation_postgresql.sql`; added server validation and
  unit coverage for normalization, local development, wildcard/path/credential
  rejection, and insecure remote HTTP rejection.

- Completed reusable tenant custom domains in the existing Share with customers
  panel. Setup is a short add-domain, copy DNS records, verify, and assign flow;
  one verified domain can be reused by many forms.
- Ownership uses a unique TXT challenge resolved through a fixed DNS-over-HTTPS
  endpoint. Hostnames reject IP addresses, localhost, wildcards, malformed
  labels, paths, and schemes, and global hostname uniqueness prevents
  cross-tenant takeover.
- Added migration 0129, optimistic concurrency, central audit events, and an
  explicit disable operation that atomically detaches every assigned publication.
- DNS verification moves a host into certificate pending. The deployment ingress
  or certificate manager receives traffic through the configured
  Forms:CustomDomains:CnameTarget; Contentverse's HTTPS probe triggers on-demand
  ingress issuance where supported and activates routing only after a
  hostname-valid certificate is observed.
- Certificate expiry and HTTPS health are checked continuously without following
  redirects or connecting to loopback, link-local, private IPv4, or private IPv6
  destinations. Three consecutive failures degrade the host and stop custom-host
  routing while the opaque Contentverse hosted link remains available.
- Active custom-host requests resolve by exact hostname plus published slug,
  recover the same tenant/form-bound protected publication capability, and serve
  a no-store, CSP-restricted iframe shell over the canonical Contentverse origin.
  Submission, uploads, generated form PDF, supporting files, filing path, naming,
  and workflow behavior therefore remain identical on both URLs.
- Added unit coverage for hostname/origin normalization and rejection. The web
  production build, Release API build, and all 57 Forms tests pass.

Deliverables:

1. Build submission table/detail/timeline, resulting-document link, retry, and
   governed resolution for Needs Attention.
2. Integrate form jobs/health into Processing Jobs and tenant diagnostics.
3. Add Save as template and Create from template with immutable template
   snapshots; no inheritance or silent downstream update.
4. Add invitation-only links, prefill claims stored server-side, one-use/expiry,
   revoke, and verified recipient enforcement.
5. Add reusable tenant brand profile with constrained accessible customization.
6. Add copy link, send invitation, and QR-code actions.
7. Add embed mode with explicit origin allowlist and CSP.
8. Add custom-domain verification, certificate automation, host routing, renewal
   health, and safe fallback only after hosted links are stable.

Exit criteria:

- Operations can identify and recover failures without database access.
- Templates copy definitions/assets without coupling future changes.
- Invitation prefill never appears in URL parameters.
- Embedded/custom-domain forms maintain the same security and submission
  contract as Contentverse-hosted forms.

### Phase 8 — Hardening, scale, accessibility, and GA

Objective: prove production readiness for SaaS and on-premises customers.

Implementation progress (2026-08-18):

- Completed the initial full Forms threat model and security control review in
  forms-security-threat-model.md, covering public capabilities, tenant
  resolution, OTP, bot controls, uploads, CSP/embed, custom domains, SSRF,
  malware, finalization, and denial-of-service boundaries.
- Added an application-level fixed-window limit to the complete anonymous Forms
  API and custom-domain shell. Partitions bind the remote address to a truncated
  hash of the public capability, never retain the capability in clear text, do
  not queue excess work, and return a stable 429 error with Retry-After.
- Added configurable request-budget defaults under Forms:Public:RateLimit and
  regression coverage for client/capability partition isolation and secret
  non-disclosure.
- The Release API build passes with zero warnings and errors. The API test suite
  passes 131 tests and the Forms module suite passes 57 tests.
- Completed the WCAG 2.2 AA implementation audit and remediation documented in
  `forms-accessibility-audit.md`. The renderer now uses explicit field
  relationships and native choice groups; designer tabs and creation choices
  use roving keyboard focus; asynchronous state is announced; validation focus
  recovers predictably; and reduced-motion, forced-colors, and 320px reflow
  behavior are covered. The production web build and signed-in Chromium
  accessibility-tree/keyboard checks pass.

Remaining in Phase 8:

- Load and concurrency tests.
- Chaos and partial-failure recovery tests.
- Storage cleanup/reconciliation and orphan tests.
- Backup/restore and disaster-recovery verification.
- SaaS and on-prem installation/configuration documentation.
- Licensing rollout, telemetry, alerts, support runbook, migration/rollback,
  and customer pilot.
- Final visual regression and product-owner approval.

Deliverables:

1. Full threat model and security review for public tokens, tenant resolution,
   OTP, bot controls, uploads, CSP/embed, domain routing, SSRF, malware, and
   denial-of-service.
2. WCAG 2.2 AA audit with keyboard, screen reader, zoom/reflow, high contrast,
   reduced motion, and validation recovery testing.
3. Load tests for concurrent respondents, chunked uploads, identical folder
   creation, rendering queues, compound-document finalization, and receipts.
4. Chaos tests for API/worker/database/object-store/mail/scanner restarts and
   partial failures.
5. Storage cleanup/reconciliation and orphan tests.
6. Backup/restore and disaster-recovery verification including published assets,
   submissions, staging policy, and resulting documents.
7. SaaS and on-prem installation/configuration documentation.
8. Feature/licensing rollout, telemetry dashboards, alert thresholds, support
   runbook, migration/rollback plan, and customer pilot.
9. Visual regression review against the approved Contentverse reference and
   representative existing pages.

Exit criteria:

- No unresolved critical/high security findings.
- Accessibility audit passes or has explicitly accepted bounded exceptions.
- Load/chaos targets and recovery objectives are met.
- Support can diagnose and recover common failures from product UI/runbooks.
- Product owner approves UI continuity on desktop, tablet, and mobile.

## Testing strategy

### Unit tests

- Form definition and rule validation
- Version state transitions
- Publication/token hashing and expiry
- Mapping compatibility and canonical conversion
- Required/hidden rule evaluation
- Name/path token parsing, formatting, missing/unsafe values
- Content item naming and deterministic order
- Upload policy narrowing
- Submission state/idempotency transitions
- Public-safe error/audit detail redaction

### PostgreSQL integration tests

- Tenant isolation on every Forms table
- Optimistic concurrency and immutable published rows
- Unique active draft/publication constraints
- Simultaneous path creation
- Submission finalization ownership and duplicate recovery
- Staging cleanup ownership
- Resulting document classification and compound revision snapshot
- Workflow exact-version linkage
- Audit persistence

### API contract tests

- Permission and feature/license enforcement
- Unknown/expired/revoked/paused public token behavior
- No tenant/header substitution on public routes
- Request limits and stable ProblemDetails codes
- Direct browser-validation bypass attempts
- Upload count/size/type/hash/offset/replay cases
- Publish diagnostics and row-version conflicts
- Submission retry/resolution authorization

### UI and visual tests

- Forms catalog, empty/loading/error/permission states
- Create dialog
- Each editor tab
- Web designer selection/drag/keyboard/reorder/autosave conflicts
- PDF designer inside Contentverse shell
- Public form desktop/tablet/mobile
- Upload progress/retry/rejection
- Review, receipt, paused/expired/error pages
- Submissions table/detail/Needs Attention
- High contrast, 200%/400% zoom, long labels, translated strings
- Snapshot comparison with Document Types, Capture, and Viewer surfaces for
  typography, buttons, tabs, panels, tables, dialogs, spacing, and states

### End-to-end pilot scenario

1. Create an active multi-file Document Type with required index fields and a
   metadata-based naming pattern.
2. Create a form, map fields, configure
   `xyz/{indexField1}/qwerty/{indexField2}`, select a workflow, and publish.
3. Submit externally with two supporting files.
4. Verify safe dynamic folders are created.
5. Verify exactly one Contentverse document exists.
6. Verify the completed form PDF is first and the two originals follow.
7. Verify index fields, name, location, workflow, viewer, search, hashes, and
   audit.
8. Retry the finalization job and prove no duplicate document is created.
9. Publish a new form version and prove the old submission remains bound to the
   old version.

## UI definition of done

Every Forms phase that changes UI must satisfy all of the following:

1. Uses `AppShell` for authenticated pages.
2. Uses existing semantic tokens and shared component classes.
3. Has one clear primary action per surface.
4. Matches current Contentverse typography, density, radii, borders, icons,
   table behavior, dialog behavior, and tabs.
5. Contains no page-specific design system, palette, font, marketing hero,
   gradient, glass effect, nested cards, or heavy shadow.
6. Includes hover, selected, focus, disabled, loading, empty, error,
   permission-denied, read-only, conflict, and offline/save-failure states.
7. Works by keyboard and has accessible labels/tooltips.
8. Reflows at desktop, tablet, and mobile widths without viewport-scaled text.
9. Uses Syncfusion Tailwind 3 and supported configuration without overriding
   internal component selectors.
10. Passes visual comparison with the approved reference plus Document Types,
    Capture, Workflows, and Viewer pages.
11. Is reviewed with the product owner before the phase is called complete.

## Backend definition of done

1. Tenant, room, Document Type, folder, permission, entitlement, and feature
   boundaries are enforced by the API/domain, not only the browser.
2. Published versions and submission snapshots are immutable.
3. Public tenant resolution uses only opaque capabilities or verified hosts.
4. Every upload is encrypted, hashed, scanned, bounded, and recoverable.
5. One finalization command creates one complete compound document.
6. Finalization is idempotent and crash recoverable.
7. Name/path resolution uses validated canonical metadata and safe shared code.
8. Repository logical folders do not affect object-store keys.
9. Heavy work is queued and streaming; API memory is bounded.
10. Audit, metrics, structured logs, health, retry, dead-letter, and cleanup exist.
11. Unit, integration, contract, security, and failure-path tests pass.
12. OpenAPI and operational documentation are updated.

## Rollout strategy

1. Keep `forms.external-intake` disabled by default.
2. Enable internal catalog/designer for the development tenant after Phase 2.
3. Enable publication only for a controlled non-production tenant after Phase 5.
4. Run the end-to-end compound-document pilot after Phase 6.
5. Pilot with a small customer using Contentverse-hosted verified-email forms;
   do not begin with custom domains or arbitrary embedding.
6. Monitor submission completion, upload failures, quarantine, rendering time,
   finalization time, duplicate-recovery events, folder creation, queue age,
   receipt failures, and staged bytes.
7. Add templates/invitations/branding only after the core completion rate and
   recovery behavior are stable.
8. Complete security/accessibility/load/DR gates before general availability.
9. Roll back by pausing publications and draining/recovering already submitted
   jobs; never discard accepted submissions or delete resulting documents.

## Final implementation invariant

The complete flow is:

```text
Customer administrator
  -> creates a native Contentverse form
  -> maps it to one active Document Type
  -> configures base destination and optional index-driven folder path
  -> selects an existing compatible workflow or no workflow
  -> publishes an immutable version

External respondent
  -> opens an opaque hosted/verified/invited link
  -> completes the form and uploads supporting files
  -> reviews and submits

Contentverse
  -> validates the frozen form version
  -> validates and canonicalizes Document Type index values
  -> resolves the Document Type naming pattern
  -> resolves and safely creates the logical repository folder path
  -> generates the completed form PDF
  -> creates one document with the PDF first and supporting files afterward
  -> commits classification and exact workflow selection
  -> returns a safe receipt/reference
  -> exposes the result through the existing repository, viewer, search,
     workflow, retention, and audit experiences
```

No stage may bypass Contentverse document governance, and no Forms UI may
introduce a visual language separate from Contentverse Next.
