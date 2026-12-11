# Email viewer and independent attachment files

Implemented 2026-09-18.

## User behavior

The thumbnail strip remains flat and file-based. Uploading an MSG or EML through document creation or the viewer's Add files endpoints adds the email and its regular attachments as independent content items in one database commit. One file can contain many pages. Inline images used in the body do not become separate files.

MSG uses MsgReader; EML uses MimeKit. HTML is sanitized with HtmlSanitizer and displayed in a sandboxed iframe. Embedded CID images are decoded to PNG and embedded into the preview. Remote resources and active content are blocked. External-image loading is not implemented. Complex Outlook styling may differ; this is not a claim of pixel-identical Outlook rendering.

Edit on the email creates a PDF of the headers, sanitized body, inline images and attachment-name list using Syncfusion's Blink HTML-to-PDF converter. It does not merge attachment contents into the email PDF. Save uses the existing PDF current-version behavior and preserves the original email. Images/TIFF use the existing PDF-copy flow; PDF, supported Word and supported Excel attachments use their existing editors.

Attachments retain a source-email artifact and original attachment index in document_email_attachments. Their subsequent edits are independent and do not rewrite the source email. A source label is shown when viewing an extracted attachment. The database prevents repeat extraction of the same source attachment, including when an extracted item has been archived. Duplicate filenames are separate items identified by IDs, not overwrite targets.

## Existing and nested emails

Existing stored emails are not modified in the background. Enter Edit and select Extract attachments to add their attachments. Attached MSG/EML files are not recursively expanded on upload; use the same action on that item when needed. The action is available on an email's saved PDF through its preserved-original reference. Opening an email never extracts or persists files.

This implementation covers the document upload/Add files endpoints and explicit extraction. Separate automated ingestion/capture/form pipelines are not automatically expanded by this change; their stored emails can use explicit extraction in the viewer.

## Persistence and authorization

Apply migrations 0173 and 0174 before deploying the updated API. The source artifact is preserved by a foreign-key reference. Each extracted file has its own encrypted stored object; retaining the intact source email duplicates attachment bytes. This implementation does not add deduplication or change version-history retention.

Upload checks apply to each extracted attachment. A denied attachment or parsing/limit failure rejects the expansion before committing files. Extraction of an existing email requires the document edit lease and source CreateVersion permission. New extracted files and provenance are committed atomically; ordinary audit records capture creation/extraction. Historical views do not offer extraction.

## Runtime and limits

The current host uses Syncfusion.HtmlToPdfConverter.Net.Windows 34.1.33 with its Blink runtime and the existing Syncfusion license configuration. Other OS deployments need the corresponding supported converter runtime. No additional commercial vendor was introduced. Confirm license entitlement for the HTML converter before redistribution.

Email input and combined extracted attachment bytes are limited to 64 MiB, at most 100 MIME attachments and 100 resulting files per upload, body HTML/text to two million characters, and MIME nesting to 30 levels. Inline raster decoding is limited to 20 megapixels per image and 50 megapixels total. Unsupported or oversized inline images remain available as attachments. HTML conversion has a 30-second timeout and disables JavaScript and local-file access. Images requiring remote retrieval are not fetched.

## Validation

Automated tests exercise a multipart EML with an inline logo and separate JPG/PDF/EML files, HTML sanitization, email PDF text, legacy encoding, multipage TIFF regression, the user's real MSG sample (via an environment-supplied path), source ID mapping, requested content-item ID preservation, and isolated PostgreSQL provenance/edit/duplicate rollback behavior. TypeScript compilation validates the frontend changes. Browser interactions and pixel-perfect email rendering have not been manually tested in this task.
