# Viewer Capability Routing

## Product Behavior

Users request Contentverse operations such as view, edit, annotate, split, print, or export. They do not select a vendor viewer. Routing is based on the application-owned document format catalog, paid entitlement, tenant/room policy, and provider availability.

Current provider responsibilities:

- `Syncfusion`: PDF plus governed Word and spreadsheet editing for verified export formats, with read-only preview for other supported Office formats. Office source
  bytes are authorized, decrypted, and converted to the vendor's browser model
  on the server; the browser never receives an object-storage key.
- `Browser`: implemented safe browser-native image, inert text/XML/HTML-source,
  and MP4 preview. Uploaded HTML is never executed in the application origin.
- `Specialized`: optional server-side adapters for scanned images, MSG, DjVu, and CAD.
- `DownloadOnly`: encrypted retention, download, and version history without preview/edit claims.

LEADTOOLS remains in the historical enum and database constraint only for migration compatibility. New routing does not select it.

## Decision Order

1. Resolve the active user and tenant-scoped document manifest.
2. Select the requested or current original artifact.
3. Resolve the immutable format definition from the centralized catalog.
4. Resolve room policy, then tenant policy.
5. Intersect platform support, policy, user permission, and file-size limits.
6. Check the paid product entitlement.
7. Verify that the registered handler is enabled.
8. Persist the routing decision and return a provider-neutral result.

A database policy can disable an action. It cannot enable an action that the platform catalog does not support and cannot register a new file handler.

## Endpoints

```http
GET /api/documents/{documentId}/capabilities
```

Returns the resolved format, handler, policy scope, size limit, and all document actions.

```http
POST /api/documents/{documentId}/viewer-route
Content-Type: application/json

{
  "operation": "View",
  "versionId": null,
  "artifactId": null,
  "deploymentId": null
}
```

An entitled and supported operation returns `200`. An unsupported format, unavailable handler, or missing paid feature returns a denied decision with a stable reason code.

```http
POST /api/documents/{documentId}/artifacts/{artifactId}/office-preview
```

For an authorized Word or spreadsheet artifact, returns a versioned
Contentverse envelope containing the prepared SFDT or workbook model. The
endpoint applies the same tenant and room authorization as artifact download,
has a configurable size ceiling, fails closed when the server license is not
configured, and records the preparation in audit history.

## Configuration

- `viewer.providers.syncfusion-enabled`: availability of the Syncfusion adapter.
- `viewer.providers.specialized-enabled`: availability of installed server-side format adapters. It defaults to `false`.
- `Syncfusion__LicenseKey`: the Enterprise Syncfusion key supplied to the API
  through environment configuration. Never commit the key.
- `VITE_SYNCFUSION_LICENSE_KEY`: the matching web key, supplied at web build or
  development start time.
- `Viewer__Office__MaximumPreviewBytes`: optional Office import ceiling;
  defaults to 50 MiB. Files over the ceiling remain downloadable.

Provider availability is configuration, not licensing. A customer may own a capability while its handler is unavailable; routing fails closed instead of bypassing licensing.

## Prepared-Artifact Worker Boundary

A background adapter that creates reusable preview artifacts must:

1. Resolve the source artifact through the tenant-scoped repository.
2. Stream verified decrypted bytes from `IEncryptedObjectStore` into a private working location or provider stream.
3. Invoke the registered adapter through a provider-neutral processor contract.
4. Store outputs as new encrypted immutable artifacts.
5. Commit metadata before reporting success.
6. Delete temporary files in `finally` blocks.
7. Emit timing, handler, operation, page count, and output-size metrics without content or sensitive filenames.

Provider-specific XML or SDK objects may exist inside an adapter but are not canonical database or API contracts.

## Viewer Delivery Plan

1. **Browser-native viewing - completed August 2, 2026.** Images, text/XML,
   inert HTML source, and MP4 now open inside the existing document viewer shell
   and Document Inspector. PowerPoint and CAD remain explicitly download-only.
2. **Enterprise Office viewing - completed August 2, 2026; governed DOCX editing completed August 5, 2026.** Word (`DOC`,
   `DOCX`, `DOCM`, `DOT`, `DOTX`, `DOTM`, `RTF`) and spreadsheet (`XLS`,
   `XLSX`, `XLSM`, `XLSB`, `CSV`) files now open read-only in the same document
   shell through tenant-authorized server conversion. Office JavaScript is
   lazy-loaded. ODT and ODS remain honestly download-only pending a verified
   adapter. Current DOC, DOCX, DOT, DOTX, RTF, XLS, XLSX, and CSV files support
   inline editing with an authorized edit lease and effective format policy.
   Server-side Syncfusion exports preserve the original extension and media type;
   the existing immutable document/content-item version endpoint stores the result.
   DOCM, DOTM, XLSM, and XLSB remain preview-only until their format-specific
   features can be preserved. Historical revisions and archived snapshots remain
   read-only. CSV retains its plain tabular format; workbook formatting is not a CSV feature.
   Unsaved Office changes must be saved before selecting another file.
3. **Prepared formats - next.** Add background, immutable, encrypted preview artifacts
   for TIFF/CCITT and EML/MSG, followed by a safe ZIP entry browser. Do not
   invoke format libraries in the API request process.
4. **Fast delivery.** Add authenticated range delivery, background preview
   creation, derivative reuse by source hash, first-content-ready metrics, and
   corrupt/oversized-file isolation.
5. **Deferred by product decision.** PowerPoint and CAD/SolidWorks are outside
   the current implementation scope and continue to support retention and
   download only.

## Office editing and export

`POST /api/documents/{documentId}/artifacts/{artifactId}/office-export` accepts
`{ "content": <SFDT string or spreadsheet saveAsJson envelope> }`. It requires
an active document edit lease and session headers, checks tenant/room access,
license configuration, and effective edit/create-version policy. The server
chooses the output format from the authorized source artifact, never a client
filename. Request and output sizes use `Viewer:Office:MaximumPreviewBytes` (50 MiB
default). The returned file is posted to the existing `/versions` endpoint, which
revalidates the edit lease and stores encrypted content with version audit history.
No conversion request is sent to a Syncfusion-hosted service.

The preview envelope exposes `canEdit` for format/policy eligibility; it does not
replace user authorization or the edit lease. Both export and version creation
are independently protected. Word exports use DocIO through the installed
WordEditor library. Spreadsheet exports use `Workbook.Save` and the workbook
inside the `saveAsJson` envelope, including the layout settings required by
[Syncfusion's save integration](https://help.syncfusion.com/document-processing/excel/spreadsheet/react/save-excel-files).

Validation: `SyncfusionOfficeExporterTests` checks all eight format exports,
reopens Word/Excel outputs, checks text, cell values, formulas and bold formatting,
and rejects unverified formats. Viewer capability tests cover permission and
policy denial. This does not establish preservation of every Office feature.
