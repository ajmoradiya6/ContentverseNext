CREATE TABLE workflows (
    workflow_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    workflow_code text NOT NULL CHECK (length(btrim(workflow_code)) BETWEEN 1 AND 80),
    lifecycle_status text NOT NULL DEFAULT 'DraftOnly'
        CHECK (lifecycle_status IN ('DraftOnly', 'Active', 'Archived')),
    active_version integer NULL CHECK (active_version > 0),
    draft_version integer NULL CHECK (draft_version > 0),
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, workflow_code),
    UNIQUE (tenant_id, workflow_id)
);

CREATE TABLE workflow_versions (
    workflow_id uuid NOT NULL REFERENCES workflows(workflow_id) ON DELETE CASCADE,
    version_number integer NOT NULL CHECK (version_number > 0),
    version_status text NOT NULL CHECK (version_status IN ('Draft', 'Active', 'Superseded')),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 160),
    description text NULL,
    graph_json jsonb NOT NULL,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (workflow_id, version_number)
);

CREATE TABLE document_type_workflow_assignments (
    document_type_id uuid PRIMARY KEY REFERENCES document_types(document_type_id) ON DELETE CASCADE,
    workflow_id uuid NOT NULL,
    workflow_version_number integer NOT NULL,
    assigned_by text NOT NULL,
    assigned_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (workflow_id, workflow_version_number)
        REFERENCES workflow_versions(workflow_id, version_number)
);

CREATE INDEX ix_workflows_tenant_status
    ON workflows(tenant_id, lifecycle_status, updated_at DESC);

CREATE INDEX ix_workflow_versions_active
    ON workflow_versions(workflow_id, version_number DESC)
    WHERE version_status = 'Active';

CREATE INDEX ix_document_type_workflow_assignments_workflow
    ON document_type_workflow_assignments(workflow_id, workflow_version_number);
