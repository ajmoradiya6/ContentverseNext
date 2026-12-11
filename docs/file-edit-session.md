# File editing within a document session

Opening a document or selecting a file does not acquire an edit lease or convert a source image/email.

- **Edit this file**, in the main header at a fixed position, acquires the document-wide exclusive lease and enables that file only. A source image/email is converted to a PDF draft only after this action. Selecting another image/email shows its original preview until its own Edit this file is clicked.
- **Update**, beside Metadata, acquires the same lease and opens index fields. Field drafts survive file and inspector-tab changes.
- **Add page** opens the picker directly. Selecting or dropping files acquires the lease and stages files locally. Pending tiles identify these additions; they become openable document files after Save.
- Header **Save** captures the selected editor, exports changed Word/Excel models, saves changed existing files in a batch, adds pending files, and saves metadata. Untouched files are not submitted. Successful Save releases the lease.
- Header **Cancel** uses the existing unsaved-change confirmation and discards local file, metadata and added-file drafts before releasing the lease.

PDF blobs and Office models are retained per content-item ID while navigating. Drafts are local to this tab, not durable recovery storage. The original source preservation rules still apply when saving converted PDFs.

Users lacking edit eligibility do not see these entry actions. Eligible users see disabled actions while another session holds the lock. Every write still passes the server-issued lease/session headers and existing version/row-version checks; the UI is not the concurrency authority.

## Save transaction boundary

Changes to existing files are one batch transaction. Adding files and updating metadata remain separate API transactions under the same document lease. A later failure can therefore leave earlier steps committed. The UI reports partial success and keeps only remaining drafts for retry; Cancel cannot roll back steps already committed. Existing reorder, removal and upload-new-version commands keep their prior immediate-save behavior.

## Manual verification

1. Open ten images: no lease and no PDF conversion.
2. Edit image 1, annotate it, select image 2: original image viewer, Edit still available.
3. Edit image 2, return to image 1: previous annotations remain.
4. Change a Word file and an Excel file, switch among files, return: drafts remain.
5. Update metadata, switch inspector tabs and files: values remain.
6. Add a file: Pending save tile. Cancel discards all drafts; Save persists them.
7. Repeat with a second user: viewing remains available; modifying actions are blocked until the lease is released.
8. Simulate failure during metadata save after file save: report partial success and retry metadata without resubmitting saved files.

The main header contains one Edit this file action for every format, followed by reserved Save and Cancel slots. The selected filename appears only in that header. Image zoom controls remain directly above the image; PDF, Word and Excel keep their native toolbars without an injected edit button.


### Pending file preview and editing

Added files remain local drafts until the shared Save action. Each has a stable UUID and is selectable at the end of the navigator. Previewing does not create a document version. PDF and browser-native image/video/text previews use local blobs; SVG is sanitized, and Office/TIFF/email use lease-protected, request-only server preparation. Converter output is cached in the viewer session. Switching files captures changed PDF/Office models; conversion to PDF happens only when Edit this file is selected.

On Save, pending Office models are exported, then additions are committed through the batch endpoint with their stable IDs. Converted image/email PDFs include an originalSource_N part. The repository stores the source as a non-thumbnail artifact and links it to the PDF in the same transaction using document_pdf_sources; email attachments remain independent files. No migration is required. Removing a pending tile or Cancel releases its draft/cache references, and object URLs are revoked when the viewer changes. Unsupported formats remain saveable as original files without editing. The full-document lease remains mandatory for pending preparation and commit.
