# Email Notifications

## Flow

1. An authenticated `DocumentManager` or `TenantAdmin` posts to `POST /notifications/email`.
2. The API validates addresses and tenant/room ownership and writes `email_notification_jobs`.
3. `Contentverse.Worker.Notification` claims one eligible row using `FOR UPDATE SKIP LOCKED`.
4. The worker resolves `notifications.email-enabled`, the effective room/tenant SMTP profile, and any external password reference.
5. Delivery succeeds, schedules a retry, or moves permanently to `DeadLettered`.
6. `GET /notifications/email/{notificationId}` returns status without exposing message content.

Tenant administrators can view aggregate notification health in **Organization → Notification delivery**. The panel reads `GET /api/admin/notifications/health` and reports in-app volume, unread/action-required counts, email queue state, delivery totals, oldest pending age, and the latest failure code. It never returns recipients, subjects, bodies, or notification messages.

Send `Idempotency-Key` on POST requests. Repeating a request with the same tenant and key returns the original notification receipt instead of creating another job.

## Delivery Modes

`NotificationDelivery:Mode=DryRun` validates the complete queue and configuration flow without contacting SMTP. It is the repository default for local development.

`NotificationDelivery:Mode=Smtp` uses the built-in SMTP adapter. It supports no transport security and STARTTLS. Implicit TLS is rejected until a dedicated transport adapter is added.

The current secret resolver supports `Environment` references. Vault, Azure Key Vault, AWS Secrets Manager, and encrypted-database adapters remain explicit implementations rather than unsafe fallbacks.

## Worker Configuration

```json
{
  "ConnectionStrings": {
    "Contentverse": "Host=localhost;Port=5432;Database=contentverse;Username=contentverse;Password=contentverse_dev_password"
  },
  "NotificationDelivery": {
    "Mode": "DryRun"
  },
  "NotificationWorker": {
    "PollIntervalSeconds": 2,
    "LeaseDurationSeconds": 120
  }
}
```

Production must supply settings through environment variables or a deployment secret source. Do not place production credentials in JSON files.

## PostgreSQL Operations

```sql
SELECT notification_id, tenant_id, room_id, status, attempts, max_attempts,
       last_error_code, available_at, created_at, sent_at
FROM email_notification_jobs
ORDER BY created_at DESC;
```

Never expose `to_addresses_json`, `subject`, or `body` in general operational dashboards. Define an outbox retention job after compliance and support requirements establish the required period.

User-notification retention is independent from the email outbox. Dismissed and resolved in-app notifications are removed in bounded, indexed batches configured by `Notifications:Retention:BatchSize` so cleanup does not hold long-running locks on a busy tenant database.
