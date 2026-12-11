ALTER TABLE external_user_identities
    ADD COLUMN directory_last_seen_at timestamptz NULL,
    ADD COLUMN directory_missing_since timestamptz NULL;

CREATE TABLE directory_sync_policies (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    provider_id text NOT NULL,
    is_enabled boolean NOT NULL DEFAULT false,
    missing_user_action text NOT NULL DEFAULT 'Keep' CHECK (missing_user_action IN ('Keep', 'Suspend')),
    grace_period_days integer NOT NULL DEFAULT 7 CHECK (grace_period_days BETWEEN 0 AND 90),
    reactivate_when_found boolean NOT NULL DEFAULT true,
    release_named_seat boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    last_sync_at timestamptz NULL,
    last_sync_status text NULL CHECK (last_sync_status IS NULL OR last_sync_status IN ('Succeeded', 'Failed')),
    last_user_count integer NOT NULL DEFAULT 0 CHECK (last_user_count >= 0),
    last_group_count integer NOT NULL DEFAULT 0 CHECK (last_group_count >= 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, provider_id),
    FOREIGN KEY (tenant_id, provider_id)
        REFERENCES external_identity_providers(tenant_id, provider_id) ON DELETE CASCADE
);

CREATE TABLE directory_sync_runs (
    run_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    provider_id text NOT NULL,
    source text NOT NULL,
    status text NOT NULL CHECK (status IN ('Succeeded', 'Failed')),
    is_complete boolean NOT NULL,
    received_users integer NOT NULL CHECK (received_users >= 0),
    created_users integer NOT NULL CHECK (created_users >= 0),
    updated_users integer NOT NULL CHECK (updated_users >= 0),
    suspended_users integer NOT NULL CHECK (suspended_users >= 0),
    reactivated_users integer NOT NULL CHECK (reactivated_users >= 0),
    group_memberships integer NOT NULL CHECK (group_memberships >= 0),
    failure_reason text NULL,
    started_at timestamptz NOT NULL,
    completed_at timestamptz NOT NULL,
    FOREIGN KEY (tenant_id, provider_id)
        REFERENCES external_identity_providers(tenant_id, provider_id) ON DELETE CASCADE
);

CREATE INDEX ix_directory_sync_runs_lookup
    ON directory_sync_runs(tenant_id, provider_id, completed_at DESC);
CREATE INDEX ix_external_user_directory_lifecycle
    ON external_user_identities(tenant_id, provider_id, directory_missing_since)
    WHERE directory_missing_since IS NOT NULL;

COMMENT ON TABLE directory_sync_policies IS
    'Provider-neutral directory lifecycle policy shared by on-premises AD/LDAP agents and future SaaS SCIM connectors.';
COMMENT ON TABLE directory_sync_runs IS
    'Immutable result summary for each pushed directory snapshot.';
