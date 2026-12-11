ALTER TABLE workflow_work_items
    DROP CONSTRAINT workflow_work_items_status_check;

ALTER TABLE workflow_work_items
    ADD CONSTRAINT workflow_work_items_status_check
    CHECK (status IN ('Waiting', 'Open', 'Completed', 'Cancelled'));

CREATE TABLE workflow_task_groups (
    task_group_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    node_type text NOT NULL CHECK (node_type IN ('HumanTask', 'Approval')),
    assignment_mode text NOT NULL CHECK (assignment_mode IN ('Initiator', 'Users', 'Role', 'RoomMembers', 'Legacy')),
    completion_rule text NOT NULL CHECK (completion_rule IN ('AnyOne', 'Everyone', 'Minimum', 'Sequential')),
    minimum_completions integer NOT NULL DEFAULT 1 CHECK (minimum_completions > 0),
    rejection_rule text NOT NULL DEFAULT 'AnyRejects' CHECK (rejection_rule IN ('AnyRejects', 'MinimumRejects', 'WaitForAll')),
    minimum_rejections integer NOT NULL DEFAULT 1 CHECK (minimum_rejections > 0),
    participant_snapshot_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Completed', 'Rejected', 'Cancelled')),
    outcome text NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

ALTER TABLE workflow_work_items
    ADD COLUMN task_group_id uuid NULL REFERENCES workflow_task_groups(task_group_id) ON DELETE CASCADE,
    ADD COLUMN participant_order integer NULL CHECK (participant_order IS NULL OR participant_order > 0);

CREATE INDEX ix_workflow_task_groups_instance
    ON workflow_task_groups(tenant_id, workflow_instance_id, status, created_at DESC);

CREATE INDEX ix_workflow_work_items_group
    ON workflow_work_items(task_group_id, status, participant_order);
