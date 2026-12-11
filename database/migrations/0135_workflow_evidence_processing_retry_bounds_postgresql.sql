ALTER TABLE workflow_evidence_processing_jobs
    ADD COLUMN IF NOT EXISTS maximum_attempts integer NOT NULL DEFAULT 5
    CHECK (maximum_attempts BETWEEN 1 AND 20);

WITH exhausted AS (
    UPDATE workflow_evidence_processing_jobs job
    SET status = 'DeadLettered',
        last_error_code = COALESCE(job.last_error_code, 'EvidenceProcessingAttemptsExhausted'),
        completed_at = COALESCE(job.completed_at, now()),
        locked_by = NULL, locked_at = NULL
    WHERE job.status IN ('Pending', 'Processing', 'RetryScheduled')
      AND job.attempt_count >= job.maximum_attempts
    RETURNING job.*)
INSERT INTO audit_events (
    audit_event_id, tenant_id, user_id, action, entity_type,
    entity_id, succeeded, failure_reason, metadata_json, occurred_at)
SELECT gen_random_uuid(), exhausted.tenant_id, 'system:migration',
    'workflow.evidence_processing_dead_lettered',
    'WorkflowEvidenceProcessingJob',
    CAST(exhausted.evidence_processing_job_id AS text), false,
    exhausted.last_error_code,
    jsonb_build_object(
        'documentId', CAST(exhausted.document_id AS text),
        'evidenceRequirementId', CAST(exhausted.evidence_requirement_id AS text),
        'evidenceFileId', CAST(exhausted.evidence_file_id AS text),
        'attemptCount', exhausted.attempt_count,
        'maximumAttempts', exhausted.maximum_attempts,
        'migration', '0135'), now()
FROM exhausted;

COMMENT ON COLUMN workflow_evidence_processing_jobs.maximum_attempts IS
    'Bounded safety/analyzer attempts before fail-closed human resolution and audited dead-letter recovery.';
