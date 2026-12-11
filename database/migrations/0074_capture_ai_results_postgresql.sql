CREATE TABLE capture_ai_results (
    job_id uuid PRIMARY KEY REFERENCES document_processing_jobs(job_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    session_id uuid NOT NULL REFERENCES capture_sessions(session_id) ON DELETE CASCADE,
    capability text NOT NULL,
    model_id text NOT NULL,
    page_ordinals integer[] NOT NULL,
    result_json jsonb NOT NULL,
    completed_at timestamptz NOT NULL
);

CREATE INDEX ix_capture_ai_results_session
    ON capture_ai_results(tenant_id, session_id, completed_at DESC);

COMMENT ON TABLE capture_ai_results IS
    'Durable, tenant-scoped results produced by explicitly authorized capture AI jobs.';
