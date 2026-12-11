CREATE TABLE salesforce_document_links (
    link_request_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    connection_id uuid NOT NULL REFERENCES integration_connections(connection_id) ON DELETE RESTRICT,
    document_id uuid NOT NULL,
    source_version_id uuid NOT NULL,
    source_artifact_id uuid NOT NULL,
    record_type text NOT NULL CHECK (record_type IN ('Account','Contact','Opportunity','Case')),
    record_id text NOT NULL CHECK (record_id ~ '^[A-Za-z0-9]{15}([A-Za-z0-9]{3})?$'),
    record_name text NULL CHECK (record_name IS NULL OR length(record_name) <= 255),
    workflow_instance_id uuid NULL,
    status_snapshot text NOT NULL CHECK (length(status_snapshot) BETWEEN 1 AND 120),
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Publishing','Published','Failed','NeedsAttention')),
    content_version_id text NULL CHECK (content_version_id IS NULL OR content_version_id ~ '^[A-Za-z0-9]{15}([A-Za-z0-9]{3})?$'),
    content_document_id text NULL CHECK (content_document_id IS NULL OR content_document_id ~ '^[A-Za-z0-9]{15}([A-Za-z0-9]{3})?$'),
    attempt integer NOT NULL DEFAULT 0 CHECK (attempt BETWEEN 0 AND 100),
    maximum_attempts integer NOT NULL DEFAULT 5 CHECK (maximum_attempts BETWEEN 1 AND 100),
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    lease_owner text NULL CHECK (lease_owner IS NULL OR length(lease_owner) <= 200),
    lease_expires_at timestamptz NULL,
    error_code text NULL CHECK (error_code IS NULL OR length(error_code) <= 120),
    error_message text NULL CHECK (error_message IS NULL OR length(error_message) <= 4000),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id) REFERENCES workflow_instances(tenant_id, workflow_instance_id),
    UNIQUE (tenant_id, connection_id, document_id, source_version_id, record_id)
);

CREATE INDEX ix_salesforce_document_links_document
    ON salesforce_document_links(tenant_id, document_id, created_at DESC);
CREATE INDEX ix_salesforce_document_links_due
    ON salesforce_document_links(next_attempt_at, lease_expires_at)
    WHERE status IN ('Pending','Failed');

COMMENT ON TABLE salesforce_document_links IS
    'Tenant-scoped durable publication of governed document versions to Salesforce business records.';
