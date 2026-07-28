# Service Boundaries

ContentverseNext uses a modular core API plus separate worker services for heavy processing.

## Core Principle

Do not put heavy document processing back into the web/API process.

The Core API owns business truth:

- tenant
- identity
- license
- feature flags
- roles and permissions
- repository metadata
- workflow
- audit

Workers own heavy or isolated processing:

- document normalization
- thumbnails
- preview rendering
- PDF operations
- Office conversion/editing support
- text extraction
- OCR
- batch scanning import
- indexing

## Current Projects

| Project | Responsibility |
|---|---|
| `Contentverse.Api` | Core API / future API gateway/BFF |
| `Contentverse.Contracts` | Shared contracts for jobs and service capabilities |
| `Contentverse.Platform` | Shared platform primitives |
| `Contentverse.Modules.*` | Core domain modules |
| `Contentverse.Worker.Document` | normalization, thumbnails, previews |
| `Contentverse.Worker.Pdf` | PDF render, split, merge |
| `Contentverse.Worker.Office` | Word/Excel/PowerPoint conversion/editing support |
| `Contentverse.Worker.TextExtraction` | text extraction, OCR, indexing payloads |
| `Contentverse.Worker.BatchScanning` | scanning and batch import |
| `Contentverse.Worker.Notification` | durable email delivery, retry, and dead-letter processing |

## Contentverse Features To Preserve

- cabinets/folders/documents
- metadata and indexing
- document versions
- upload/import
- viewer
- annotation
- redaction
- OCR and text extraction
- search
- workflow/routing
- audit trail
- retention
- batch scanning
- Word/Excel/PDF services
- digital signatures
- email/import integrations
- AD/SSO through Keycloak
- SaaS and on-prem licensing

## Processing Flow

```text
User/API request
  -> Core API validates tenant, identity, permission, license, feature flag
  -> Core API stores metadata and source object
  -> Core API creates processing job
  -> Queue dispatches job
  -> Worker processes job
  -> Worker writes output object/status
  -> Core API exposes status/result
```

## Current Worker Contract

Workers share:

- `DocumentProcessingJob`
- `DocumentProcessingResult`
- `DocumentJobType`
- `IWorkerCapabilityProvider`
- `IDocumentJobProcessor`

The current processors are placeholders. Real queue integration and processors will be added after PostgreSQL repositories and storage abstractions are in place.

## Rules

- Workers must not own tenant/license truth.
- Workers must not directly trust user-supplied file paths.
- Workers must receive object keys/job IDs, not arbitrary local paths.
- Workers must be idempotent.
- Workers must support retry and dead-letter handling.
- Workers must emit structured logs and job status.
- Core API remains the policy enforcement point.
