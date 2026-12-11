# Contentverse Forms Security Threat Model

Status: Baseline review completed on 2026-08-18

Scope: authenticated form administration, public and invitation publication,
email verification, respondent drafts, resumable uploads, malware quarantine,
submission finalization, compound-document creation, workflow start, embedding,
branding, and custom-domain routing.

## Security objectives

1. A public respondent can affect only the publication and draft identified by
   opaque capabilities issued by Contentverse.
2. No public request may select or override a tenant through a header, query
   value, submitted answer, hostname, or document identifier.
3. Submitted answers and files remain confidential at rest and in transit and
   cannot become a Contentverse document before validation and malware policy
   complete.
4. Replay, retries, crashes, and concurrent requests must not create duplicate
   documents, content items, workflow instances, or folder structures.
5. Embeds and customer domains must preserve the hosted-form submission contract
   and must not weaken browser isolation.
6. Anonymous traffic must have bounded request, upload, verification, storage,
   and background-processing cost.

## Assets and trust boundaries

Protected assets include respondent PII, answers, signatures, uploaded files,
publication and mutation capabilities, OTP challenges, invitation prefill,
tenant/form/document mappings, encryption keys, generated PDFs, compound
documents, audit evidence, and workflow state.

The relevant boundaries are:

- An untrusted browser to the public Forms API.
- A customer website to the origin-allowlisted embed shell.
- Customer DNS and the public internet to the custom-domain ingress.
- The API to PostgreSQL and encrypted object storage.
- The API to Turnstile, email, DNS-over-HTTPS, and ClamAV.
- Quarantined staging to the trusted document repository.
- Authenticated tenant administration to immutable published snapshots.

Tenant identity for public traffic is resolved only after hashing an opaque
publication, invitation, access, mutation, or verification capability and
loading its server-side tenant binding. Tenant headers are never authoritative
on public endpoints.

## Threat and control matrix

| Area | Threat | Implemented controls | Verification |
| --- | --- | --- | --- |
| Publication links | Guessing, database disclosure, substitution | 256-bit random values, SHA-256 lookup hashes, tenant/form-bound protected recovery, rotation | Public capability and distribution tests |
| Mutation access | Editing another draft or upload | Separate 256-bit mutation capability bound to publication and submission | PostgreSQL adversarial suite |
| Invitations | Recipient bypass, replay, leaked prefill | Hashed invitation token, expiry/revocation, single-use transaction, verified mailbox, server-side prefill | Invitation integration coverage |
| OTP | Brute force and challenge substitution | Challenge-bound PBKDF2 hash, ten-minute expiry, attempt tracking, five requests per 15 minutes, one-use capability | Public security tests |
| Bot abuse | Automated starts and verification requests | Optional fail-closed Turnstile with exact action and hostname binding | FormSecurityAdapterTests |
| General anonymous abuse | Request floods and expensive path probing | Fixed-window client-plus-hashed-capability rate limit, no queue, stable 429 and Retry-After contract | FormSecurityAdapterTests |
| Answer tampering | Unknown fields, hidden required bypass, oversized signatures | Frozen-schema validation, rule reevaluation, unknown-field rejection, bounded signature model | PublicFormSecurityTests |
| Upload authorization | Cross-submission upload access | Publication, tenant, submission, upload, and mutation bindings on every operation | PostgreSQL adversarial suite |
| Upload exhaustion | Excess count, size, chunks, or offsets | Per-field count/size/type limits, 25 MiB ceiling, 4 MiB chunks, declared total, exact offsets | Public security and integration tests |
| Upload replay | Duplicate or conflicting chunks | SHA-256 plus offset idempotency; conflicting replay fails closed | PublicFormSecurityTests |
| Type confusion | Executable content under an allowed extension | Exact media allowlist and file-signature checks before commit | Public endpoint tests |
| Malware | Infected or unscanned file reaches repository | Encrypted quarantine, fail-closed ClamAV adapter, durable retry, only Ready uploads finalize | Adapter and PostgreSQL tests |
| Stored content | Staging or resulting-document disclosure | Provider-neutral encrypted object store and tenant-scoped object locators | Encrypted object-store integration |
| Finalization | Duplicate document/workflow after retry or crash | Durable state machine, leases, idempotency keys, pre/post-commit reconciliation | Phase 6 recovery suite |
| Filing path | Traversal or unsafe dynamic folder names | Token parser, canonical segment policy, length and unsafe-value rejection, concurrent create-or-find | Naming and path tests |
| Embed | Clickjacking or arbitrary framing | Exact HTTPS origin allowlist, publication CSP frame-ancestors, sandbox, no-store, no-referrer | Embed policy tests |
| Custom domain | Cross-tenant host claim or routing confusion | Globally unique normalized FQDN, TXT ownership proof, exact Host plus slug lookup | Custom-domain policy tests |
| Custom-domain SSRF | Health worker reaches internal services | DNS resolution followed by explicit public-address filtering, direct IP connection, hostname-valid TLS | API build and policy inspection |
| Certificate failure | Expired or invalid TLS keeps serving | Independent TLS validation, expiry state, three-failure degradation, hosted-link fallback | Health-state repository logic |
| Administration | Unauthorized publication/configuration | Feature, role, tenant, and row-version checks plus central audit records | Authorized endpoint suites |
| Information leakage | Sensitive values in public errors | Stable public-safe error codes; provider and scanner diagnostics remain internal | Adapter tests and endpoint review |

