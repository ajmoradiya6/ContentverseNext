CREATE TABLE repository_user_external_groups (
    tenant_id text NOT NULL,
    user_id uuid NOT NULL,
    external_group_id text NOT NULL,
    observed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, user_id, external_group_id),
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id) ON DELETE CASCADE
);

CREATE INDEX ix_repository_user_external_groups_lookup
    ON repository_user_external_groups(tenant_id, external_group_id, user_id);

COMMENT ON TABLE repository_user_external_groups IS
    'Latest directory-group claims observed when a canonical user authenticated; used for explain-access administration and never as a separate authorization source.';
