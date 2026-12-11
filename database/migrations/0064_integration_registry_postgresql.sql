CREATE TABLE integration_connections (
    connection_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    provider_code text NOT NULL,
    display_name text NOT NULL,
    status text NOT NULL CHECK (status IN ('Draft', 'Active', 'Disabled', 'NeedsAttention')),
    authentication_mode text NOT NULL CHECK (authentication_mode IN ('None', 'OAuth2', 'ServiceAccount', 'ApiKey', 'WebhookSecret')),
    endpoint_uri text NULL,
    secret_reference text NULL REFERENCES secret_references(secret_reference),
    settings_json jsonb NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(settings_json) = 'object'),
    last_tested_at timestamptz NULL,
    last_succeeded_at timestamptz NULL,
    last_error text NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, connection_id)
);

CREATE UNIQUE INDEX ux_integration_connections_tenant_name
    ON integration_connections(tenant_id, lower(display_name));

CREATE INDEX ix_integration_connections_tenant_provider
    ON integration_connections(tenant_id, provider_code, status);

COMMENT ON TABLE integration_connections IS
    'Tenant-scoped integration registry. Credentials are resolved through central secret references and never stored in settings JSON.';
