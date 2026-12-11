ALTER TABLE workflow_notification_outbox
    DROP CONSTRAINT workflow_notification_outbox_status_check;

ALTER TABLE workflow_notification_outbox
    ADD CONSTRAINT workflow_notification_outbox_status_check
    CHECK (status IN ('Pending', 'Processing', 'Queued', 'Failed'));

ALTER TABLE workflow_notification_outbox
    ADD COLUMN email_notification_id uuid NULL REFERENCES email_notification_jobs(notification_id);

CREATE INDEX ix_workflow_notification_outbox_email
    ON workflow_notification_outbox(email_notification_id)
    WHERE email_notification_id IS NOT NULL;

CREATE TABLE workflow_runtime_operation_history (
    operation_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    work_item_id uuid NULL,
    operation_type text NOT NULL CHECK (operation_type IN ('Cancelled', 'Retried', 'Reassigned')),
    previous_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    new_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    reason text NULL,
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (work_item_id) REFERENCES workflow_work_items(work_item_id) ON DELETE SET NULL
);

CREATE INDEX ix_workflow_runtime_operation_history_instance
    ON workflow_runtime_operation_history(tenant_id, workflow_instance_id, changed_at DESC);
