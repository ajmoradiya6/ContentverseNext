ALTER TABLE workflow_task_sla_actions
    DROP CONSTRAINT workflow_task_sla_actions_action_type_check,
    ADD CONSTRAINT workflow_task_sla_actions_action_type_check
        CHECK (action_type IN ('Reminder', 'Notify', 'Reassign', 'Escalation',
                               'AutoApprove', 'AutoReject', 'Terminate')),
    ADD COLUMN decision_reason text NULL,
    ADD COLUMN configured_by text NOT NULL DEFAULT 'system:legacy-workflow',
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0);

ALTER TABLE workflow_task_sla_actions
    DROP CONSTRAINT workflow_task_sla_actions_task_group_id_action_type_key,
    ADD CONSTRAINT workflow_task_sla_actions_group_action_iteration_key
        UNIQUE (task_group_id, action_type, iteration_number);

ALTER TABLE workflow_runtime_operation_history
    DROP CONSTRAINT workflow_runtime_operation_history_operation_type_check,
    ADD CONSTRAINT workflow_runtime_operation_history_operation_type_check
        CHECK (operation_type IN ('Cancelled', 'Retried', 'Reassigned',
                                  'SlaNotified', 'SlaReassigned', 'SlaEscalated',
                                  'SlaAutoApproved', 'SlaAutoRejected', 'SlaTerminated'));

CREATE TABLE workflow_sla_action_history (
    history_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    task_group_id uuid NOT NULL,
    sla_action_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    action_type text NOT NULL CHECK (action_type IN (
        'Reminder', 'Notify', 'Reassign', 'Escalation',
        'AutoApprove', 'AutoReject', 'Terminate')),
    iteration_number integer NOT NULL CHECK (iteration_number > 0),
    outcome text NULL,
    reason text NULL,
    previous_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    new_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    configured_by text NOT NULL,
    executed_by text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (sla_action_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (task_group_id)
        REFERENCES workflow_task_groups(task_group_id) ON DELETE CASCADE,
    FOREIGN KEY (sla_action_id)
        REFERENCES workflow_task_sla_actions(sla_action_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_sla_action_history_instance
    ON workflow_sla_action_history
       (tenant_id, workflow_instance_id, iteration_number, occurred_at DESC);

INSERT INTO workflow_notification_templates (
    tenant_id, template_key, name, subject_template, body_template, updated_by)
SELECT tenant_id, 'workflow-task-overdue', 'Workflow task overdue',
       'Overdue workflow task: {nodeName}',
       E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThe configured overdue action has been executed.',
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
         'Overdue workflow task: {nodeName}', E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThis task has exceeded its configured SLA.', 'system:tenant-created'),
        (NEW.tenant_id, 'workflow-changes-resubmitted', 'Workflow changes resubmitted',
         'Changes resubmitted: {documentName}', E'Document: {documentName}\nWorkflow: {workflowName}\nThe requested changes were resubmitted for review.', 'system:tenant-created'),
        (NEW.tenant_id, 'workflow-task-overdue', 'Workflow task overdue',
         'Overdue workflow task: {nodeName}', E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThe configured overdue action has been executed.', 'system:tenant-created')
    ON CONFLICT DO NOTHING;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
