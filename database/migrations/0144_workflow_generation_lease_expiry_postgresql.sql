ALTER TABLE workflow_generation_jobs
    ADD COLUMN lease_expires_at timestamptz NULL;

UPDATE workflow_generation_jobs
SET status = 'RetryScheduled',
    available_at = now(),
    locked_by = NULL,
    locked_at = NULL,
    lease_expires_at = NULL,
    last_error_code = 'GenerationLeaseUpgradeRequeued'
WHERE status = 'Processing';

ALTER TABLE workflow_generation_jobs
    ADD CONSTRAINT ck_workflow_generation_jobs_lease_state
    CHECK ((status = 'Processing'
            AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
        OR (status <> 'Processing'
            AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_workflow_generation_jobs_lease_expiry
    ON workflow_generation_jobs(lease_expires_at)
    WHERE status = 'Processing';
