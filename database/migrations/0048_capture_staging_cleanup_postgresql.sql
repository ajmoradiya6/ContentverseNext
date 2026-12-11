ALTER TABLE capture_sessions
    ADD COLUMN staging_cleanup_claim_id uuid NULL,
    ADD COLUMN staging_cleanup_lease_expires_at timestamptz NULL,
    ADD COLUMN staging_cleanup_completed_at timestamptz NULL,
    ADD COLUMN staging_cleanup_attempts integer NOT NULL DEFAULT 0
        CHECK (staging_cleanup_attempts >= 0),
    ADD COLUMN staging_cleanup_error text NULL;

ALTER TABLE capture_pages
    ADD COLUMN staging_deleted_at timestamptz NULL;

CREATE INDEX ix_capture_sessions_staging_cleanup
    ON capture_sessions (status, completed_at, staging_cleanup_lease_expires_at)
    WHERE status IN ('Completed', 'Failed', 'Expired')
      AND staging_cleanup_completed_at IS NULL;

CREATE INDEX ix_capture_pages_staging_cleanup
    ON capture_pages (tenant_id, session_id)
    WHERE staging_deleted_at IS NULL;

COMMENT ON COLUMN capture_sessions.staging_cleanup_claim_id IS
    'Short-lived maintenance-worker claim. It never grants access to a completed document.';
COMMENT ON COLUMN capture_sessions.staging_cleanup_completed_at IS
    'Time encrypted capture staging objects were deleted after terminal-session retention elapsed.';
COMMENT ON COLUMN capture_pages.staging_deleted_at IS
    'Deletion marker for the temporary encrypted capture object; page manifest evidence remains retained.';
