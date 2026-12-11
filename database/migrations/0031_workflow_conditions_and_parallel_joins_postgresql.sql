CREATE TABLE workflow_parallel_joins (
    parallel_join_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    node_name text NOT NULL,
    join_rule text NOT NULL CHECK (join_rule IN ('Everyone', 'Any', 'Minimum')),
    minimum_branches integer NOT NULL DEFAULT 1 CHECK (minimum_branches > 0),
    required_branches integer NOT NULL CHECK (required_branches > 0),
    status text NOT NULL DEFAULT 'Waiting' CHECK (status IN ('Waiting', 'Released', 'Cancelled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    released_at timestamptz NULL,
    UNIQUE (workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_parallel_join_arrivals (
    parallel_join_id uuid NOT NULL REFERENCES workflow_parallel_joins(parallel_join_id) ON DELETE CASCADE,
    source_node_id uuid NOT NULL,
    arrived_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (parallel_join_id, source_node_id)
);

CREATE INDEX ix_workflow_parallel_joins_instance
    ON workflow_parallel_joins(tenant_id, workflow_instance_id, status);
