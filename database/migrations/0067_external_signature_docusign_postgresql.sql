CREATE TABLE external_signature_envelopes (
    envelope_request_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    connection_id uuid NOT NULL REFERENCES integration_connections(connection_id) ON DELETE RESTRICT,
    provider_code text NOT NULL CHECK (provider_code IN ('docusign')),
    document_id uuid NOT NULL,
    source_version_id uuid NOT NULL,
    source_artifact_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    work_item_id uuid NULL,
    subject text NOT NULL CHECK (length(btrim(subject)) BETWEEN 1 AND 200),
    message text NULL CHECK (message IS NULL OR length(message) <= 10000),
    recipients_json jsonb NOT NULL CHECK (jsonb_typeof(recipients_json) = 'array'),
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN
        ('Pending','Sending','Sent','Delivered','Completed','Declined','Voided','Failed','NeedsAttention')),
    external_envelope_id text NULL CHECK (external_envelope_id IS NULL OR length(external_envelope_id) <= 200),
    signed_version_id uuid NULL,
    attempt integer NOT NULL DEFAULT 0 CHECK (attempt BETWEEN 0 AND 100),
    maximum_attempts integer NOT NULL DEFAULT 5 CHECK (maximum_attempts BETWEEN 1 AND 100),
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    lease_owner text NULL CHECK (lease_owner IS NULL OR length(lease_owner) <= 200),
    lease_expires_at timestamptz NULL,
    error_code text NULL CHECK (error_code IS NULL OR length(error_code) <= 120),
    error_message text NULL CHECK (error_message IS NULL OR length(error_message) <= 4000),
    status_detail text NULL CHECK (status_detail IS NULL OR length(status_detail) <= 4000),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id) REFERENCES workflow_instances(tenant_id, workflow_instance_id),
    FOREIGN KEY (work_item_id) REFERENCES workflow_work_items(work_item_id),
    UNIQUE (connection_id, external_envelope_id)
);

CREATE INDEX ix_external_signature_document ON external_signature_envelopes(tenant_id, document_id, created_at DESC);
CREATE INDEX ix_external_signature_due ON external_signature_envelopes(next_attempt_at, lease_expires_at)
    WHERE status IN ('Pending','Sent','Delivered','Completed','Failed');

COMMENT ON TABLE external_signature_envelopes IS
    'Durable, tenant-scoped external signature lifecycle and idempotency ledger.';
