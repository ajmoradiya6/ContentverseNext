CREATE TABLE workflow_notification_templates (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    template_key text NOT NULL,
    name text NOT NULL,
    subject_template text NOT NULL,
    body_template text NOT NULL,
    body_format text NOT NULL DEFAULT 'PlainText' CHECK (body_format IN ('PlainText', 'Html')),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, template_key),
    CHECK (template_key ~ '^[a-z0-9][a-z0-9._-]{0,79}$')
);

INSERT INTO workflow_notification_templates (
    tenant_id, template_key, name, subject_template, body_template, updated_by)
SELECT tenant_id, 'workflow-notification', 'Workflow notification',
       'Workflow update: {workflowName}',
       E'Document: {documentName}\nWorkflow: {workflowName}\nStep: {nodeName}',
       'system:migration'
FROM tenants;

CREATE OR REPLACE FUNCTION create_default_workflow_notification_template()
RETURNS trigger AS $$
BEGIN
    INSERT INTO workflow_notification_templates (
        tenant_id, template_key, name, subject_template, body_template, updated_by)
    VALUES (NEW.tenant_id, 'workflow-notification', 'Workflow notification',
            'Workflow update: {workflowName}',
            E'Document: {documentName}\nWorkflow: {workflowName}\nStep: {nodeName}',
            'system:tenant-created')
    ON CONFLICT DO NOTHING;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER tenant_default_workflow_notification_template
AFTER INSERT ON tenants
FOR EACH ROW EXECUTE FUNCTION create_default_workflow_notification_template();
