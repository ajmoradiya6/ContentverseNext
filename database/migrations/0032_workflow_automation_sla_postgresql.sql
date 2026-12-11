ALTER TABLE documents
    ADD COLUMN owner_user_id text NULL;

CREATE INDEX ix_documents_owner
    ON documents(tenant_id, owner_user_id, updated_at DESC)
    WHERE owner_user_id IS NOT NULL;

CREATE TABLE workflow_document_action_history (
    action_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    action_type text NOT NULL CHECK (action_type IN ('SetMetadata', 'ChangeDocumentStatus', 'MoveDocument', 'AssignOwner')),
    previous_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    new_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    actor_user_id text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_task_sla_actions (
    sla_action_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    task_group_id uuid NOT NULL REFERENCES workflow_task_groups(task_group_id) ON DELETE CASCADE,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    action_type text NOT NULL CHECK (action_type IN ('Reminder', 'Escalation')),
    template_key text NOT NULL,
    recipient text NOT NULL DEFAULT 'initiator',
    escalation_role text NULL,
    due_at timestamptz NOT NULL,
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending', 'Processing', 'Completed', 'Failed', 'Cancelled')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    last_error text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (task_group_id, action_type),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_task_sla_due
    ON workflow_task_sla_actions(status, due_at, available_at)
    WHERE status IN ('Pending', 'Failed');

ALTER TABLE workflow_notification_outbox
    DROP CONSTRAINT workflow_notification_outbox_workflow_instance_id_node_id_key,
    ADD CONSTRAINT workflow_notification_outbox_instance_node_template_key
        UNIQUE (workflow_instance_id, node_id, template_key);

INSERT INTO workflow_notification_templates (
    tenant_id, template_key, name, subject_template, body_template, updated_by)
SELECT tenant_id, 'workflow-task-reminder', 'Workflow task reminder',
       'Task reminder: {nodeName}',
       E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThis task is approaching its due time.',
       'system:migration'
FROM tenants
ON CONFLICT DO NOTHING;

CREATE OR REPLACE FUNCTION create_default_workflow_notification_template()
RETURNS trigger AS $$
BEGIN
    INSERT INTO workflow_notification_templates (
        tenant_id, template_key, name, subject_template, body_template, updated_by)
    VALUES
        (NEW.tenant_id, 'workflow-notification', 'Workflow notification',
         'Workflow update: {workflowName}', E'Document: {documentName}\nWorkflow: {workflowName}\nStep: {nodeName}', 'system:tenant-created'),
        (NEW.tenant_id, 'workflow-task-reminder', 'Workflow task reminder',
         'Task reminder: {nodeName}', E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThis task is approaching its due time.', 'system:tenant-created'),
        (NEW.tenant_id, 'workflow-task-escalation', 'Workflow task escalation',
         'Overdue workflow task: {nodeName}', E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThis task has exceeded its configured SLA.', 'system:tenant-created')
    ON CONFLICT DO NOTHING;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

INSERT INTO workflow_notification_templates (
    tenant_id, template_key, name, subject_template, body_template, updated_by)
SELECT tenant_id, 'workflow-task-escalation', 'Workflow task escalation',
       'Overdue workflow task: {nodeName}',
       E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThis task has exceeded its configured SLA.',
       'system:migration'
FROM tenants
ON CONFLICT DO NOTHING;
