ALTER TABLE workflow_work_items
    ADD COLUMN allowed_actions text[] NOT NULL DEFAULT ARRAY[]::text[],
    ADD COLUMN action_labels jsonb NOT NULL DEFAULT '{}'::jsonb,
    ADD COLUMN comment_visibility text NOT NULL DEFAULT 'ParticipantsAndAdministrators'
        CHECK (comment_visibility IN ('Participants', 'ParticipantsAndAdministrators',
                                      'AllDocumentUsers', 'AdministratorsOnly')),
    ADD COLUMN previous_participant_notifications text NOT NULL DEFAULT 'OnResubmission'
        CHECK (previous_participant_notifications IN ('Never', 'OnResubmission', 'OnEveryDecision'));

UPDATE workflow_work_items
SET allowed_actions = CASE node_type
    WHEN 'Approval' THEN CASE WHEN request_changes_enabled
        THEN ARRAY['Approved', 'Rejected', 'ChangesRequested', 'Comment']::text[]
        ELSE ARRAY['Approved', 'Rejected', 'Comment']::text[] END
    ELSE ARRAY['Completed', 'Comment']::text[]
END;

CREATE TABLE workflow_comment_activity (
    comment_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    work_item_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    iteration_number integer NOT NULL CHECK (iteration_number > 0),
    comment_text text NOT NULL CHECK (length(btrim(comment_text)) BETWEEN 1 AND 4000),
    visibility text NOT NULL CHECK (visibility IN ('Participants', 'ParticipantsAndAdministrators',
                                                   'AllDocumentUsers', 'AdministratorsOnly')),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (work_item_id)
        REFERENCES workflow_work_items(work_item_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_comment_activity_instance
    ON workflow_comment_activity
       (tenant_id, workflow_instance_id, iteration_number, created_at DESC);

ALTER TABLE workflow_runtime_operation_history
    DROP CONSTRAINT workflow_runtime_operation_history_operation_type_check,
    ADD CONSTRAINT workflow_runtime_operation_history_operation_type_check
        CHECK (operation_type IN ('Cancelled', 'Retried', 'Reassigned',
                                  'SlaNotified', 'SlaReassigned', 'SlaEscalated',
                                  'SlaAutoApproved', 'SlaAutoRejected', 'SlaTerminated',
                                  'CommentAdded', 'Terminated'));

INSERT INTO workflow_notification_templates (
    tenant_id, template_key, name, subject_template, body_template, updated_by)
SELECT tenant_id, 'workflow-previous-participant-update', 'Previous participant update',
       'Workflow progressed: {documentName}',
       E'Document: {documentName}\nWorkflow: {workflowName}\nStep: {nodeName}\nA later workflow decision has been recorded.',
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
         'Overdue workflow task: {nodeName}', E'Document: {documentName}\nWorkflow: {workflowName}\nTask: {nodeName}\nThe configured overdue action has been executed.', 'system:tenant-created'),
        (NEW.tenant_id, 'workflow-previous-participant-update', 'Previous participant update',
         'Workflow progressed: {documentName}', E'Document: {documentName}\nWorkflow: {workflowName}\nStep: {nodeName}\nA later workflow decision has been recorded.', 'system:tenant-created')
    ON CONFLICT DO NOTHING;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
