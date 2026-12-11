ALTER TABLE document_type_workflow_assignments
    DROP CONSTRAINT document_type_workflow_assignments_pkey;

ALTER TABLE document_type_workflow_assignments
    ADD PRIMARY KEY (document_type_id, workflow_id);

ALTER TABLE documents
    ADD COLUMN selected_workflow_id uuid NULL,
    ADD COLUMN selected_workflow_version_number integer NULL,
    ADD CONSTRAINT ck_documents_selected_workflow_pair CHECK (
        (selected_workflow_id IS NULL AND selected_workflow_version_number IS NULL)
        OR (selected_workflow_id IS NOT NULL AND selected_workflow_version_number IS NOT NULL)
    ),
    ADD CONSTRAINT fk_documents_selected_workflow_version
        FOREIGN KEY (selected_workflow_id, selected_workflow_version_number)
        REFERENCES workflow_versions(workflow_id, version_number);

UPDATE documents d
SET selected_workflow_id = a.workflow_id,
    selected_workflow_version_number = a.workflow_version_number
FROM document_type_workflow_assignments a
WHERE a.document_type_id = d.document_type_id;

CREATE INDEX ix_documents_selected_workflow
    ON documents(tenant_id, selected_workflow_id, selected_workflow_version_number)
    WHERE selected_workflow_id IS NOT NULL;

COMMENT ON COLUMN documents.selected_workflow_id IS
    'The workflow explicitly selected at document creation; null means no workflow.';
