ALTER TABLE email_notification_jobs
    ADD COLUMN lease_expires_at timestamptz NULL;

UPDATE email_notification_jobs
SET status = 'RetryScheduled',
    available_at = now(),
    locked_by = NULL,
    locked_at = NULL,
    lease_expires_at = NULL,
    last_error_code = 'NotificationLeaseUpgradeRequeued',
    last_error_message = 'A legacy processing lease was requeued because its exact expiry was not persisted.'
WHERE status = 'Processing';

UPDATE email_notification_jobs
SET locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
WHERE status <> 'Processing';

ALTER TABLE email_notification_jobs
    ADD CONSTRAINT ck_email_notification_jobs_lease_state CHECK (
        (status = 'Processing' AND locked_by IS NOT NULL
            AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
        OR
        (status <> 'Processing' AND locked_by IS NULL
            AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_email_notification_jobs_lease_expiry
    ON email_notification_jobs(lease_expires_at)
    WHERE status = 'Processing';

ALTER TABLE workflow_sms_notification_jobs
    ADD COLUMN lease_expires_at timestamptz NULL;

UPDATE workflow_sms_notification_jobs
SET status = 'RetryScheduled',
    available_at = now(),
    locked_by = NULL,
    locked_at = NULL,
    lease_expires_at = NULL,
    last_error_code = 'NotificationLeaseUpgradeRequeued',
    last_error_message = 'A legacy processing lease was requeued because its exact expiry was not persisted.'
WHERE status = 'Processing';

UPDATE workflow_sms_notification_jobs
SET locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
WHERE status <> 'Processing';

ALTER TABLE workflow_sms_notification_jobs
    ADD CONSTRAINT ck_workflow_sms_notification_jobs_lease_state CHECK (
        (status = 'Processing' AND locked_by IS NOT NULL
            AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
        OR
        (status <> 'Processing' AND locked_by IS NULL
            AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_workflow_sms_notification_jobs_lease_expiry
    ON workflow_sms_notification_jobs(lease_expires_at)
    WHERE status = 'Processing';
