CREATE TABLE workflow_instances (
    workflow_instance_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    room_id uuid NOT NULL REFERENCES rooms(room_id),
    document_id uuid NOT NULL REFERENCES documents(document_id) ON DELETE CASCADE,
    document_type_id uuid NOT NULL REFERENCES document_types(document_type_id),
    workflow_id uuid NOT NULL,
    workflow_version_number integer NOT NULL,
    workflow_name text NOT NULL,
    document_name text NOT NULL,
    status text NOT NULL CHECK (status IN ('Running', 'Completed', 'Failed', 'Cancelled')),
    current_node_id uuid NULL,
    current_node_name text NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    started_by text NOT NULL,
    failure_code text NULL,
    failure_message text NULL,
    started_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (tenant_id, document_id),
    UNIQUE (tenant_id, workflow_instance_id),
    FOREIGN KEY (workflow_id, workflow_version_number)
        REFERENCES workflow_versions(workflow_id, version_number)
);

CREATE TABLE workflow_work_items (
    work_item_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    document_id uuid NOT NULL,
    room_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    node_type text NOT NULL CHECK (node_type IN ('HumanTask', 'Approval')),
    assigned_user_id text NULL,
    assigned_role text NULL,
    status text NOT NULL CHECK (status IN ('Open', 'Completed', 'Cancelled')),
    outcome text NULL,
    comment text NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    due_at timestamptz NULL,
    completed_by text NULL,
    completed_at timestamptz NULL,
    CHECK (assigned_user_id IS NOT NULL OR assigned_role IS NOT NULL),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id)
        REFERENCES rooms(tenant_id, room_id)
);

CREATE TABLE workflow_transition_history (
    transition_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    sequence_number integer NOT NULL CHECK (sequence_number > 0),
    source_node_id uuid NULL,
    source_node_name text NULL,
    target_node_id uuid NOT NULL,
    target_node_name text NOT NULL,
    transition_kind text NOT NULL,
    outcome text NULL,
    condition_expression text NULL,
    actor_user_id text NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (workflow_instance_id, sequence_number),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_scheduled_actions (
    scheduled_action_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    action_type text NOT NULL CHECK (action_type IN ('Timer', 'Escalation')),
    due_at timestamptz NOT NULL,
    status text NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Processing', 'Completed', 'Failed')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    last_error text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_notification_outbox (
    notification_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    template_key text NOT NULL,
    payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    status text NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Processing', 'Sent', 'Failed')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    last_error text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    sent_at timestamptz NULL,
    UNIQUE (workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_instances_document
    ON workflow_instances(tenant_id, document_id);
CREATE INDEX ix_workflow_work_items_assigned_user
    ON workflow_work_items(tenant_id, assigned_user_id, status, created_at DESC);
CREATE INDEX ix_workflow_work_items_assigned_role
    ON workflow_work_items(tenant_id, assigned_role, status, created_at DESC);
CREATE INDEX ix_workflow_scheduled_actions_due
    ON workflow_scheduled_actions(status, due_at, available_at)
    WHERE status IN ('Pending', 'Failed');
CREATE INDEX ix_workflow_notification_outbox_pending
    ON workflow_notification_outbox(status, available_at)
    WHERE status IN ('Pending', 'Failed');
