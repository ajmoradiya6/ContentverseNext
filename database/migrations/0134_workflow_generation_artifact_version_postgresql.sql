ALTER TABLE workflow_generation_jobs
    ADD COLUMN IF NOT EXISTS generated_item_version_id uuid NULL;

UPDATE workflow_generation_jobs
SET status = 'NeedsResolution',
    last_error_code = 'GenerationArtifactVersionUnavailable'
WHERE status = 'Succeeded'
  AND (generated_content_item_id IS NULL OR generated_item_version_id IS NULL);

INSERT INTO audit_events (
    audit_event_id, tenant_id, user_id, action, entity_type,
    entity_id, succeeded, failure_reason, metadata_json, occurred_at)
SELECT gen_random_uuid(), tenant_id, 'system:migration',
    'workflow.generation_failed', 'WorkflowGenerationJob',
    CAST(workflow_generation_job_id AS text), false,
    'GenerationArtifactVersionUnavailable',
    jsonb_build_object(
        'documentId', CAST(document_id AS text),
        'workflowInstanceId', CAST(workflow_instance_id AS text),
        'nodeId', CAST(node_id AS text),
        'migration', '0134'), now()
FROM workflow_generation_jobs
WHERE status = 'NeedsResolution'
  AND last_error_code = 'GenerationArtifactVersionUnavailable'
  AND generated_item_version_id IS NULL;

ALTER TABLE workflow_generation_jobs
    DROP CONSTRAINT IF EXISTS workflow_generation_jobs_succeeded_artifact_check;
ALTER TABLE workflow_generation_jobs
    ADD CONSTRAINT workflow_generation_jobs_succeeded_artifact_check
    CHECK (status <> 'Succeeded' OR
        (generated_content_item_id IS NOT NULL AND generated_item_version_id IS NOT NULL));

ALTER TABLE workflow_generation_jobs
    DROP CONSTRAINT IF EXISTS workflow_generation_jobs_generated_version_fkey;
ALTER TABLE workflow_generation_jobs
    ADD CONSTRAINT workflow_generation_jobs_generated_version_fkey
    FOREIGN KEY (tenant_id, generated_content_item_id, generated_item_version_id)
    REFERENCES document_content_item_versions(tenant_id, content_item_id, item_version_id);

COMMENT ON COLUMN workflow_generation_jobs.generated_item_version_id IS
    'Exact immutable content-item version produced by this generation job; downstream Workflow links must never resolve a later current version.';
