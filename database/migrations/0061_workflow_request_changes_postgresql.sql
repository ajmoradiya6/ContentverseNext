ALTER TABLE workflow_instances
    ADD COLUMN current_iteration integer NOT NULL DEFAULT 1 CHECK (current_iteration > 0);

ALTER TABLE workflow_task_groups
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0),
    DROP CONSTRAINT workflow_task_groups_workflow_instance_id_node_id_key,
    DROP CONSTRAINT workflow_task_groups_status_check,
    ADD CONSTRAINT workflow_task_groups_status_check
        CHECK (status IN ('Active', 'Completed', 'Rejected', 'ChangesRequested', 'Cancelled')),
    ADD CONSTRAINT workflow_task_groups_instance_node_iteration_key
        UNIQUE (workflow_instance_id, node_id, iteration_number);

ALTER TABLE workflow_work_items
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0),
    ADD COLUMN work_item_purpose text NOT NULL DEFAULT 'Normal'
        CHECK (work_item_purpose IN ('Normal', 'Resubmission')),
    ADD COLUMN resume_node_id uuid NULL,
    ADD COLUMN request_changes_enabled boolean NOT NULL DEFAULT false,
    ADD COLUMN request_changes_target text NULL
        CHECK (request_changes_target IS NULL OR request_changes_target IN ('Originator', 'Node')),
    ADD COLUMN request_changes_target_node_id uuid NULL;

ALTER TABLE workflow_transition_history
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0);

ALTER TABLE workflow_notification_outbox
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0),
    DROP CONSTRAINT workflow_notification_outbox_instance_node_template_key,
    ADD CONSTRAINT workflow_notification_outbox_instance_node_template_iteration_key
        UNIQUE (workflow_instance_id, node_id, template_key, iteration_number);

ALTER TABLE workflow_scheduled_actions
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0),
    DROP CONSTRAINT workflow_scheduled_actions_workflow_instance_id_node_id_key,
    ADD CONSTRAINT workflow_scheduled_actions_instance_node_iteration_key
        UNIQUE (workflow_instance_id, node_id, iteration_number);

ALTER TABLE workflow_document_action_history
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0),
    DROP CONSTRAINT workflow_document_action_histo_workflow_instance_id_node_id_key,
    ADD CONSTRAINT workflow_document_action_history_instance_node_iteration_key
        UNIQUE (workflow_instance_id, node_id, iteration_number);

ALTER TABLE workflow_parallel_joins
    ADD COLUMN iteration_number integer NOT NULL DEFAULT 1 CHECK (iteration_number > 0),
    DROP CONSTRAINT workflow_parallel_joins_workflow_instance_id_node_id_key,
    ADD CONSTRAINT workflow_parallel_joins_instance_node_iteration_key
        UNIQUE (workflow_instance_id, node_id, iteration_number);

INSERT INTO workflow_notification_templates (
    tenant_id, template_key, name, subject_template, body_template, updated_by)
SELECT tenant_id, 'workflow-changes-resubmitted', 'Workflow changes resubmitted',
       'Changes resubmitted: {documentName}',
       E'Document: {documentName}\nWorkflow: {workflowName}\nThe requested changes were resubmitted for review.',
       'system:migration'
FROM tenants
ON CONFLICT DO NOTHING;

CREATE INDEX ix_workflow_work_items_iteration
    ON workflow_work_items(tenant_id, workflow_instance_id, iteration_number, created_at);

CREATE INDEX ix_workflow_transitions_iteration
    ON workflow_transition_history(tenant_id, workflow_instance_id, iteration_number, sequence_number);
