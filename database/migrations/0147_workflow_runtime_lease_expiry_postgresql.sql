ALTER TABLE workflow_start_requests ADD COLUMN lease_expires_at timestamptz NULL;
ALTER TABLE workflow_scheduled_actions ADD COLUMN lease_expires_at timestamptz NULL;
ALTER TABLE workflow_task_sla_actions ADD COLUMN lease_expires_at timestamptz NULL;
ALTER TABLE workflow_notification_outbox ADD COLUMN lease_expires_at timestamptz NULL;

UPDATE workflow_start_requests
SET status='Failed',available_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
    last_error='A legacy runtime lease was requeued because its exact expiry was not persisted.'
WHERE status='Processing';
UPDATE workflow_scheduled_actions
SET status='Failed',available_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
    last_error='A legacy runtime lease was requeued because its exact expiry was not persisted.'
WHERE status='Processing';
UPDATE workflow_task_sla_actions
SET status='Failed',available_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
    last_error='A legacy runtime lease was requeued because its exact expiry was not persisted.'
WHERE status='Processing';
UPDATE workflow_notification_outbox
SET status='Failed',available_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
    last_error='A legacy runtime lease was requeued because its exact expiry was not persisted.'
WHERE status='Processing';

UPDATE workflow_start_requests SET locked_by=NULL,locked_at=NULL,lease_expires_at=NULL WHERE status<>'Processing';
UPDATE workflow_scheduled_actions SET locked_by=NULL,locked_at=NULL,lease_expires_at=NULL WHERE status<>'Processing';
UPDATE workflow_task_sla_actions SET locked_by=NULL,locked_at=NULL,lease_expires_at=NULL WHERE status<>'Processing';
UPDATE workflow_notification_outbox SET locked_by=NULL,locked_at=NULL,lease_expires_at=NULL WHERE status<>'Processing';

ALTER TABLE workflow_start_requests ADD CONSTRAINT ck_workflow_start_requests_lease_state CHECK (
    (status='Processing' AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
    OR (status<>'Processing' AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));
ALTER TABLE workflow_scheduled_actions ADD CONSTRAINT ck_workflow_scheduled_actions_lease_state CHECK (
    (status='Processing' AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
    OR (status<>'Processing' AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));
ALTER TABLE workflow_task_sla_actions ADD CONSTRAINT ck_workflow_task_sla_actions_lease_state CHECK (
    (status='Processing' AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
    OR (status<>'Processing' AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));
ALTER TABLE workflow_notification_outbox ADD CONSTRAINT ck_workflow_notification_outbox_lease_state CHECK (
    (status='Processing' AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
    OR (status<>'Processing' AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_workflow_start_requests_lease_expiry ON workflow_start_requests(lease_expires_at) WHERE status='Processing';
CREATE INDEX ix_workflow_scheduled_actions_lease_expiry ON workflow_scheduled_actions(lease_expires_at) WHERE status='Processing';
CREATE INDEX ix_workflow_task_sla_actions_lease_expiry ON workflow_task_sla_actions(lease_expires_at) WHERE status='Processing';
CREATE INDEX ix_workflow_notification_outbox_lease_expiry ON workflow_notification_outbox(lease_expires_at) WHERE status='Processing';
