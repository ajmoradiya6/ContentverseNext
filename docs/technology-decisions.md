# Technology Decisions

## Recommended Stack

Use `.NET 10 LTS` as the primary new backend platform.

Reasons:

- Current document services are already mostly .NET.
- Syncfusion, LEADTOOLS, OCR, PDF, Word, and Excel libraries fit naturally in .NET services.
- .NET 10 is the current LTS line as of 2026-07-15 and is supported until 2028-11-14.
- ASP.NET Core gives strong built-in support for APIs, background workers, Windows services, containers, OpenTelemetry, and health checks.

Use `React + TypeScript` for the new web client.

Use `SQL Server` as the initial primary database.

Reasons:

- Current deployments already depend on SQL Server.
- On-prem customers are more likely to operate SQL Server successfully.
- SaaS can still use SQL Server with tenant isolation, elastic pools, managed identity, backups, and row-level security.

Use `OpenFeature` as the feature-flag API contract, not as the paid-license source of truth.

## Java Strategy

Do not immediately rewrite `ContentverseCore` and `CVWeb` in one step. Wrap existing Java capabilities behind stable APIs, then migrate bounded contexts.

If Java remains for a module, modernize it to:

- Java LTS runtime.
- Spring Boot 4.x where compatible.
- REST/gRPC contracts instead of RMI or direct legacy coupling.
- Standardized logging, metrics, tracing, and dependency management.

## Python Strategy

Keep Python only where it is the best tool for a specific conversion or ML/OCR pipeline. The current `PDFUtility` should be converted into a containerized worker with validated paths, queue input, timeout limits, and no hard-coded install paths.

## Do Not Start With These

- Do not start with a large microservice rewrite.
- Do not use database feature rows as paid-license authority.
- Do not keep UI, license, and server checks separate.
- Do not make SaaS and on-prem different codebases.
- Do not allow document processing workers to directly trust user-supplied file paths.

## External References

- Microsoft .NET support policy: https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core
- Spring Boot documentation: https://docs.spring.io/spring-boot/index.html
- OpenFeature concepts: https://openfeature.dev/docs/reference/concepts/provider/
- Kubernetes multi-tenancy concepts: https://kubernetes.io/docs/concepts/security/multi-tenancy/
