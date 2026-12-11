# Document Format Capability Registry

## Purpose

Contentverse Next has one authoritative registry for document formats and operations. API endpoints, viewer routing, upload validation, and the web client resolve capabilities through this registry instead of maintaining independent extension lists.

The platform catalog is code-owned. PostgreSQL stores restrictions only. This prevents an on-premises customer from adding a format name or action in the database and gaining functionality that has no registered, licensed implementation.

## Resolution

The effective capability is the intersection of:

1. Platform format definition and registered handler.
2. Tenant entitlement checked by the operation service.
3. Tenant policy.
4. More-specific room policy.
5. User document permission.
6. Configured file-size limit.
7. Handler availability.

Room policy takes precedence over tenant policy. Policies may disable actions but cannot turn a platform `false` into `true`.

Stable denial reasons include:

- `FormatNotSupported`
- `DisabledByTenantPolicy`
- `DisabledByRoomPolicy`
- `DocumentPermissionRequired`
- `FileTooLarge`
- `FeatureNotEntitled`
- `ProviderUnavailable`

## Initial Catalog

| Format family | Extensions | Handler | Current capability |
|---|---|---|---|
| PDF | `pdf` | Syncfusion PDF | Preview, annotate, split/merge, print, export, sign |
| Word processing | `doc`, `docx`, `docm`, `dot*`, `rtf`, `odt` | Syncfusion Document | Preview, edit, print, export, compare, sign |
| Spreadsheet | `xls`, `xlsx`, `xlsm`, `xlsb`, `csv`, `ods` | Syncfusion Spreadsheet | Preview, edit, print, export |
| Presentation | `ppt`, `pptx`, `pps*`, `pot*`, `odp` | Download only | Store, download, version history |
| Browser image | `jpg`, `jpeg`, `png`, `gif`, `bmp`, `webp` | Browser | Implemented preview with fit and zoom; print and export remain capability-controlled |
| Scanned image | `tif`, `tiff`, `ccit` | Specialized | Catalogued; handler disabled until deployed |
| Text/XML | `txt`, `log`, `xml`, `xsl` | Browser | Implemented inert text preview with optional wrapping; print, export, and index remain capability-controlled |
| HTML | `html`, `htm` | Browser safe-source mode | Implemented as inert source text; rendered HTML remains deferred until the preparation worker has a governed sanitizer |
| Outlook message | `msg` | Specialized | Catalogued; handler disabled until deployed |
| DjVu | `djvu`, `djv` | Specialized | Catalogued; handler disabled until deployed |
| Video | `mp4` | Browser | Implemented native preview with browser playback controls; authenticated range delivery is a performance follow-up |
| CAD/SolidWorks | `dwg`, `dwf`, `dxf`, `sldprt`, `sldasm`, `slddrw` | Download only | Store, download, version history |
| Archive | `zip` | Download only | Store, download, version history |
| Unknown | any other extension | Download only | Store, download, version history |

The matrix describes platform routing capability, not a promise that every server adapter is already installed. `RequiresServerPreparation` and provider availability make that distinction explicit.

## PostgreSQL Policy

Migration `0019_document_format_policies_postgresql.sql` creates `document_format_policies`.

Important fields:

- `tenant_id`: policy owner.
- `room_id`: optional room-specific override.
- `format_code`: a code from the application catalog.
- `upload_enabled`: optional upload restriction.
- `max_size_bytes`: optional size ceiling.
- `action_overrides`: JSON object containing action-to-boolean restrictions.
- `row_version`: optimistic concurrency value for a future administration UI.

Example restriction:

```sql
INSERT INTO document_format_policies (
    policy_id, tenant_id, room_id, format_code, upload_enabled,
    max_size_bytes, action_overrides, updated_by
) VALUES (
    gen_random_uuid(), 'example-tenant', NULL, 'spreadsheet', true,
    52428800, '{"edit": false}'::jsonb, 'system-administrator'
);
```

Even if `"edit": true` is stored for a download-only format, the resolver still returns edit as unavailable.

## Adding a Format

Adding real support requires all of the following:

1. Add or extend a `DocumentFormatDefinition`.
2. Implement and register the matching handler adapter.
3. Add entitlement checks for paid operations.
4. Add file-signature validation where extension and MIME are insufficient.
5. Add unit, integration, security, and corrupt-file test fixtures.
6. Add UI behavior only after the capability API reports the operation as available.

Do not create a microservice per extension. Split a worker only when its SDK, operating-system dependency, resource profile, or scaling behavior creates a real deployment boundary.
