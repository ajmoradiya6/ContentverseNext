ALTER TABLE form_submissions
    ADD COLUMN finalization_lease_id uuid NULL;

-- Timestamp-only claims cannot prove worker ownership. Migrations run with the
-- finalization worker stopped, so release legacy claims before enforcing pairing.
UPDATE form_submissions
SET finalization_lease_until = NULL
WHERE finalization_lease_until IS NOT NULL;

ALTER TABLE form_submissions
    ADD CONSTRAINT ck_form_submissions_finalization_lease_identity
    CHECK ((finalization_lease_id IS NULL) = (finalization_lease_until IS NULL));
