ALTER TABLE document_processing_jobs
    ADD COLUMN priority integer NOT NULL DEFAULT 100
        CHECK (priority BETWEEN 0 AND 1000);

DROP INDEX IF EXISTS ix_document_processing_jobs_queue;
CREATE INDEX ix_document_processing_jobs_queue
    ON document_processing_jobs(status, job_type, priority, created_at);

COMMENT ON COLUMN document_processing_jobs.priority IS
    'Lower values run first. Interactive work precedes bounded maintenance backfills.';
