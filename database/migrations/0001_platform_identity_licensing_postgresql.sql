CREATE TABLE tenants (
    tenant_id text PRIMARY KEY,
    display_name text NOT NULL,
    deployment_mode text NOT NULL CHECK (deployment_mode IN ('Saas', 'OnPremises')),
    status text NOT NULL CHECK (status IN ('Active', 'Suspended', 'Deleted')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE external_identity_providers (
    provider_id text PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    provider_type text NOT NULL,
    display_name text NOT NULL,
    authority_url text NULL,
    client_id text NULL,
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    is_enabled boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE users (
    user_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    display_name text NOT NULL,
    email text NOT NULL,
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, email)
);

CREATE TABLE external_user_identities (
    external_identity_id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(user_id),
    provider_id text NOT NULL REFERENCES external_identity_providers(provider_id),
    provider_subject text NOT NULL,
    user_principal_name text NULL,
    email text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (provider_id, provider_subject)
);

CREATE TABLE roles (
    role_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    role_code text NOT NULL,
    display_name text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, role_code)
);

CREATE TABLE user_roles (
    user_id uuid NOT NULL REFERENCES users(user_id),
    role_id uuid NOT NULL REFERENCES roles(role_id),
    assigned_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, role_id)
);

CREATE TABLE features (
    feature_code text PRIMARY KEY,
    display_name text NOT NULL,
    description text NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE license_documents (
    license_document_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    license_payload jsonb NOT NULL,
    signature text NULL,
    starts_at timestamptz NOT NULL,
    expires_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE tenant_entitlements (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    feature_code text NOT NULL REFERENCES features(feature_code),
    source text NOT NULL CHECK (source IN ('SaasControlPlane', 'SignedLicense', 'UnsignedLicense')),
    starts_at timestamptz NOT NULL,
    expires_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, feature_code)
);

CREATE TABLE tenant_limits (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    limit_code text NOT NULL,
    limit_value bigint NOT NULL,
    source text NOT NULL CHECK (source IN ('SaasControlPlane', 'SignedLicense', 'UnsignedLicense')),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, limit_code)
);

CREATE TABLE feature_flags (
    feature_code text NOT NULL REFERENCES features(feature_code),
    tenant_id text NULL REFERENCES tenants(tenant_id),
    is_enabled boolean NOT NULL,
    rules_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (feature_code, tenant_id)
);

CREATE INDEX ix_external_identity_providers_tenant_id ON external_identity_providers(tenant_id);
CREATE INDEX ix_users_tenant_id ON users(tenant_id);
CREATE INDEX ix_roles_tenant_id ON roles(tenant_id);
CREATE INDEX ix_tenant_entitlements_tenant_id ON tenant_entitlements(tenant_id);
CREATE INDEX ix_feature_flags_tenant_id ON feature_flags(tenant_id);

CREATE TABLE audit_events (
    audit_event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    user_id text NULL,
    action text NOT NULL,
    entity_type text NOT NULL,
    entity_id text NULL,
    succeeded boolean NOT NULL,
    failure_reason text NULL,
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    occurred_at timestamptz NOT NULL
);

CREATE INDEX ix_audit_events_tenant_occurred_at ON audit_events(tenant_id, occurred_at DESC);
CREATE INDEX ix_audit_events_user_id ON audit_events(user_id);
CREATE INDEX ix_audit_events_action ON audit_events(action);

CREATE TABLE documents (
    document_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    name text NOT NULL,
    current_version_object_key text NOT NULL,
    content_type text NOT NULL,
    size_bytes bigint NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_documents_tenant_id ON documents(tenant_id);

CREATE TABLE document_processing_jobs (
    job_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    requested_by_user_id text NOT NULL,
    job_type text NOT NULL,
    source_object_key text NOT NULL,
    target_object_key text NULL,
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    status text NOT NULL CHECK (status IN ('Queued', 'Processing', 'Succeeded', 'Failed', 'DeadLettered')),
    attempts integer NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL,
    started_at timestamptz NULL,
    completed_at timestamptz NULL,
    error_code text NULL,
    error_message text NULL
);

CREATE INDEX ix_document_processing_jobs_queue ON document_processing_jobs(status, job_type, created_at);
CREATE INDEX ix_document_processing_jobs_tenant_id ON document_processing_jobs(tenant_id);
