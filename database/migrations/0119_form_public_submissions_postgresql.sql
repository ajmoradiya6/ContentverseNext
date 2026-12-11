CREATE TABLE form_submissions (
    submission_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    publication_id uuid NOT NULL,
    form_version_id uuid NOT NULL,
    mutation_key_hash text NOT NULL CHECK (length(mutation_key_hash) = 64),
    verified_email text NULL,
    status text NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Submitted','Processing','Completed','NeedsAttention','Expired')),
    answers_json jsonb NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(answers_json) = 'object'),
    submit_idempotency_key text NULL,
    submitted_at timestamptz NULL,
    expires_at timestamptz NOT NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, submission_id),
    UNIQUE (publication_id, submit_idempotency_key),
    FOREIGN KEY (tenant_id, publication_id) REFERENCES form_publications(tenant_id, publication_id),
    FOREIGN KEY (tenant_id, form_version_id) REFERENCES form_versions(tenant_id, form_version_id)
);
CREATE INDEX ix_form_submissions_publication_status ON form_submissions(publication_id, status, created_at DESC);

CREATE TABLE form_submission_uploads (
    upload_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    submission_id uuid NOT NULL,
    field_key text NOT NULL,
    file_name text NOT NULL,
    media_type text NOT NULL,
    declared_size_bytes bigint NOT NULL CHECK (declared_size_bytes > 0),
    received_size_bytes bigint NOT NULL DEFAULT 0 CHECK (received_size_bytes >= 0),
    plaintext_sha256 text NULL,
    object_id uuid NULL,
    storage_id text NULL,
    object_key text NULL,
    encryption_key_id text NULL,
    status text NOT NULL DEFAULT 'Uploading'
        CHECK (status IN ('Uploading','Ready','Rejected','Quarantined','Expired')),
    expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, upload_id),
    FOREIGN KEY (tenant_id, submission_id) REFERENCES form_submissions(tenant_id, submission_id) ON DELETE CASCADE
);
CREATE INDEX ix_form_submission_uploads_submission ON form_submission_uploads(submission_id, created_at);
