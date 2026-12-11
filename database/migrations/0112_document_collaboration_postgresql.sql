CREATE TABLE document_view_sessions (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    document_id uuid NOT NULL,
    session_id uuid NOT NULL,
    user_id text NOT NULL CHECK (length(user_id) BETWEEN 1 AND 255),
    display_name text NOT NULL CHECK (length(display_name) BETWEEN 1 AND 255),
    opened_at timestamptz NOT NULL,
    last_heartbeat_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    PRIMARY KEY (tenant_id, document_id, session_id),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE
);

CREATE INDEX ix_document_view_sessions_active
    ON document_view_sessions (tenant_id, document_id, expires_at);

CREATE TABLE document_edit_leases (
    lease_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    document_id uuid NOT NULL,
    session_id uuid NOT NULL,
    holder_user_id text NOT NULL CHECK (length(holder_user_id) BETWEEN 1 AND 255),
    holder_display_name text NOT NULL CHECK (length(holder_display_name) BETWEEN 1 AND 255),
    base_document_version_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    workflow_work_item_id uuid NULL,
    acquired_at timestamptz NOT NULL,
    last_heartbeat_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    released_at timestamptz NULL,
    release_reason text NULL CHECK (release_reason IS NULL OR length(release_reason) <= 80),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX ux_document_edit_leases_active_document
    ON document_edit_leases (tenant_id, document_id)
    WHERE released_at IS NULL;

CREATE INDEX ix_document_edit_leases_history
    ON document_edit_leases (tenant_id, document_id, acquired_at DESC);
