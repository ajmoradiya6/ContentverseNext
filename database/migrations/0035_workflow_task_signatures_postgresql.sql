ALTER TABLE workflow_work_items
    ADD COLUMN signature_requirement text NOT NULL DEFAULT 'None'
        CHECK (signature_requirement IN ('None', 'Required')),
    ADD COLUMN required_signature_fields text[] NOT NULL DEFAULT ARRAY[]::text[];

CREATE TABLE workflow_task_signature_evidence (
    signature_evidence_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    work_item_id uuid NOT NULL REFERENCES workflow_work_items(work_item_id) ON DELETE CASCADE,
    workflow_instance_id uuid NOT NULL,
    document_id uuid NOT NULL,
    document_version_id uuid NOT NULL,
    artifact_id uuid NOT NULL,
    artifact_sha256 text NOT NULL CHECK (artifact_sha256 ~ '^[0-9a-f]{64}$'),
    signed_by text NOT NULL,
    intent text NOT NULL CHECK (char_length(intent) BETWEEN 1 AND 240),
    field_names text[] NOT NULL DEFAULT ARRAY[]::text[],
    signed_at timestamptz NOT NULL DEFAULT now(),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, work_item_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_version_id)
        REFERENCES document_versions(tenant_id, version_id),
    FOREIGN KEY (artifact_id) REFERENCES document_artifacts(artifact_id)
);

CREATE INDEX ix_workflow_task_signature_evidence_document
    ON workflow_task_signature_evidence(tenant_id, document_id, signed_at DESC);
