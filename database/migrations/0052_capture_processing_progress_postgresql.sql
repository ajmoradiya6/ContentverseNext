CREATE TABLE IF NOT EXISTS capture_processing_progress (
    tenant_id text NOT NULL,
    session_id uuid NOT NULL,
    stage text NOT NULL,
    current_item text NULL,
    completed_items integer NOT NULL DEFAULT 0 CHECK (completed_items >= 0),
    total_items integer NOT NULL DEFAULT 0 CHECK (total_items >= 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, session_id),
    CONSTRAINT fk_capture_processing_progress_session
        FOREIGN KEY (tenant_id, session_id)
        REFERENCES capture_sessions (tenant_id, session_id)
        ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_capture_processing_progress_updated
    ON capture_processing_progress (tenant_id, updated_at DESC);
