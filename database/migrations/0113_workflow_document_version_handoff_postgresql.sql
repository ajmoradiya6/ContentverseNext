ALTER TABLE workflow_work_items
    ADD COLUMN input_document_version_id uuid NULL,
    ADD COLUMN completed_document_version_id uuid NULL;

UPDATE workflow_work_items wi
SET input_document_version_id = d.current_version_id,
    completed_document_version_id = CASE
        WHEN wi.status = 'Completed' THEN d.current_version_id
        ELSE NULL
    END
FROM documents d
WHERE d.tenant_id = wi.tenant_id
  AND d.document_id = wi.document_id;

ALTER TABLE workflow_work_items
    ADD CONSTRAINT fk_workflow_work_items_input_document_version
        FOREIGN KEY (tenant_id, input_document_version_id)
        REFERENCES document_versions(tenant_id, version_id),
    ADD CONSTRAINT fk_workflow_work_items_completed_document_version
        FOREIGN KEY (tenant_id, completed_document_version_id)
        REFERENCES document_versions(tenant_id, version_id);

CREATE INDEX ix_workflow_work_items_version_handoff
    ON workflow_work_items (tenant_id, workflow_instance_id, input_document_version_id, completed_document_version_id);
