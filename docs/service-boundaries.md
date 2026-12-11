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
| `Contentverse.Worker.Document` | durable encrypted thumbnail generation; normalization and broader previews remain planned |
| `Contentverse.Worker.Pdf` | reserved generic PDF render/split/merge boundary; the generic processor adapter is not yet configured |
| `Contentverse.Worker.Office` | reserved generic Word/Excel/PowerPoint conversion boundary; the generic processor adapter is not yet configured |
| `Contentverse.Worker.TextExtraction` | reserved generic extraction/OCR/indexing boundary; the generic processor adapter is not yet configured |
| `Contentverse.Worker.BatchScanning` | durable scanning/batch import, capture AI, semantic indexing, and document question-answer processing |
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

The PostgreSQL queue is durable and lease-owned. Document thumbnailing, batch
scanning, capture AI, semantic indexing, question answering, and Workflow evidence
scanning/analysis have concrete processors. The Workflow evidence path invokes a
provider-neutral analyzer and fails closed to human review when no analyzer is
configured. The generic PDF, Office, and text-extraction service projects retain
explicit `ProcessorNotConfigured` adapters until their separate conversion
providers are selected; no production source currently enqueues those reserved
job types.

Processors that write business state must carry their current tenant-scoped claim
through every durable side effect. Long-running processors renew that claim, and
completion, retry, dead-letter, output publication, and Activity records reject a
stale or expired owner.

## Rules

- Workers must not own tenant/license truth.
- Workers must not directly trust user-supplied file paths.
- Workers must receive object keys/job IDs, not arbitrary local paths.
- Workers must be idempotent.
- Workers must support retry and dead-letter handling.
- Workers must emit structured logs and job status.
- Core API remains the policy enforcement point.
