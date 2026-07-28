ALTER TABLE document_artifacts
    ADD CONSTRAINT uq_document_artifacts_tenant_artifact UNIQUE (tenant_id, artifact_id);

CREATE TABLE viewer_routing_decisions (
    decision_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    document_id uuid NOT NULL,
    version_id uuid NOT NULL,
    artifact_id uuid NOT NULL,
    operation text NOT NULL CHECK (operation IN (
        'View', 'Annotate', 'Redact', 'UnlockRedaction', 'Split', 'Merge',
        'Print', 'Export', 'Compare', 'Sign')),
    media_type text NOT NULL,
    file_extension text NOT NULL,
    selected_provider text NULL CHECK (selected_provider IN ('Leadtools', 'Syncfusion')),
    required_feature text NOT NULL,
    allowed boolean NOT NULL,
    reason_code text NOT NULL,
    failure_reason text NULL,
    requested_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id),
    FOREIGN KEY (tenant_id, version_id) REFERENCES document_versions(tenant_id, version_id),
    FOREIGN KEY (tenant_id, artifact_id) REFERENCES document_artifacts(tenant_id, artifact_id)
);

CREATE INDEX ix_viewer_routing_decisions_tenant_created
    ON viewer_routing_decisions(tenant_id, created_at DESC);
CREATE INDEX ix_viewer_routing_decisions_document
    ON viewer_routing_decisions(tenant_id, document_id, created_at DESC);

ALTER TABLE document_processing_jobs
    ADD COLUMN provider text NULL CHECK (provider IN ('Platform', 'Leadtools', 'Syncfusion')),
    ADD COLUMN lease_expires_at timestamptz NULL,
    ADD COLUMN updated_at timestamptz NOT NULL DEFAULT now();

CREATE INDEX ix_document_processing_jobs_lease
    ON document_processing_jobs(status, lease_expires_at)
    WHERE status = 'Processing';

INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type,
    allow_deployment_override, allow_tenant_override, allow_room_override,
    allow_user_override, allow_user_room_override, is_secret,
    default_value_json, validation_json
) VALUES
    ('viewer.providers.leadtools-enabled', 'Viewer', 'Broad-format provider enabled',
     'Enables the broad-format and security-sensitive viewer provider.', 'Boolean',
     true, true, true, false, false, false, 'true'::jsonb, '{}'::jsonb),
    ('viewer.providers.syncfusion-enabled', 'Viewer', 'Lightweight provider enabled',
     'Enables the lightweight browser-first viewer provider.', 'Boolean',
     true, true, true, false, false, false, 'true'::jsonb, '{}'::jsonb),
    ('viewer.capability-fallback-enabled', 'Viewer', 'Capability fallback enabled',
     'Allows routing to the broad-format provider when the preferred provider cannot safely perform an operation.', 'Boolean',
     true, true, true, false, false, false, 'true'::jsonb, '{}'::jsonb)
ON CONFLICT (setting_key) DO NOTHING;
