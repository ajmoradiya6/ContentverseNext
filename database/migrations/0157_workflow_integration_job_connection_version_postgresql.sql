ALTER TABLE workflow_integration_jobs
    ADD COLUMN connection_version bigint NULL;

UPDATE workflow_integration_jobs job
SET connection_version = connection.row_version
FROM integration_connections connection
WHERE connection.tenant_id = job.tenant_id
  AND connection.connection_id = job.connection_id;

ALTER TABLE workflow_integration_jobs
    ALTER COLUMN connection_version SET NOT NULL,
    ADD CONSTRAINT ck_workflow_integration_job_connection_version
        CHECK (connection_version > 0);

CREATE INDEX ix_workflow_integration_jobs_connection_version
    ON workflow_integration_jobs(tenant_id, connection_id, connection_version)
    WHERE status IN ('Pending', 'Processing', 'AwaitingCallback', 'RetryScheduled');

COMMENT ON COLUMN workflow_integration_jobs.connection_version IS
    'Immutable integration connection configuration row version selected when this Workflow job was created.';
