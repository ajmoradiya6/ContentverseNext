CREATE TABLE IF NOT EXISTS workflow_supporting_file_links (
    supporting_file_link_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    content_item_id uuid NOT NULL,
    item_version_id uuid NOT NULL,
    source_kind text NOT NULL CHECK (source_kind IN (
        'GeneratedDocument', 'Evidence', 'ExistingContent')),
    destination text NOT NULL CHECK (length(btrim(destination)) BETWEEN 1 AND 120),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_id, content_item_id)
        REFERENCES document_content_items(tenant_id, document_id, content_item_id),
    FOREIGN KEY (tenant_id, content_item_id, item_version_id)
        REFERENCES document_content_item_versions(tenant_id, content_item_id, item_version_id)
);

CREATE INDEX IF NOT EXISTS ix_workflow_supporting_file_links_document
    ON workflow_supporting_file_links(tenant_id, document_id, destination, created_at);

ALTER TABLE workflow_document_action_history
    DROP CONSTRAINT IF EXISTS workflow_document_action_history_action_type_check;
ALTER TABLE workflow_document_action_history
    ADD CONSTRAINT workflow_document_action_history_action_type_check
    CHECK (action_type IN ('SetMetadata', 'ChangeDocumentStatus', 'MoveDocument',
        'AssignOwner', 'ResolveParticipant', 'UpdateParticipant',
        'EvidenceRequirement', 'AddSupportingFile'));

COMMENT ON TABLE workflow_supporting_file_links IS
    'Semantic Workflow links to immutable content-item versions already stored on the same Document; no file bytes are duplicated.';
