CREATE TABLE capture_watch_enrollments (
    watch_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    profile_id uuid NOT NULL,
    agent_token_hash text NOT NULL CHECK (length(agent_token_hash) = 64),
    created_by text NOT NULL,
    is_enabled boolean NOT NULL DEFAULT true,
    last_heartbeat_at timestamptz NULL,
    last_error text NULL CHECK (last_error IS NULL OR length(last_error) <= 1000),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, profile_id) REFERENCES capture_profiles(tenant_id, profile_id),
    UNIQUE (tenant_id, profile_id),
    UNIQUE (tenant_id, watch_id)
);

CREATE INDEX ix_capture_watch_enrollments_status
    ON capture_watch_enrollments(tenant_id, is_enabled, last_heartbeat_at);

COMMENT ON TABLE capture_watch_enrollments IS
    'Revocable long-lived Capture Agent enrollments. Only a SHA-256 token hash is persisted.';
