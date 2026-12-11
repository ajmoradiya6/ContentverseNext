CREATE TABLE form_submission_operations (
    operation_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    submission_id uuid NOT NULL,
    operation_type text NOT NULL CHECK (operation_type IN ('Retry','ResolveCommitted')),
    previous_status text NOT NULL,
    resulting_status text NOT NULL,
    note text NULL CHECK (note IS NULL OR length(note) <= 1000),
    performed_by text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, operation_id),
    FOREIGN KEY (tenant_id, submission_id)
        REFERENCES form_submissions(tenant_id, submission_id) ON DELETE CASCADE
);

CREATE INDEX ix_form_submission_operations_submission
    ON form_submission_operations(tenant_id, submission_id, occurred_at DESC);

CREATE INDEX ix_form_submissions_operations_list
    ON form_submissions(tenant_id, publication_id, status, updated_at DESC);
