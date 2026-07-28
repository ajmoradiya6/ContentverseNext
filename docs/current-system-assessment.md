# Current System Assessment

Inspection date: 2026-07-15

## Inventory

Current repo contains these major product areas:

- `CVWeb` - Java 8 Spring MVC/JSP web application with Hibernate and many direct controller/service/DAO classes.
- `ContentverseCore` - Java server code under `Build/Source/Java/Server`.
- `.NET services` - `CV_Batch_Scanning`, `CV_FileManager`, `document-service`, `ExcelService`, `PdfService`, `TextExtractor`, `WordService`.
- `PDFUtility` - Python/FastAPI utility for DJVU/TIFF/PDF conversion.
- Supporting folders such as `Components`, `Extras`, `ISAC_CVWeb`, `UI Mockup`, `ui-checks`, and local/generated artifacts.

Approximate source counts from repository inspection:

- `CVWeb/src/main/java`: 503 Java files.
- `CVWeb/src/main/webapp`: 15 JSP files and 204 JavaScript files.
- `ContentverseCore`: 324 Java files.
- Document and helper services: 127 C# files.
- `PDFUtility`: 3 Python files, plus build/output binaries.

## Observed Technical Risks

- Java web stack is still Java 8-era Spring MVC with JSP, manual servlet-era dependencies, and many direct service/DAO patterns.
- Several .NET projects target `net8.0`, but package versions are mixed across ASP.NET Core 2.x, 3.x, 6.x, 8.x, and 9.x packages.
- Product responsibilities are scattered: document viewing, conversion, annotation, text extraction, batch scanning, Word/Excel/PDF editing, auth, and DB access are spread across multiple services without a clear domain boundary.
- DB access appears coupled to room/customer/database concepts and legacy database engine switches.
- File-system paths and Windows-service assumptions are visible in Python and .NET services.
- Generated build output, backups, `.user` files, and local artifacts are mixed with source folders.
- Feature/licensing control is not centralized. For SaaS/on-prem, this must be a first-class platform capability, not a UI-only or DB-only setting.

## Immediate Stabilization Opportunities

- Stop committing generated outputs, local IDE metadata, service build folders, `.user` files, and backup copies.
- Create a central configuration model for environment, tenant, storage, database, and license settings.
- Standardize service logging, health checks, metrics, correlation IDs, and error response format.
- Pin package versions; avoid wildcard package references for commercial libraries.
- Consolidate document conversion/editing APIs behind one internal contract even before rewriting implementation.
- Replace direct DB/string SQL patterns with a repository boundary and migrations.
- Add automated smoke tests for login, document open, document view, annotation save, text extraction, and batch import.

## Rewrite Implication

The main problem is not only old technology. The bigger problem is missing product boundaries. A direct rewrite into many microservices would increase operational complexity. Start with a clean modular architecture and split only the heavy document workers and externally scaled services.
