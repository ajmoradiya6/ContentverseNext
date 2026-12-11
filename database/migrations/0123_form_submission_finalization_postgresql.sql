ALTER TABLE form_submissions
    ADD COLUMN finalization_attempts integer NOT NULL DEFAULT 0,
    ADD COLUMN finalization_lease_until timestamptz NULL,
    ADD COLUMN finalization_next_attempt_at timestamptz NULL,
    ADD COLUMN finalization_error_code text NULL,
    ADD COLUMN document_id uuid NULL,
    ADD COLUMN document_version_id uuid NULL,
    ADD COLUMN destination_folder_id uuid NULL,
    ADD COLUMN completed_at timestamptz NULL,
    ADD COLUMN staging_cleaned_at timestamptz NULL;

CREATE UNIQUE INDEX ux_form_submissions_document
    ON form_submissions(tenant_id, document_id)
    WHERE document_id IS NOT NULL;

CREATE INDEX ix_form_submissions_finalization_queue
    ON form_submissions(finalization_next_attempt_at, finalization_lease_until, submitted_at)
    WHERE status IN ('Submitted', 'Processing');

ALTER TABLE form_submissions
    ADD CONSTRAINT fk_form_submissions_document
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id);