## Anonymous request budget

The API applies the Forms public rate-limit policy to every endpoint under the
public Forms route and to custom-domain shells. The default is 120 requests per
60 seconds for each remote-address and hashed-capability pair. The opaque token
is hashed before becoming a limiter key and never appears in the rejection
response.

Configuration:

    Forms__Public__RateLimit__PermitLimit=120
    Forms__Public__RateLimit__WindowSeconds=60

This application limit is defense in depth, not a replacement for CDN or ingress
connection, body-size, bandwidth, and distributed denial-of-service protection.
Deployments behind a proxy must validate that the API receives the intended
client address from a trusted proxy configuration; never trust arbitrary
forwarding headers from the public internet.

## Review findings

No unresolved Critical or High code finding was identified in this baseline
review.

The following Medium deployment risks remain release-gate items:

1. Reverse-proxy access logs can record opaque capabilities contained in request
   paths. Redact public form, invitation, upload, and receipt route segments and
   restrict log access and retention.
2. Client-address attribution depends on trusted ingress topology. Validate rate
   limiting with the production proxy chain and add edge-level budgets.
3. Custom-domain certificate issuance is environment-owned. Validate CNAME,
   Host preservation, automated issuance, renewal, and degraded fallback in each
   supported SaaS and on-prem topology.
4. DNS ownership is proven during onboarding but is not periodically re-proven.
   Operational domain offboarding must disable the host before ownership changes.

These items do not authorize disabling existing controls. Any exception requires
an owner, expiry date, compensating control, and product-security approval.

## Release evidence checklist

- Run the API and Forms security suites and archive their results.
- Run the conditional PostgreSQL adversarial suite against a clean migrated
  schema.
- Verify Turnstile valid, invalid, expired, replayed, wrong-action, and
  wrong-host behavior in production-like hosting.
- Verify clean, EICAR, unavailable-scanner, delayed-retry, and cleanup flows.
- Confirm public capabilities, OTP values, answers, filenames, and email
  addresses are absent from API, ingress, CDN, tracing, and exception logs.
- Confirm external requests cannot set an authoritative tenant identity.
- Confirm upload body, aggregate request, connection, and bandwidth limits at
  both ingress and application layers.
- Confirm embed CSP using an approved origin and an unapproved origin.
- Confirm custom-domain DNS proof, certificate issuance, renewal, Host routing,
  degradation, disable, and hosted fallback.
- Review dependencies and container/base-image vulnerabilities with the release
  security scanner.
- Record every finding with severity, owner, remediation, and acceptance status.

## Change rule

Any new public endpoint, upload type, capability, external provider, embed mode,
custom-domain behavior, or background finalization transition must update this
model and add a regression test before release.
