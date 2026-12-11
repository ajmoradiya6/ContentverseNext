ALTER TABLE form_submission_uploads
    ADD COLUMN scan_lease_id uuid NULL;

-- Deployments apply migrations while workers are stopped. Clear any legacy
-- timestamp-only claims so every post-upgrade completion proves lease ownership.
UPDATE form_submission_uploads
SET scan_lease_until = NULL
WHERE scan_lease_until IS NOT NULL;

ALTER TABLE form_submission_uploads
    ADD CONSTRAINT ck_form_submission_uploads_scan_lease_identity
    CHECK ((scan_lease_id IS NULL) = (scan_lease_until IS NULL));
