ALTER TABLE form_submission_uploads
    ADD COLUMN scan_attempts integer NOT NULL DEFAULT 0 CHECK (scan_attempts >= 0),
    ADD COLUMN scan_next_attempt_at timestamptz NULL,
    ADD COLUMN scan_lease_until timestamptz NULL,
    ADD COLUMN scan_error_code text NULL,
    ADD COLUMN scanned_at timestamptz NULL;

CREATE INDEX ix_form_submission_uploads_scan_queue
    ON form_submission_uploads(status, scan_next_attempt_at, created_at)
    WHERE status = 'Quarantined';
CREATE INDEX ix_form_submission_uploads_expiry
    ON form_submission_uploads(expires_at) WHERE status IN ('Uploading','Quarantined','Rejected','Expired');
