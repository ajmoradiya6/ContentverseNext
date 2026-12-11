-- Mutable per-instance state cannot live in immutable Workflow definition JSON.
CREATE TABLE workflow_requirement_progress (
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    requirement_id uuid NOT NULL,
    status text NOT NULL CHECK (status IN ('Missing', 'AwaitingReview', 'Accepted', 'Completed', 'ChangesRequested')),
    source_fingerprint text NULL,
    response_text text NULL CHECK (length(response_text) <= 4000),
    content_item_id uuid NULL,
    reason text NULL CHECK (length(reason) <= 2000),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, workflow_instance_id, requirement_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);
CREATE TABLE workflow_requirement_history (
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    requirement_id uuid NOT NULL,
    row_version bigint NOT NULL,
    status text NOT NULL,
    action text NOT NULL,
    actor_user_id text NOT NULL,
    source_fingerprint text NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, workflow_instance_id, requirement_id, row_version),
    FOREIGN KEY (tenant_id, workflow_instance_id, requirement_id)
        REFERENCES workflow_requirement_progress(tenant_id, workflow_instance_id, requirement_id) ON DELETE CASCADE
);
CREATE OR REPLACE FUNCTION reject_workflow_requirement_history_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' AND NOT EXISTS (
        SELECT 1 FROM workflow_instances WHERE tenant_id = OLD.tenant_id
          AND workflow_instance_id = OLD.workflow_instance_id) THEN RETURN OLD; END IF;
    RAISE EXCEPTION 'Workflow requirement history is append-only';
END;
$$;
CREATE TRIGGER workflow_requirement_history_immutable
    BEFORE UPDATE OR DELETE ON workflow_requirement_history
    FOR EACH ROW EXECUTE FUNCTION reject_workflow_requirement_history_mutation();
