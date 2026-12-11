CREATE TABLE cloud_import_connectors (
    connector_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    provider_type text NOT NULL CHECK (provider_type IN ('ObjectCatalog')),
    catalog_uri text NOT NULL CHECK (length(catalog_uri) BETWEEN 8 AND 2000),
    root_prefix text NOT NULL DEFAULT '' CHECK (length(root_prefix) <= 1000),
    authentication_mode text NOT NULL DEFAULT 'None' CHECK (authentication_mode IN ('None', 'Bearer', 'Header')),
    authentication_header text NULL CHECK (authentication_header IS NULL OR length(authentication_header) BETWEEN 1 AND 100),
    secret_reference text NULL REFERENCES secret_references(secret_reference),
    default_capture_profile_id uuid NULL,
    is_enabled boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, default_capture_profile_id) REFERENCES capture_profiles(tenant_id, profile_id),
    UNIQUE (tenant_id, connector_id)
);

CREATE TABLE cloud_import_watches (
    watch_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    connector_id uuid NOT NULL,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    prefix text NOT NULL DEFAULT '' CHECK (length(prefix) <= 1000),
    capture_profile_id uuid NOT NULL,
    interval_minutes integer NOT NULL CHECK (interval_minutes BETWEEN 5 AND 10080),
    is_enabled boolean NOT NULL DEFAULT true,
    next_run_at timestamptz NOT NULL DEFAULT now(),
    last_run_at timestamptz NULL,
    last_error text NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, connector_id) REFERENCES cloud_import_connectors(tenant_id, connector_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, capture_profile_id) REFERENCES capture_profiles(tenant_id, profile_id),
    UNIQUE (tenant_id, watch_id)
);

CREATE UNIQUE INDEX ux_cloud_import_connectors_tenant_name
    ON cloud_import_connectors(tenant_id, lower(name));

CREATE UNIQUE INDEX ux_cloud_import_watches_connector_name
    ON cloud_import_watches(tenant_id, connector_id, lower(name));

CREATE INDEX ix_cloud_import_watches_due
    ON cloud_import_watches(next_run_at) WHERE is_enabled;

COMMENT ON TABLE cloud_import_connectors IS
    'Tenant-scoped remote object catalogs. Credentials are referenced through the central secret system and never stored here.';
COMMENT ON TABLE cloud_import_watches IS
    'Durable schedules for connector prefixes; execution is performed by the cloud-import worker phase.';
