# PDF annotations and configurable version history

Decision recorded: 2026-09-18.

## Status

The image/email PDF-copy workflow is implemented in the viewer (2026-09-18). The current PDF save path creates a complete new PDF version on each saved edit. Admin-configurable history retention remains future work.

This decision supersedes the earlier proposal to persist separate JSON annotation snapshots as the default PDF storage model.

## Annotation storage

Store annotations as native, unflattened annotation objects inside the saved PDF. Do not introduce separate JSON or XFDF annotation persistence in the initial implementation. Use the same annotation-storage model whether version history is enabled or disabled.

Unflattened annotations preserve supported annotation editing behavior. Verify save, close, reopen, edit, and export for every supported tool. Applied redactions and certificate-based signing require their own content-change/finalization workflows; do not treat them as ordinary editable annotations.

Embedded annotation storage simplifies opening, saving, downloading, restoration, and maintenance. It is not a measured performance guarantee. JSON snapshots may reduce historical storage for large PDFs with many annotation-only revisions, but add import/export and lifecycle complexity. Revisit that approach only if measured customer storage costs justify it.

## Future admin setting: version history

Provide an administrator-controlled Enable version history setting. Final placement, scope/inheritance, and the default for newly created tenants remain to be decided during admin settings design. Do not silently change existing customers' retention behavior.

| Setting | Save behavior |
| --- | --- |
| Disabled | Maintain one current saved PDF with embedded annotations. Safely replace its current state without retaining every prior file body as user-accessible history. |
| Enabled | Retain immutable complete PDF revisions at defined revision-save boundaries. Initially, annotation-only revisions also store complete PDFs. |

Opening a file without changes does not create a revision. Drawing individual annotations does not itself require permanent revisions. Saving/checkpoint boundaries govern revision creation.

The setting controls content retention, not merely visibility of the History button. Continue recording who saved and when in the audit trail when content history is disabled. Keep internal concurrency tokens/generations independently of whether historical file bodies are retained.

Customers enabling history accept the storage tradeoff of complete PDF revisions. Version comparison is available only for retained states; discarded historical content cannot be reconstructed.

## Safe saves and policy transitions

- Persist and validate a replacement before atomically updating the current reference.
- Retire the superseded stored object only after the new state is committed, and only when no retained version, other reference, or applicable retention constraint still needs it.
- Keep failed-save recovery separate from user-visible version retention; temporary cleanup must not destroy the last valid saved state.
- Enforce concurrency checks in both modes to prevent stale saves overwriting newer content.
- Turning history off stops retaining subsequent replaced states. It does not automatically delete history retained before the change.
- Deleting existing history is a separate explicit administrative action, subject to applicable retention restrictions.
- Turning history on starts retaining revisions from that point, using the then-current saved state as the starting baseline. It cannot recover previously discarded states.
- Audit administrative setting changes and explicit history-deletion actions.

The existing implementation always creates full file versions. Implementing Disabled therefore requires backend storage/reference and cleanup changes, not only a UI toggle.

## Images and MSG/email files

Preserve the original source file unchanged. When an authorized user requests annotation, create a PDF copy linked to the exact source revision. Reuse that copy for subsequent annotation edits, and embed annotations inside it.

With history disabled, the intended persistent content is:

- One unchanged source image or email file.
- One current annotated PDF copy.

With history enabled, retain the PDF revisions required by the configured policy. This does not require duplicating an unchanged source file for every PDF revision.

Offer Download original and Download annotated PDF. This workflow adds PDF annotation capability; it does not edit image pixels or the original email body in its native format.

Production image conversion should preserve intended dimensions, orientation, resolution, and all TIFF frames; do not adopt the conversion lab's A4 fitting without revisiting it. Use Standard quality initially. Compact compression and quality controls are deferred.

The lab's MSG/EML conversion is a text-only baseline. Faithful HTML layout, inline images, and attachment handling must be addressed before describing production email PDFs as faithful copies.

## Comparison and collaboration boundaries

Existing PDFs and PDFs derived from images/emails use the same PDF annotation and history model. Compare retained PDF versions through side-by-side review and, as implemented, annotation/text/visual difference analysis. Comparison does not require separately persisted annotation JSON; annotations can be extracted from saved PDFs when needed.

PDF collaboration remains out of scope. Word and Excel collaboration follows office-collaboration-admin-policy.md. Its live draft persistence remains separate from permanent history. When integrating the version-history setting with Office saves, make retention policy control checkpoints rather than creating a historical file copy for every collaborative operation.

## Verification before release

- Embedded annotations survive save/reopen/export for each supported annotation type.
- Disabled mode leaves one current PDF after safe cleanup, without accumulating inaccessible full-file versions indefinitely.
- Enabled mode preserves historical downloads, restoration, and comparison inputs unchanged.
- Failed and concurrent saves preserve a valid current file and do not lose newer edits.
- Switching policies preserves previously retained history unless explicitly deleted.
- Cleanup respects shared object references and applicable retention constraints.
- Original images/emails remain unchanged while their PDF copies are edited.

## Implemented image/email viewer flow

- Supported source extensions: JPG/JPEG, PNG, BMP, GIF, WebP, TIF/TIFF, EML and MSG.
- View mode displays image pages or formatted email headers/body with supported inline images without persisting a PDF.
- Entering Edit on a supported source generates a transient PDF draft. The viewer uses the existing PDF tools and embedded-annotation save path.
- Saving changes the current version of that same content item to the PDF. Future opens resolve to the latest saved PDF; other content items remain unchanged. Users already viewing an older version must refresh to see the new save.
- Cancel/discard leaves the original as the current content. Draft generation alone does not create a repository version.
- Download original resolves the preserved source artifact through document_pdf_sources. Later PDF saves and restores inherit that reference without duplicating the source bytes.
- No separate JSON/XFDF annotation persistence was added. Existing full-version retention is unchanged.

Apply migration 0173 before starting the updated API. PDF conversion requires the existing configured Syncfusion license. The API enforces document edit leases, source/target format policy and the configured PDF viewer provider. Existing batch-save base-version checks prevent stale replacements.

### Limits and verification

Sources are limited to 64 MiB, 200 image pages, 100 megapixels per frame and 200 megapixels total. Image previews may be resized to 2000 pixels for display; PDF conversion does not use those reduced previews. PDFs use source dimensions/DPI and orientation, with 96 DPI fallback when unspecified. JPEG bytes are retained when orientation allows; other images are normalized without an intentional lossy compression preset. PDF output can still be larger than its source. Animated-image frame compositing is not validated.

EML/MSG now uses sanitized HTML and supported inline images for preview and PDF conversion. Regular attachments are separate content items; their contents are not merged into the email PDF. Remote resources and active content remain blocked. See email-viewer-and-attachments.md for extraction behavior and limits.

Automated checks cover image dimensions, multipage TIFF preview/conversion, EML text conversion, a configured MSG sample, batch saves, and isolated PostgreSQL saves/restores/source preservation with sibling-file checks. Frontend TypeScript compilation passes. Browser interaction and individual PDF annotation-tool round trips have not been tested in this change; perform those checks before release.
