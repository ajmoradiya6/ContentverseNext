ALTER TABLE document_processing_jobs
    ADD COLUMN IF NOT EXISTS lease_id uuid NULL;

-- Legacy active rows have no claim identity, so ownership cannot be proven.
-- Exhausted rows terminate; the remainder return to the bounded retry path.
UPDATE document_processing_jobs
SET status = 'DeadLettered',
    completed_at = COALESCE(completed_at, now()),
    error_code = COALESCE(error_code, 'LeaseIdentityUpgradeExhausted'),
    error_message = COALESCE(error_message,
        'The processing job had exhausted its attempts before lease identity was introduced.'),
    lease_expires_at = NULL,
    lease_id = NULL,
    updated_at = now()
WHERE status IN ('Queued', 'Processing')
  AND attempts >= 3;

UPDATE document_processing_jobs
SET status = 'Queued',
    started_at = NULL,
    lease_expires_at = NULL,
    lease_id = NULL,
    updated_at = now()
WHERE status = 'Processing'
  AND attempts < 3;

UPDATE document_processing_jobs
SET lease_expires_at = NULL,
    lease_id = NULL
WHERE status <> 'Processing'
  AND (lease_expires_at IS NOT NULL OR lease_id IS NOT NULL);

ALTER TABLE document_processing_jobs
    DROP CONSTRAINT IF EXISTS ck_document_processing_jobs_lease_state;

ALTER TABLE document_processing_jobs
    ADD CONSTRAINT ck_document_processing_jobs_lease_state CHECK (
        (status = 'Processing' AND lease_expires_at IS NOT NULL AND lease_id IS NOT NULL)
        OR
        (status <> 'Processing' AND lease_expires_at IS NULL AND lease_id IS NULL)
    );

CREATE UNIQUE INDEX IF NOT EXISTS ux_document_processing_jobs_lease_id
    ON document_processing_jobs(lease_id)
    WHERE lease_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_document_processing_jobs_expired_lease
    ON document_processing_jobs(lease_expires_at, priority, created_at)
    WHERE status = 'Processing';
