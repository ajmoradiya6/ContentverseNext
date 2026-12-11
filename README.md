# ContentverseNext

This folder is the clean-start implementation area for the Contentverse revamp.

Recommended direction:

- Build the new platform as a modular product first, then split services only where scale, deployment, or licensing boundaries require it.
- Use the repository-pinned `.NET 9` SDK for the current foundation; evaluate the next LTS upgrade as a planned platform change.
- Keep the existing Java server and Java web application behind compatibility adapters during migration; retire modules gradually.
- Use `React + TypeScript` for the web client.
- Use PostgreSQL for the new platform database while migration adapters read legacy SQL Server rooms during the transition.
- Use OpenFeature-compatible feature evaluation, but separate feature flags from paid entitlements.

Folder map:

- `docs/current-system-assessment.md` - what exists today and the key risks found from code inspection.
- `docs/target-architecture.md` - proposed SaaS and on-prem architecture.
- `docs/feature-flags-and-licensing.md` - feature flag, entitlement, and anti-tamper model.
- `docs/licensing-and-packaging-model.md` - SaaS/on-premises offers, group mapping, seat rules, and licensing implementation plan.
- `docs/saas-plan-and-members.md` - SaaS subscription projection, member invitations, capacity, identity, API, and security rules.
- `docs/saas-tenant-provisioning.md` - atomic control-plane provisioning, idempotency, CLI operation, and local SaaS startup.
- `docs/migration-roadmap.md` - phased rewrite plan.
- `docs/repo-organization.md` - proposed clean repo layout.
- `docs/technology-decisions.md` - recommended stack and rationale.
- `docs/cost-effective-stack.md` - low-cost/free technology options for Linux hosting.
- `docs/identity-model.md` - internal identity model and AD/Entra provider strategy.
- `docs/access-administration.md` - canonical user provisioning, group/profile mapping, secure bootstrap, and access APIs.
- `docs/vendor-control-center.md` - vendor-only cross-tenant dashboard, customer monitoring, authorization, health, and privacy boundary.
- `docs/license-format.md` - unsigned development license now, signed license later.
- `docs/keycloak-setup.md` - Keycloak local setup and AD/LDAP federation notes.
- `docs/service-boundaries.md` - core API and worker service split.
- `docs/postgresql-persistence.md` - DB-backed repositories, audit trail, and job queue.
- `docs/architecture-decisions.md` - explicit architecture decisions and exit criteria.
- `docs/implementation-status.md` - completed product slices, modernization principle, and immediate next step.
- `docs/database-migrator.md` - repeatable PostgreSQL migration runner.
- `docs/marketplace-solution-packs.md` - tenant-installed, industry-neutral solution-pack architecture and authoring rules.
- `docs/license-import.md` - import license payloads into DB-backed entitlements.
- `docs/local-postgresql-test.md` - local DB startup, migration, import, and verification commands.
- `docs/centralized-configuration.md` - deployment, room, configuration, SMTP, secret-reference, caching, and API model.
- `docs/email-notifications.md` - durable email outbox, worker lifecycle, delivery modes, retries, and test procedure.
- `docs/user-preferences.md` - canonical users, preference inheritance, API, validation, history, and exclusions.
- `docs/admin-configuration-migration.md` - identity-provider administration, typed admin settings, reset behavior, and legacy property import.
- `docs/document-object-storage.md` - all.zip replacement, immutable artifacts, encryption, API, and legacy import.
- `docs/folders-and-document-lifecycle.md` - Explorer-style folders, metadata moves, lifecycle rules, and rollout.
- `docs/document-format-capability-registry.md` - centralized format catalog, action matrix, policy hierarchy, and handler rules.
- `docs/viewer-capability-routing.md` - entitlement-aware Syncfusion/browser/specialized routing and worker boundary.
- `docs/ui-design-system.md` - approved Contentverse Next visual language, design tokens, and UI consistency rules.
- `docs/ui-component-standards.md` - concrete reusable component dimensions, dialog rules, Explorer behavior, and UI completion checklist.
- `docs/capture-and-scanning.md` - Linux capture backend, cross-platform agent contract, governed document finalization, and automation roadmap.
- `docs/contentverse-forms-implementation-plan.md` - external Forms architecture, phased delivery, security, finalization, and rollout requirements.
- `docs/forms-public-security-adapters.md` - Cloudflare Turnstile and local ClamAV configuration, failure behavior, and deployment verification.
- `src/Contentverse.Web/` - React and TypeScript web client with runtime OIDC/API configuration and the document workspace.
- `src/` - placeholder structure for future implementation.
- `ops/` - deployment, packaging, and environment templates.
- `database/` - schema migration and seed-data location.

This is an incremental implementation, not a finished product. Keep current hotfix work isolated while bounded contexts move here behind tested contracts.
