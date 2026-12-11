BEGIN;

ALTER TABLE workflow_integration_jobs
    ADD COLUMN IF NOT EXISTS callback_capability_hash text NULL,
    ADD COLUMN IF NOT EXISTS callback_expires_at timestamptz NULL;

ALTER TABLE workflow_integration_jobs
    DROP CONSTRAINT IF EXISTS workflow_integration_jobs_status_check;

ALTER TABLE workflow_integration_jobs
    ADD CONSTRAINT workflow_integration_jobs_status_check CHECK (status IN (
        'Pending', 'Processing', 'AwaitingCallback', 'RetryScheduled',
        'Succeeded', 'DeadLettered', 'NeedsResolution'));

ALTER TABLE workflow_integration_jobs
    ADD CONSTRAINT workflow_integration_jobs_callback_capability_check CHECK (
        callback_capability_hash IS NULL
        OR callback_capability_hash ~ '^[0-9a-f]{64}$');

ALTER TABLE workflow_integration_jobs
    DROP CONSTRAINT IF EXISTS workflow_integration_jobs_callback_state_check;

ALTER TABLE workflow_integration_jobs
    ADD CONSTRAINT workflow_integration_jobs_callback_state_check CHECK (
        (status = 'AwaitingCallback'
            AND callback_capability_hash IS NOT NULL AND callback_expires_at IS NOT NULL)
        OR (status <> 'AwaitingCallback'
            AND callback_capability_hash IS NULL AND callback_expires_at IS NULL));

CREATE UNIQUE INDEX IF NOT EXISTS ux_workflow_integration_jobs_callback_capability
    ON workflow_integration_jobs(callback_capability_hash)
    WHERE callback_capability_hash IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_workflow_integration_jobs_callback_expiry
    ON workflow_integration_jobs(callback_expires_at)
    WHERE status = 'AwaitingCallback';

COMMIT;
