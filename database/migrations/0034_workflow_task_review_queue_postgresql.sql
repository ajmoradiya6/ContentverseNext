ALTER TABLE workflow_work_items
    ADD COLUMN queue_state text NOT NULL DEFAULT 'New'
        CHECK (queue_state IN ('New', 'Opened', 'Review')),
    ADD COLUMN opened_at timestamptz NULL,
    ADD COLUMN review_marked_at timestamptz NULL;

UPDATE workflow_work_items
SET queue_state = CASE WHEN status = 'Open' THEN 'New' ELSE 'Opened' END,
    opened_at = CASE WHEN status <> 'Open' THEN COALESCE(completed_at, created_at) ELSE NULL END;

CREATE INDEX ix_workflow_work_items_review_queue
    ON workflow_work_items(tenant_id, queue_state, due_at, created_at DESC)
    WHERE status = 'Open';
