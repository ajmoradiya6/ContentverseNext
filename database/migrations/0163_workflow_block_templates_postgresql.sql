CREATE TABLE workflow_block_templates (
    template_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    template_code text NOT NULL,
    name text NOT NULL,
    description text NULL,
    version integer NOT NULL DEFAULT 1 CHECK (version > 0),
    definition_json jsonb NOT NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, template_code, version)
);

CREATE INDEX ix_workflow_block_templates_tenant_name
    ON workflow_block_templates(tenant_id, lower(name));

CREATE OR REPLACE FUNCTION reject_workflow_block_template_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Workflow block template versions are immutable';
END;
$$;

CREATE TRIGGER trg_workflow_block_templates_immutable
BEFORE UPDATE OR DELETE ON workflow_block_templates
FOR EACH ROW EXECUTE FUNCTION reject_workflow_block_template_mutation();
