ALTER TABLE workflow_search_projection_events
    ADD COLUMN lease_expires_at timestamptz NULL;

UPDATE workflow_search_projection_events
SET state = 'Failed',
    available_at = now(),
    locked_by = NULL,
    locked_at = NULL,
    lease_expires_at = NULL,
    last_error_code = 'ProjectionLeaseUpgradeRequeued'
WHERE state = 'Processing';

ALTER TABLE workflow_search_projection_events
    ADD CONSTRAINT ck_workflow_search_projection_events_lease_state
    CHECK ((state = 'Processing'
            AND locked_by IS NOT NULL AND locked_at IS NOT NULL AND lease_expires_at IS NOT NULL)
        OR (state <> 'Processing'
            AND locked_by IS NULL AND locked_at IS NULL AND lease_expires_at IS NULL));

CREATE INDEX ix_workflow_search_projection_events_lease_expiry
    ON workflow_search_projection_events(lease_expires_at)
    WHERE state = 'Processing';
