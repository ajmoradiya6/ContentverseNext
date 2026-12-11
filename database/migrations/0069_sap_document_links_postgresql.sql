CREATE TABLE sap_document_links (
    link_request_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    connection_id uuid NOT NULL REFERENCES integration_connections(connection_id) ON DELETE RESTRICT,
    document_id uuid NOT NULL,
    source_version_id uuid NOT NULL,
    source_artifact_id uuid NOT NULL,
    logical_object_type text NOT NULL CHECK (logical_object_type IN
        ('SupplierInvoice','PurchaseOrder','BusinessPartner','MaterialDocument')),
    sap_object_type text NOT NULL CHECK (length(sap_object_type) BETWEEN 1 AND 40),
    object_key text NOT NULL CHECK (length(object_key) BETWEEN 1 AND 100),
    object_label text NULL CHECK (object_label IS NULL OR length(object_label) <= 255),
    workflow_instance_id uuid NULL,
    status_snapshot text NOT NULL CHECK (length(status_snapshot) BETWEEN 1 AND 120),
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Publishing','Published','Failed','NeedsAttention')),
    attachment_id text NULL CHECK (attachment_id IS NULL OR length(attachment_id) <= 500),
    external_uri text NULL CHECK (external_uri IS NULL OR length(external_uri) <= 2000),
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
    UNIQUE (tenant_id, connection_id, document_id, source_version_id, sap_object_type, object_key)
);

CREATE INDEX ix_sap_document_links_document ON sap_document_links(tenant_id, document_id, created_at DESC);
CREATE INDEX ix_sap_document_links_due ON sap_document_links(next_attempt_at, lease_expires_at)
    WHERE status IN ('Pending','Failed');

COMMENT ON TABLE sap_document_links IS
    'Tenant-scoped durable publication of governed document versions to mapped SAP business objects.';
