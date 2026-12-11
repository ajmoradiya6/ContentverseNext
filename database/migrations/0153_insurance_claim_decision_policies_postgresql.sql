CREATE TABLE insurance_claim_decision_policies (
    policy_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    policy_code text NOT NULL,
    version_number integer NOT NULL CHECK (version_number > 0),
    name text NOT NULL,
    description text NULL,
    status text NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'Active', 'Superseded', 'Archived')),
    definition_json jsonb NOT NULL CHECK (jsonb_typeof(definition_json) = 'object'),
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    activated_at timestamptz NULL,
    UNIQUE (tenant_id, policy_id),
    UNIQUE (tenant_id, policy_code, version_number)
);

CREATE UNIQUE INDEX ux_insurance_claim_decision_policy_active
    ON insurance_claim_decision_policies(tenant_id, lower(policy_code))
    WHERE status = 'Active';

CREATE UNIQUE INDEX ux_insurance_claim_decision_policy_draft
    ON insurance_claim_decision_policies(tenant_id, lower(policy_code))
    WHERE status = 'Draft';

CREATE TABLE insurance_claim_decision_policy_events (
    event_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    policy_id uuid NOT NULL,
    policy_code text NOT NULL,
    version_number integer NOT NULL,
    previous_status text NULL,
    current_status text NOT NULL,
    name text NOT NULL,
    definition_json jsonb NOT NULL,
    actor_user_id text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, policy_id)
        REFERENCES insurance_claim_decision_policies(tenant_id, policy_id)
);

CREATE INDEX ix_insurance_claim_decision_policy_events
    ON insurance_claim_decision_policy_events(tenant_id, policy_id, occurred_at DESC);

CREATE FUNCTION append_insurance_claim_decision_policy_event()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' OR OLD.status IS DISTINCT FROM NEW.status
        OR OLD.definition_json IS DISTINCT FROM NEW.definition_json
        OR OLD.name IS DISTINCT FROM NEW.name THEN
        INSERT INTO insurance_claim_decision_policy_events (
            tenant_id, policy_id, policy_code, version_number, previous_status,
            current_status, name, definition_json, actor_user_id)
        VALUES (NEW.tenant_id, NEW.policy_id, NEW.policy_code, NEW.version_number,
            CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE OLD.status END,
            NEW.status, NEW.name, NEW.definition_json, NEW.updated_by);
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_insurance_claim_decision_policy_event
AFTER INSERT OR UPDATE ON insurance_claim_decision_policies
FOR EACH ROW EXECUTE FUNCTION append_insurance_claim_decision_policy_event();

CREATE TABLE insurance_claim_decisions (
    decision_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    policy_id uuid NOT NULL,
    policy_code text NOT NULL,
    policy_version_number integer NOT NULL,
    context_sha256 text NOT NULL CHECK (context_sha256 ~ '^[0-9a-f]{64}$'),
    outcome text NOT NULL CHECK (outcome IN ('Proceed', 'ManualReview', 'Reject')),
    dimensions_json jsonb NOT NULL CHECK (jsonb_typeof(dimensions_json) = 'array'),
    claim_id text NULL,
    document_id uuid NULL,
    workflow_instance_id uuid NULL,
    workflow_node_id uuid NULL,
    workflow_iteration_number integer NULL CHECK (workflow_iteration_number IS NULL OR workflow_iteration_number > 0),
    evaluated_by text NOT NULL,
    evaluated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, policy_id)
        REFERENCES insurance_claim_decision_policies(tenant_id, policy_id),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id),
    UNIQUE (tenant_id, decision_id)
);

CREATE INDEX ix_insurance_claim_decisions_document
    ON insurance_claim_decisions(tenant_id, document_id, evaluated_at DESC);

CREATE INDEX ix_insurance_claim_decisions_workflow
    ON insurance_claim_decisions(tenant_id, workflow_instance_id, evaluated_at DESC);

CREATE UNIQUE INDEX ux_insurance_claim_decisions_workflow_node_iteration
    ON insurance_claim_decisions(tenant_id, workflow_instance_id, workflow_node_id, workflow_iteration_number)
    WHERE workflow_instance_id IS NOT NULL AND workflow_node_id IS NOT NULL
      AND workflow_iteration_number IS NOT NULL;

CREATE INDEX ix_insurance_claim_decisions_policy
    ON insurance_claim_decisions(tenant_id, policy_code, policy_version_number, evaluated_at DESC);

COMMENT ON TABLE insurance_claim_decision_policies IS
    'Versioned tenant-governed insurer-neutral thresholds for coverage, duplicate, fraud, reserve, and payment authority decisions.';

COMMENT ON TABLE insurance_claim_decision_policy_events IS
    'Append-only snapshots of policy creation, content changes, activation, supersession, and archival.';

COMMENT ON TABLE insurance_claim_decisions IS
    'Immutable decision snapshots containing the policy version, context hash, bounded dimension outcomes, and Workflow/document correlation without raw claim input.';
