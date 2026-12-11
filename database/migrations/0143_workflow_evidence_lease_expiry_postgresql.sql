ALTER TABLE workflow_evidence_processing_jobs
    ADD COLUMN lease_expires_at timestamptz NULL;

UPDATE workflow_evidence_processing_jobs
SET status = 'RetryScheduled',
    available_at = now(),
    locked_by = NULL,
    locked_at = NULL,
    lease_expires_at = NULL,
    last_error_code = 'EvidenceLeaseUpgradeRequeued'
WHERE status = 'Processing';

ALTER TABLE workflow_evidence_processing_jobs
    ADD CONSTRAINT ck_workflow_evidence_processing_jobs_lease_state
    CHECK ((status = 'Processing'
            AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
        OR (status <> 'Processing'
            AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_workflow_evidence_processing_lease_expiry
    ON workflow_evidence_processing_jobs(lease_expires_at)
    WHERE status = 'Processing';
