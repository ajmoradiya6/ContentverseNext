# Vendor Control Center

## Purpose

The Vendor Control Center is the governed, cross-tenant operations surface for
the Contentverse SaaS vendor. It is separate from customer administration:

- customer administrators manage one organization through `/administration/*`;
- authorized vendor employees monitor the SaaS estate through `/vendor`;
- a customer tenant header never grants vendor access.

The first milestone provides a dashboard, searchable customer directory,
customer details, entitled-feature activity, subscription projection, and
cross-tenant workload health. The Service Health view adds estate-wide service
heartbeats, dependency probes, versions, instance counts, and queue pressure.
It intentionally does not expose document names,
filenames, metadata values, OCR text, document content, credentials, or secrets.

## Vendor access and roles

Vendor endpoints require an authenticated Keycloak token. A configured group
or role performs the first secure bootstrap. After that, vendor administrators
manage people in **Vendor Users** and Contentverse stores their access role.
Secure bootstrap defaults are:

```text
/Contentverse/VendorAdmins
/Contentverse/VendorSupport

vendor.admin
vendor.viewer
vendor.support
```

Create one of those groups or realm/client roles in Keycloak and assign only
vendor employees who require cross-customer visibility. Do not add customer
`/Contentverse/Admins` groups to `VendorAdministration:AllowedGroups`.

The first bootstrap user is recorded as an active **Administrator**. They can
add other vendor employees by verified email; on first sign-in, Contentverse
binds the pending record to the immutable Keycloak subject. Administrators can
change roles and suspend access. The final active administrator cannot be
demoted or suspended.

Roles are server-enforced:

- **Administrator**: dashboards, customers, operational health, and vendor-user management.
- **Support**: dashboards, customers, and operational health.
- **Viewer**: read-only dashboard and customer views.

## API

| Method | Endpoint | Purpose |
|---|---|---|
| `GET` | `/vendor/me` | Verify the dedicated vendor authorization boundary. |
| `GET` | `/vendor/dashboard` | Estate-wide commercial, usage, and health totals. |
| `GET` | `/vendor/feature-usage` | Read estate-wide feature adoption, activity, and 30-day trend totals. |
| `GET` | `/vendor/feature-usage/{featureCode}` | Search and filter entitled customers for one feature. |
| `GET` | `/vendor/customer-risk` | Search explainable customer-success risk scores and 30-day trends. |
| `GET` | `/vendor/revenue` | Read currency-separated recurring-revenue projections, plan mix, and subscription risk. |
| `GET` | `/vendor/capacity` | Read seat, document, and storage forecasts and expansion opportunities. |
| `GET` | `/vendor/customers` | Search, filter, and page customer summaries. |
| `GET` | `/vendor/customers/{tenantId}` | Read one customer’s subscription, features, usage, and operations. |
| `GET` | `/vendor/platform-health` | Read cross-tenant workload exceptions. |
| `GET` | `/vendor/services` | Read service instances, dependencies, and queue health (Administrator/Support). |
| `GET` | `/vendor/incidents` | Search automatic incidents and read 30-day uptime (Administrator/Support). |
| `GET` | `/vendor/incidents/{incidentId}` | Read affected customers and the automated incident timeline. |
| `GET` | `/vendor/maintenance-windows` | Read recent and scheduled maintenance windows. |
| `POST` | `/vendor/maintenance-windows` | Schedule bounded incident suppression (Administrator). |
| `POST` | `/vendor/maintenance-windows/{id}/cancel` | Cancel future or active suppression (Administrator). |
| `GET` | `/vendor/users` | List the vendor access directory (Administrator). |
| `POST` | `/vendor/users` | Add a verified-email vendor user (Administrator). |
| `PUT` | `/vendor/users/{vendorUserId}` | Change role or status with optimistic concurrency (Administrator). |

The customer list supports `query`, `status`, `health`, `page`, and `pageSize`.
Page size is constrained to 10–100 records.

## Feature usage and adoption

The **Feature Usage** view provides both levels needed for product decisions:

- an estate-wide comparison of entitled customers, active customers, adoption
  percentage, activity trend, and last use for every feature;
- a feature-to-customer drill-down with plan, seats, active users, current and
  previous 30-day activity, and Active, Unused, or Declining status;
- a matching customer-level adoption summary in Customer 360.

Activity is derived from successful operational audit events and active feature
entitlements. Explicit feature checks, viewer routing, and repository document
operations are normalized to product feature codes. The comparison window is
the latest 30 days against the preceding 30 days. **Declining** means the
customer remains active but its activity decreased by more than 25 percent.

Migration `0085_vendor_feature_usage_postgresql.sql` adds a partial audit index
for these bounded aggregates. The projection stores and returns counts, feature
codes, tenant identifiers, and timestamps only. It does not inspect or expose
document names, metadata values, OCR, document content, or audit metadata
payload values other than the normalized `requiredFeature` routing code.

