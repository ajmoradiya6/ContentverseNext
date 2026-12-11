ALTER TABLE workflow_integration_jobs
    ADD COLUMN lease_expires_at timestamptz NULL;

-- Legacy claims did not persist the duration used to interpret locked_at. Return
-- them to the durable retry path instead of guessing ownership during upgrade.
UPDATE workflow_integration_jobs
SET status = 'RetryScheduled',
    available_at = now(),
    locked_by = NULL,
    locked_at = NULL,
    lease_expires_at = NULL,
    last_error_code = 'IntegrationLeaseUpgradeRequeued',
    last_error_message = NULL
WHERE status = 'Processing';

ALTER TABLE workflow_integration_jobs
    ADD CONSTRAINT ck_workflow_integration_jobs_lease_state
    CHECK ((status = 'Processing'
            AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
        OR (status <> 'Processing'
            AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_workflow_integration_jobs_lease_expiry
    ON workflow_integration_jobs(lease_expires_at)
    WHERE status = 'Processing';
