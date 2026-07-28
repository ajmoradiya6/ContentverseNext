CREATE TABLE deployments (
    deployment_id text PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    display_name text NOT NULL,
    deployment_mode text NOT NULL CHECK (deployment_mode IN ('Saas', 'OnPremises')),
    status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Disabled')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, display_name)
);

CREATE TABLE secret_references (
    secret_reference text PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    provider text NOT NULL CHECK (provider IN ('Environment', 'EncryptedDatabase', 'Vault', 'AzureKeyVault', 'AwsSecretsManager')),
    locator text NOT NULL,
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE rooms (
    room_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    deployment_id text NOT NULL REFERENCES deployments(deployment_id),
    room_code text NOT NULL,
    display_name text NOT NULL,
    data_isolation_mode text NOT NULL CHECK (data_isolation_mode IN ('SharedDatabase', 'DedicatedDatabase')),
    database_provider text NULL CHECK (database_provider IN ('PostgreSql', 'SqlServer')),
    database_host text NULL,
    database_port integer NULL CHECK (database_port BETWEEN 1 AND 65535),
    database_name text NULL,
    connection_secret_reference text NULL REFERENCES secret_references(secret_reference),
    status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Disabled', 'Migrating')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, room_code),
    CHECK (
        (data_isolation_mode = 'SharedDatabase' AND database_provider IS NULL AND database_name IS NULL AND connection_secret_reference IS NULL)
        OR
        (data_isolation_mode = 'DedicatedDatabase' AND database_provider IS NOT NULL AND database_name IS NOT NULL AND connection_secret_reference IS NOT NULL)
    )
);

CREATE INDEX ix_deployments_tenant_id ON deployments(tenant_id);
CREATE INDEX ix_rooms_tenant_id ON rooms(tenant_id);
CREATE INDEX ix_rooms_deployment_id ON rooms(deployment_id);

CREATE TABLE configuration_definitions (
    setting_key text PRIMARY KEY,
    section text NOT NULL,
    display_name text NOT NULL,
    description text NULL,
    value_type text NOT NULL CHECK (value_type IN ('String', 'Integer', 'Boolean', 'Json')),
    allow_deployment_override boolean NOT NULL DEFAULT true,
    allow_tenant_override boolean NOT NULL DEFAULT true,
    allow_room_override boolean NOT NULL DEFAULT true,
    is_secret boolean NOT NULL DEFAULT false,
    default_value_json jsonb NULL,
    validation_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK (NOT is_secret OR default_value_json IS NULL)
);

CREATE TABLE configuration_values (
    configuration_value_id uuid PRIMARY KEY,
    setting_key text NOT NULL REFERENCES configuration_definitions(setting_key),
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    scope_type text NOT NULL CHECK (scope_type IN ('Deployment', 'Tenant', 'Room')),
    deployment_id text NULL REFERENCES deployments(deployment_id),
    room_id uuid NULL REFERENCES rooms(room_id),
    value_json jsonb NULL,
    secret_reference text NULL REFERENCES secret_references(secret_reference),
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK ((value_json IS NULL) <> (secret_reference IS NULL)),
    CHECK (
        (scope_type = 'Tenant' AND deployment_id IS NULL AND room_id IS NULL)
        OR (scope_type = 'Deployment' AND deployment_id IS NOT NULL AND room_id IS NULL)
        OR (scope_type = 'Room' AND deployment_id IS NULL AND room_id IS NOT NULL)
    )
);

CREATE UNIQUE INDEX ux_configuration_values_tenant
    ON configuration_values(setting_key, tenant_id)
    WHERE scope_type = 'Tenant';
CREATE UNIQUE INDEX ux_configuration_values_deployment
    ON configuration_values(setting_key, tenant_id, deployment_id)
    WHERE scope_type = 'Deployment';
CREATE UNIQUE INDEX ux_configuration_values_room
    ON configuration_values(setting_key, tenant_id, room_id)
    WHERE scope_type = 'Room';
CREATE INDEX ix_configuration_values_resolution
    ON configuration_values(tenant_id, setting_key, scope_type);

CREATE TABLE configuration_history (
    configuration_history_id uuid PRIMARY KEY,
    configuration_value_id uuid NOT NULL,
    setting_key text NOT NULL,
    tenant_id text NOT NULL,
    scope_type text NOT NULL,
    deployment_id text NULL,
    room_id uuid NULL,
    old_value_json jsonb NULL,
    new_value_json jsonb NULL,
    old_secret_reference text NULL,
    new_secret_reference text NULL,
    version bigint NOT NULL,
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_configuration_history_lookup
    ON configuration_history(tenant_id, setting_key, changed_at DESC);

CREATE TABLE email_profiles (
    email_profile_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    profile_code text NOT NULL,
    display_name text NOT NULL,
    smtp_host text NOT NULL,
    smtp_port integer NOT NULL CHECK (smtp_port BETWEEN 1 AND 65535),
    security_mode text NOT NULL CHECK (security_mode IN ('None', 'StartTls', 'Tls')),
    username text NULL,
    password_secret_reference text NULL REFERENCES secret_references(secret_reference),
    sender_address text NOT NULL,
    sender_name text NOT NULL,
    is_enabled boolean NOT NULL DEFAULT true,
    is_tenant_default boolean NOT NULL DEFAULT false,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, profile_code)
);

CREATE UNIQUE INDEX ux_email_profiles_tenant_default
    ON email_profiles(tenant_id)
    WHERE is_tenant_default;

CREATE TABLE room_email_profile_assignments (
    room_id uuid PRIMARY KEY REFERENCES rooms(room_id) ON DELETE CASCADE,
    email_profile_id uuid NOT NULL REFERENCES email_profiles(email_profile_id),
    assigned_by text NOT NULL,
    assigned_at timestamptz NOT NULL DEFAULT now()
);

CREATE OR REPLACE FUNCTION notify_contentverse_configuration_changed()
RETURNS trigger AS $$
BEGIN
    PERFORM pg_notify(
        'contentverse_configuration_changed',
        json_build_object(
            'table', TG_TABLE_NAME,
            'tenantId', NEW.tenant_id,
            'changedAt', now()
        )::text
    );
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER configuration_values_changed
AFTER INSERT OR UPDATE ON configuration_values
FOR EACH ROW EXECUTE FUNCTION notify_contentverse_configuration_changed();

CREATE TRIGGER email_profiles_changed
AFTER INSERT OR UPDATE ON email_profiles
FOR EACH ROW EXECUTE FUNCTION notify_contentverse_configuration_changed();

INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type, default_value_json
) VALUES
    ('viewer.default-engine', 'Viewer', 'Default viewer engine', 'Default document viewer engine.', 'String', '"Leadtools"'::jsonb),
    ('viewer.automatic-engine-selection', 'Viewer', 'Automatic viewer selection', 'Select the viewer engine from the requested capability and document format.', 'Boolean', 'true'::jsonb),
    ('documents.storage-layout', 'Documents', 'Document storage layout', 'Storage layout used for new document versions and renditions.', 'String', '"ObjectPerRendition"'::jsonb),
    ('notifications.email-enabled', 'Notifications', 'Email notifications enabled', 'Allows the notification worker to send email.', 'Boolean', 'true'::jsonb);
