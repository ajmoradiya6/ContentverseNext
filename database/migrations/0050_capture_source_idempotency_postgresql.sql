ALTER TABLE capture_sessions
    ADD COLUMN source_fingerprint text NULL,
    ADD COLUMN source_name text NULL,
    ADD COLUMN source_relative_path text NULL,
    ADD COLUMN source_watch_id uuid NULL;

ALTER TABLE capture_sessions
    ADD CONSTRAINT ck_capture_sessions_source_fingerprint
        CHECK (source_fingerprint IS NULL OR source_fingerprint ~ '^[0-9a-f]{64}$'),
    ADD CONSTRAINT ck_capture_sessions_source_name
        CHECK (source_name IS NULL OR length(btrim(source_name)) BETWEEN 1 AND 255),
    ADD CONSTRAINT ck_capture_sessions_source_relative_path
        CHECK (source_relative_path IS NULL OR length(btrim(source_relative_path)) BETWEEN 1 AND 1000),
    ADD CONSTRAINT fk_capture_sessions_source_watch
        FOREIGN KEY (tenant_id, source_watch_id)
        REFERENCES capture_watch_enrollments(tenant_id, watch_id);

CREATE UNIQUE INDEX ux_capture_sessions_active_source
    ON capture_sessions (tenant_id, profile_id, source_fingerprint)
    WHERE source_fingerprint IS NOT NULL AND status NOT IN ('Failed', 'Expired');

CREATE INDEX ix_capture_sessions_source_history
    ON capture_sessions (tenant_id, profile_id, source_fingerprint, created_at DESC)
    WHERE source_fingerprint IS NOT NULL;

COMMENT ON COLUMN capture_sessions.source_fingerprint IS
    'SHA-256 of the stable source manifest and content. Prevents duplicate governed ingestion across agent retries and reinstalls.';
