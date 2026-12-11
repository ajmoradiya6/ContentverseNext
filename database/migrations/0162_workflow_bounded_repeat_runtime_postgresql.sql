CREATE TABLE workflow_repeat_states (
    repeat_state_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    current_iteration integer NOT NULL DEFAULT 0 CHECK (current_iteration BETWEEN 0 AND 20),
    maximum_iterations integer NOT NULL CHECK (maximum_iterations BETWEEN 1 AND 20),
    deadline_at timestamptz NOT NULL,
    reminder_count integer NOT NULL DEFAULT 0 CHECK (reminder_count BETWEEN 0 AND 20),
    maximum_reminders integer NOT NULL DEFAULT 0 CHECK (maximum_reminders BETWEEN 0 AND 20),
    idempotency_policy text NOT NULL CHECK (idempotency_policy IN ('PerIteration', 'ExternalKeyRequired')),
    status text NOT NULL CHECK (status IN ('Active', 'Satisfied', 'LimitReached', 'TimedOut', 'NeedsAttention', 'Cancelled')),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (tenant_id, workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_repeat_iteration_history (
    repeat_iteration_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    repeat_state_id uuid NOT NULL REFERENCES workflow_repeat_states(repeat_state_id) ON DELETE CASCADE,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    iteration_number integer NOT NULL CHECK (iteration_number BETWEEN 0 AND 20),
    outcome text NOT NULL CHECK (outcome IN ('Repeat', 'Satisfied', 'LimitReached', 'TimedOut', 'NeedsAttention', 'Cancelled')),
    condition_description text NOT NULL,
    actor_user_id text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (repeat_state_id, iteration_number, outcome),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_repeat_states_active_deadline
    ON workflow_repeat_states(tenant_id, deadline_at) WHERE status='Active';

ALTER TABLE workflow_scheduled_actions
    DROP CONSTRAINT IF EXISTS workflow_scheduled_actions_action_type_check,
    ADD CONSTRAINT workflow_scheduled_actions_action_type_check
        CHECK (action_type IN ('Timer', 'Escalation', 'EvidenceGate',
            'EvidenceValidationGate', 'ExternalRequestGate', 'SignatureGate', 'IntegrationGate',
            'GenerationGate', 'RepeatDelay', 'RepeatReminder', 'RepeatTimeout'));

CREATE OR REPLACE FUNCTION reject_workflow_repeat_history_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Workflow repeat iteration history is append-only';
END;
$$;

CREATE TRIGGER trg_workflow_repeat_iteration_history_immutable
BEFORE UPDATE OR DELETE ON workflow_repeat_iteration_history
FOR EACH ROW EXECUTE FUNCTION reject_workflow_repeat_history_mutation();