## Health semantics

- **Critical**: tenant inactive, subscription past due/suspended, or at least
  five outstanding workload exceptions.
- **Attention**: one or more workload exceptions, no meaningful activity for
  30 days, or assigned-seat utilization of at least 90 percent.
- **Healthy**: no current critical or attention condition.

Active users are active SaaS members with successful audited activity during
the previous 30 days. Service and worker identities are excluded.

## Customer success and risk

The **Customer Success & Risk** view combines subscription condition,
inactivity, feature adoption, usage decline, seat pressure, unresolved
operations, and repeated incidents into an explainable score from 0 to 100.
Scores below 25 are Healthy, scores from 25 through 49 Need Attention, and
scores of 50 or more are Critical. Each customer row lists the contributing
signals and their points, so the rating is never a black-box decision.

The view supports organization search and filters for risk level, category,
subscription status, and plan. Every row opens the existing Customer 360 view.
Migration `0086_vendor_customer_risk_postgresql.sql` retains one aggregate
score and level per customer per day for 90 days so trends accumulate without
storing customer content. Document names, filenames, metadata, OCR, and content
are neither inspected nor stored by this projection.

## Subscription and revenue analytics

The **Subscription & Revenue** view calculates projected monthly recurring
revenue from each active billing price multiplied by purchased seats. Annual
prices are normalized to one twelfth for MRR, and ARR is MRR multiplied by 12.
Trialing, suspended, and cancelled subscriptions do not contribute to projected
MRR. Past-due subscriptions remain in projected MRR but are also classified as
revenue at risk; active subscriptions scheduled to cancel are treated the same
way until their current period ends.

Currency totals are always presented separately and never converted or summed.
Subscriptions without an active price mapping are explicitly listed as
Unpriced. These figures are planning projections, not collected cash or
recognized accounting revenue: discounts, taxes, credits, refunds, failed
invoice collection, and provider fees are not persisted in the current local
billing model and therefore are excluded.

Migration `0087_vendor_revenue_analytics_postgresql.sql` retains daily projected
MRR and at-risk MRR by tenant and currency for 365 days. Snapshots contain only
commercial aggregates and identifiers; no payment credentials, invoice payloads,
customer documents, or customer content are stored.

## Capacity forecasting and expansion

The **Capacity & Expansion** view projects assigned seats, document counts, and
encrypted storage 30, 60, and 90 days forward using the latest 30-day net
growth. Seat exhaustion estimates use purchased seat capacity and net joined
minus removed memberships. Each recommendation includes its evidence, urgency,
opportunity score, and confidence based on available historical depth.

Contentverse currently defines a hard purchased-seat capacity but no plan-level
storage quota or ordered plan-upgrade hierarchy. The forecast therefore reports
storage growth and commercial-review opportunities without inventing a storage
limit or recommending a specific unsupported upgrade plan. Projections are
directional capacity-planning estimates, not guaranteed demand.

Migration `0088_vendor_capacity_forecast_postgresql.sql` retains daily aggregate
seat, document, and storage totals for 365 days. It stores no document names,
filenames, metadata, OCR, object keys, or customer content.

## Audit and privacy

Migration `0080_vendor_control_center_postgresql.sql` creates the immutable
`vendor_administration_audit` ledger. Dashboard and customer-detail access
records the vendor subject, display name, action, optional customer tenant,
correlation ID, and time. Migration `0082_vendor_users_postgresql.sql` adds the
vendor identity directory, role, status, version, sign-in state, and change
attribution. The tables contain no customer content.

The vendor UI reuses the normal Contentverse shell dimensions, Inter type,
semantic tokens, controls, tables, status treatments, and responsive behavior.
No separate dashboard theme or component library is introduced.

## Service health

Migration `0083_service_health_monitor_postgresql.sql` adds operational service
heartbeats. The API and every Contentverse worker report service key, instance,
version, environment, machine, start time, and heartbeat every 15 seconds. A
running service is considered down when no heartbeat arrives for 45 seconds;
instances never observed in the previous seven days are unknown.

The monitor covers the API plus document, PDF, Office, text-extraction, batch-
scanning, workflow, integration, and notification workers. It directly probes
PostgreSQL, Keycloak OpenID discovery, and the configured object-storage root.
It also aggregates pending, processing, failed, and oldest-pending signals for
document, notification, workflow, integration, and capture queues. Heartbeats
and health responses contain no tenant payloads or customer content.

## Automated incidents and availability

Migration `0084_vendor_incidents_postgresql.sql` adds bounded health samples,
automatically managed incidents, immutable incident transitions, and planned
maintenance windows. The API evaluates health every 30 seconds. A PostgreSQL
advisory transaction lock makes evaluation safe when multiple API instances
are running. A partial unique index permits only one open incident for each
service, dependency, or queue, providing durable deduplication.

