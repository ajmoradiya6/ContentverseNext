CREATE TABLE document_email_attachments (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    content_item_id uuid NOT NULL,
    source_artifact_id uuid NOT NULL,
    attachment_index integer NOT NULL CHECK(attachment_index >= 0),
    PRIMARY KEY(tenant_id, content_item_id),
    UNIQUE(tenant_id, source_artifact_id, attachment_index),
    FOREIGN KEY(tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY(tenant_id, document_id, content_item_id) REFERENCES document_content_items(tenant_id, document_id, content_item_id) ON DELETE CASCADE,
    FOREIGN KEY(tenant_id, source_artifact_id) REFERENCES document_artifacts(tenant_id, artifact_id)
);
