CREATE TABLE document_access_grants (
    grant_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    document_id uuid NOT NULL,
    subject_type text NOT NULL CHECK (subject_type IN ('User', 'Role', 'AccessProfile')),
    subject_key text NOT NULL CHECK (length(btrim(subject_key)) > 0),
    effect text NOT NULL CHECK (effect IN ('Allow', 'Deny')),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    UNIQUE (tenant_id, document_id, subject_type, subject_key)
);

CREATE INDEX ix_document_access_grants_evaluation
    ON document_access_grants(tenant_id, document_id, subject_type, subject_key, effect);

COMMENT ON TABLE document_access_grants IS
    'Optional document-level read scope. Documents without grants inherit room access; explicit grants restrict visibility.';
