ALTER TABLE workflow_notification_outbox
    DROP CONSTRAINT workflow_notification_outbox_status_check;

ALTER TABLE workflow_notification_outbox
    ADD CONSTRAINT workflow_notification_outbox_status_check
    CHECK (status IN ('Pending', 'Processing', 'Queued', 'Sent', 'Failed', 'DeadLettered'));

CREATE INDEX ix_workflow_notification_outbox_delivery_state
    ON workflow_notification_outbox(tenant_id, status, created_at)
    WHERE status IN ('Queued', 'Failed', 'DeadLettered');
