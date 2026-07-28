CREATE TABLE saas_tenant_provisioning_operations (
    tenant_id text PRIMARY KEY REFERENCES tenants(tenant_id),
    request_hash text NOT NULL CHECK (length(request_hash) = 64),
    owner_user_id uuid NOT NULL,
    administrator_profile_id uuid NOT NULL,
    member_profile_id uuid NOT NULL,
    viewer_profile_id uuid NOT NULL,
    deployment_id text NOT NULL,
    starter_room_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, owner_user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, administrator_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id),
    FOREIGN KEY (tenant_id, member_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id),
    FOREIGN KEY (tenant_id, viewer_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id),
    FOREIGN KEY (deployment_id) REFERENCES deployments(deployment_id),
    FOREIGN KEY (starter_room_id) REFERENCES rooms(room_id)
);

CREATE INDEX ix_saas_tenant_provisioning_created
    ON saas_tenant_provisioning_operations(created_at DESC);