Down services and dependencies are critical, down queues and unknown/stopped
services are high severity, and degraded signals are warning or high depending
on source. When a signal becomes healthy, a recovery event is recorded; the
incident resolves automatically only after the configured 60-second stability
window. There are intentionally no acknowledgement, assignment, note, or
manual-resolution actions.

Availability is calculated from retained operational samples and exposed as a
30-day daily series. Samples older than 90 days are deleted by the evaluator.
Affected-customer projections contain tenant identifiers and display names
only; customer documents, filenames, metadata, OCR, and content are excluded.

Maintenance windows can cover the whole platform, a source type, or one source
key. They suppress only new matching incidents while active; existing incidents
continue through normal automatic recovery. Creation and cancellation require
the Administrator role and are written to the vendor audit ledger.

Incident email delivery uses the existing durable notification outbox. Set
`VendorAdministration:IncidentMonitoring:NotificationTenantId` to a tenant
with an enabled email profile. Active vendor Administrators and Support users
are recipients. If no notification tenant is configured, incidents are still
persisted and visible while email delivery remains disabled.

## Configurable alerts and notifications

Migration `0089_vendor_alerts_postgresql.sql` adds versioned alert rules,
automatically managed active/recovered alerts, and delivery history. Rules can
monitor customer risk, inactivity, adoption and usage decline, subscription
state, trial expiry, seat pressure, storage growth, and open incidents. A rule
can cover the full SaaS estate, one plan, or one customer.

The evaluator runs every minute and pages through the complete customer estate.
It uses a PostgreSQL advisory lock per rule so multiple API instances do not
produce duplicate state transitions. Immediate rules use a configurable
cooldown; daily and weekly frequencies limit repeated notifications to their
respective interval. An alert recovers automatically when its signal returns to
normal and reopens as a new generation if that signal later recurs. There are
no acknowledge, assignment, note, or manual-resolution actions.

The Alerts page at `/vendor/alerts` contains rule configuration, active alerts,
and in-app/email delivery history. Vendor Administrators can create, edit,
enable, and disable rules; other authorized vendor roles have read-only access.
Email uses the same durable outbox and notification-tenant setting as incidents,
with active vendor Administrators and Support users as recipients. Rule and
alert records contain aggregate commercial and operational signals only—never
document names, metadata, OCR, object keys, credentials, or customer content.

## Operational diagnostics and live logs

The **Operational Diagnostics** page at `/vendor/diagnostics` presents grouped
operational issues before the underlying live-log stream. Repeated messages are
fingerprinted after dynamic values and secrets are removed, then summarized by
service, category, severity, occurrence count, affected-customer count, first
and last observation, and a suggested investigation area. The secondary log
view refreshes every five seconds and can be paused.

Vendor Support and Administrator roles can filter by service, minimum severity,
time range, tenant identifier, text, and trace ID. Results are limited to 500
events and at most 24 hours by default. The API masks common passwords, secrets,
API keys, bearer tokens, connection-string values, email addresses, and Windows
user-profile paths and truncates oversized messages. Applications must still
follow the logging policy and never write document content, OCR, credentials,
or payment data to logs.

Local development reads bounded tails of the existing `.local/*.stdout.log`
and `.local/*.stderr.log` files, so it works with the current PowerShell start
scripts without a database table or a browser-side filesystem permission. For
scaled deployments, set `VendorAdministration:Diagnostics:Enabled=true` and
configure `Endpoint` for Grafana Loki. The Loki streams should use
`job=contentverse-*` and, where available, the `service`, `instance`,
`environment`, `tenant_id`, `trace_id`, and `correlation_id` labels. Optional
multi-tenant Loki headers are configured through `TenantHeader` and
`TenantValue`. A bounded seven-day local Loki deployment definition is provided
under `ops/observability`; the production collector and storage should remain
outside the Contentverse transactional PostgreSQL database.

Request traces are assembled on the backend from sanitized events sharing a
trace ID. Correlation IDs are used as the trace key when a worker has not yet
emitted a separate trace ID. The API writes a completion event for every request
with its W3C trace ID, correlation ID, method, path, status, and duration, and
returns the correlation ID in the response header. The diagnostics trace view
shows the ordered service sequence, elapsed time, failure state, and event
timeline. This capture occurs through normal backend logging and does not depend
on the vendor UI being open.

Each incident detail page obtains backend diagnostic context for the exact
incident window, including five minutes before detection and five minutes after
the last observation or recovery. Events are matched by service/source key and
the incident's affected tenant identifiers. The result includes related error
groups, sanitized logs, and request traces, plus a link to the diagnostics page
with the historical time window preselected. This is contextual correlation;
it does not copy raw logs into the incident or PostgreSQL tables.
