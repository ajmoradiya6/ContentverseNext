CREATE TABLE product_plans (
    plan_code text PRIMARY KEY,
    display_name text NOT NULL,
    description text NULL,
    deployment_scope text NOT NULL CHECK (deployment_scope IN ('Any', 'Saas', 'OnPremises')),
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE product_plan_features (
    plan_code text NOT NULL REFERENCES product_plans(plan_code) ON DELETE CASCADE,
    feature_code text NOT NULL REFERENCES features(feature_code),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (plan_code, feature_code)
);

CREATE TABLE feature_packs (
    pack_code text PRIMARY KEY,
    display_name text NOT NULL,
    description text NULL,
    deployment_scope text NOT NULL CHECK (deployment_scope IN ('Any', 'Saas', 'OnPremises')),
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE feature_pack_features (
    pack_code text NOT NULL REFERENCES feature_packs(pack_code) ON DELETE CASCADE,
    feature_code text NOT NULL REFERENCES features(feature_code),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (pack_code, feature_code)
);

CREATE TABLE permissions (
    permission_code text PRIMARY KEY,
    display_name text NOT NULL,
    description text NULL,
    required_feature_code text NULL REFERENCES features(feature_code),
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE tenant_plan_entitlements (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    plan_code text NOT NULL REFERENCES product_plans(plan_code),
    source text NOT NULL CHECK (source IN ('SaasControlPlane', 'SignedLicense', 'UnsignedLicense')),
    license_document_id uuid NULL REFERENCES license_documents(license_document_id),
    starts_at timestamptz NOT NULL,
    expires_at timestamptz NULL,
    status text NOT NULL CHECK (status IN ('Active', 'Suspended', 'Expired', 'Cancelled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, plan_code),
    CHECK (expires_at IS NULL OR expires_at > starts_at)
);

CREATE TABLE tenant_feature_pack_entitlements (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    pack_code text NOT NULL REFERENCES feature_packs(pack_code),
    source text NOT NULL CHECK (source IN ('SaasControlPlane', 'SignedLicense', 'UnsignedLicense')),
    license_document_id uuid NULL REFERENCES license_documents(license_document_id),
    starts_at timestamptz NOT NULL,
    expires_at timestamptz NULL,
    status text NOT NULL CHECK (status IN ('Active', 'Suspended', 'Expired', 'Cancelled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, pack_code),
    CHECK (expires_at IS NULL OR expires_at > starts_at)
);

CREATE TABLE license_seat_pools (
    seat_pool_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    pool_code text NOT NULL,
    display_name text NOT NULL,
    plan_code text NOT NULL,
    seat_type text NOT NULL CHECK (seat_type IN ('Named', 'Concurrent')),
    capacity integer NOT NULL CHECK (capacity > 0),
    lease_duration_seconds integer NOT NULL DEFAULT 300
        CHECK (lease_duration_seconds BETWEEN 60 AND 86400),
    source text NOT NULL CHECK (source IN ('SaasControlPlane', 'SignedLicense', 'UnsignedLicense')),
    license_document_id uuid NULL REFERENCES license_documents(license_document_id),
    starts_at timestamptz NOT NULL,
    expires_at timestamptz NULL,
    status text NOT NULL CHECK (status IN ('Active', 'Suspended', 'Expired', 'Cancelled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, pool_code),
    UNIQUE (tenant_id, seat_pool_id),
    FOREIGN KEY (tenant_id, plan_code) REFERENCES tenant_plan_entitlements(tenant_id, plan_code),
    CHECK (expires_at IS NULL OR expires_at > starts_at)
);

CREATE TABLE access_profiles (
    access_profile_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    profile_code text NOT NULL,
    display_name text NOT NULL,
    description text NULL,
    seat_pool_id uuid NULL,
    priority integer NOT NULL DEFAULT 0,
    is_system boolean NOT NULL DEFAULT false,
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, profile_code),
    UNIQUE (tenant_id, access_profile_id),
    FOREIGN KEY (tenant_id, seat_pool_id) REFERENCES license_seat_pools(tenant_id, seat_pool_id)
);

CREATE TABLE access_profile_permissions (
    access_profile_id uuid NOT NULL REFERENCES access_profiles(access_profile_id) ON DELETE CASCADE,
    permission_code text NOT NULL REFERENCES permissions(permission_code),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (access_profile_id, permission_code)
);

ALTER TABLE users
    ADD CONSTRAINT uq_users_tenant_user UNIQUE (tenant_id, user_id);

ALTER TABLE external_identity_providers
    ADD CONSTRAINT uq_external_identity_providers_tenant_provider UNIQUE (tenant_id, provider_id);

CREATE TABLE external_group_access_profile_mappings (
    mapping_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    provider_id text NOT NULL,
    external_group_id text NOT NULL,
    external_group_path text NULL,
    access_profile_id uuid NOT NULL,
    priority integer NOT NULL DEFAULT 0,
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, provider_id, external_group_id, access_profile_id),
    FOREIGN KEY (tenant_id, provider_id)
        REFERENCES external_identity_providers(tenant_id, provider_id),
    FOREIGN KEY (tenant_id, access_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id)
);

CREATE TABLE named_seat_assignments (
    assignment_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    seat_pool_id uuid NOT NULL,
    user_id uuid NOT NULL,
    assigned_by_user_id uuid NULL,
    assigned_at timestamptz NOT NULL,
    released_by_user_id uuid NULL,
    released_at timestamptz NULL,
    release_reason text NULL,
    FOREIGN KEY (tenant_id, seat_pool_id)
        REFERENCES license_seat_pools(tenant_id, seat_pool_id),
    FOREIGN KEY (tenant_id, user_id)
        REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, assigned_by_user_id)
        REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, released_by_user_id)
        REFERENCES users(tenant_id, user_id),
    CHECK (released_at IS NULL OR released_at >= assigned_at)
);

CREATE UNIQUE INDEX uq_named_seat_assignments_active_user_pool
    ON named_seat_assignments(seat_pool_id, user_id)
    WHERE released_at IS NULL;
CREATE INDEX ix_named_seat_assignments_pool_active
    ON named_seat_assignments(tenant_id, seat_pool_id)
    WHERE released_at IS NULL;

CREATE TABLE concurrent_seat_leases (
    lease_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    seat_pool_id uuid NOT NULL,
    user_id uuid NOT NULL,
    session_id text NOT NULL,
    node_id text NULL,
    acquired_at timestamptz NOT NULL,
    last_heartbeat_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    released_at timestamptz NULL,
    release_reason text NULL,
    FOREIGN KEY (tenant_id, seat_pool_id)
        REFERENCES license_seat_pools(tenant_id, seat_pool_id),
    FOREIGN KEY (tenant_id, user_id)
        REFERENCES users(tenant_id, user_id),
    CHECK (expires_at > acquired_at),
    CHECK (last_heartbeat_at >= acquired_at),
    CHECK (released_at IS NULL OR released_at >= acquired_at)
);

CREATE UNIQUE INDEX uq_concurrent_seat_leases_active_session_pool
    ON concurrent_seat_leases(seat_pool_id, user_id, session_id)
    WHERE released_at IS NULL;
CREATE INDEX ix_concurrent_seat_leases_pool_expiry
    ON concurrent_seat_leases(tenant_id, seat_pool_id, expires_at)
    WHERE released_at IS NULL;
CREATE INDEX ix_concurrent_seat_leases_session
    ON concurrent_seat_leases(tenant_id, session_id)
    WHERE released_at IS NULL;

CREATE TABLE authorization_decisions (
    decision_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    user_id uuid NULL,
    operation text NOT NULL,
    feature_code text NULL,
    permission_code text NULL,
    access_profile_id uuid NULL,
    seat_pool_id uuid NULL,
    lease_id uuid NULL REFERENCES concurrent_seat_leases(lease_id),
    allowed boolean NOT NULL,
    reason_code text NOT NULL,
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    occurred_at timestamptz NOT NULL,
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, access_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id),
    FOREIGN KEY (tenant_id, seat_pool_id)
        REFERENCES license_seat_pools(tenant_id, seat_pool_id)
);

CREATE INDEX ix_authorization_decisions_tenant_occurred
    ON authorization_decisions(tenant_id, occurred_at DESC);
CREATE INDEX ix_authorization_decisions_denied
    ON authorization_decisions(tenant_id, occurred_at DESC)
    WHERE allowed = false;
CREATE INDEX ix_authorization_decisions_user
    ON authorization_decisions(tenant_id, user_id, occurred_at DESC);
