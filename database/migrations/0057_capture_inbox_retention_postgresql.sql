ALTER TABLE capture_sessions
    ADD COLUMN inbox_retain_until timestamptz NULL;

CREATE INDEX ix_capture_sessions_inbox
    ON capture_sessions(tenant_id, updated_at DESC)
    WHERE status = 'Open' AND inbox_retain_until IS NOT NULL;

COMMENT ON COLUMN capture_sessions.inbox_retain_until IS
    'Independent retention deadline for staged Capture Inbox content. It must not extend the short-lived scanner agent token expiry.';
