ALTER TABLE capture_sessions DROP CONSTRAINT capture_sessions_status_check;
ALTER TABLE capture_sessions
    ADD CONSTRAINT capture_sessions_status_check
        CHECK (status IN ('Open', 'Queued', 'Processing', 'NeedsReview', 'Completed', 'Failed', 'Expired', 'Duplicate')),
    ADD COLUMN duplicate_of_session_id uuid NULL;

ALTER TABLE capture_sessions
    ADD CONSTRAINT fk_capture_sessions_duplicate_source
        FOREIGN KEY (tenant_id, duplicate_of_session_id)
        REFERENCES capture_sessions(tenant_id, session_id),
    ADD CONSTRAINT ck_capture_sessions_duplicate_source
        CHECK ((status = 'Duplicate' AND duplicate_of_session_id IS NOT NULL)
            OR (status <> 'Duplicate' AND duplicate_of_session_id IS NULL));

DROP INDEX ux_capture_sessions_active_source;
CREATE UNIQUE INDEX ux_capture_sessions_active_source
    ON capture_sessions (tenant_id, profile_id, source_fingerprint)
    WHERE source_fingerprint IS NOT NULL AND status NOT IN ('Failed', 'Expired', 'Duplicate');

CREATE INDEX ix_capture_sessions_duplicate_source
    ON capture_sessions (tenant_id, duplicate_of_session_id)
    WHERE duplicate_of_session_id IS NOT NULL;

COMMENT ON COLUMN capture_sessions.duplicate_of_session_id IS
    'Existing governed capture session that owns a duplicate uploaded-folder source identity.';
