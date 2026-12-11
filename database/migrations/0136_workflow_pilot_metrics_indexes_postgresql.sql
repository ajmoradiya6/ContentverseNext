CREATE INDEX IF NOT EXISTS ix_workflow_instances_tenant_started
    ON workflow_instances(tenant_id, started_at, workflow_instance_id);

CREATE INDEX IF NOT EXISTS ix_workflow_search_projection_metrics
    ON workflow_search_projection_events(tenant_id, document_id, state, created_at);

COMMENT ON INDEX ix_workflow_instances_tenant_started IS
    'Supports bounded tenant Workflow pilot cohorts without scanning all runtime history.';

COMMENT ON INDEX ix_workflow_search_projection_metrics IS
    'Supports tenant/document projection freshness and dead-letter pilot measurements.';
