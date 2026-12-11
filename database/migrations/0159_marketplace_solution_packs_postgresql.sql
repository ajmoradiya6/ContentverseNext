CREATE TABLE marketplace_pack_installations (
    installation_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    pack_code text NOT NULL CHECK (
        length(pack_code) BETWEEN 2 AND 80
        AND pack_code = lower(pack_code)
        AND pack_code ~ '^[a-z0-9][a-z0-9.-]+$'),
    installed_version text NOT NULL CHECK (length(btrim(installed_version)) BETWEEN 1 AND 40),
    manifest_sha256 text NOT NULL CHECK (manifest_sha256 ~ '^[a-f0-9]{64}$'),
    status text NOT NULL CHECK (status IN (
        'SetupRequired', 'Ready', 'Active', 'UpdateAvailable', 'Archived')),
    connection_bindings_json jsonb NOT NULL DEFAULT '{}'::jsonb
        CHECK (jsonb_typeof(connection_bindings_json) = 'object'),
    role_bindings_json jsonb NOT NULL DEFAULT '{}'::jsonb
        CHECK (jsonb_typeof(role_bindings_json) = 'object'),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    installed_by text NOT NULL CHECK (length(btrim(installed_by)) BETWEEN 1 AND 200),
    installed_at timestamptz NOT NULL DEFAULT now(),
    updated_by text NOT NULL CHECK (length(btrim(updated_by)) BETWEEN 1 AND 200),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, installation_id)
);

CREATE UNIQUE INDEX ux_marketplace_pack_installations_current
    ON marketplace_pack_installations(tenant_id, pack_code)
    WHERE status <> 'Archived';

CREATE INDEX ix_marketplace_pack_installations_tenant_status
    ON marketplace_pack_installations(tenant_id, status, updated_at DESC);

CREATE TABLE marketplace_pack_assets (
    asset_instance_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id text NOT NULL,
    installation_id uuid NOT NULL,
    pack_code text NOT NULL,
    pack_version text NOT NULL,
    template_key text NOT NULL CHECK (length(btrim(template_key)) BETWEEN 2 AND 100),
    entity_type text NOT NULL CHECK (entity_type IN (
        'Workflow', 'DocumentType', 'Form', 'GenerationTemplate',
        'NotificationTemplate', 'Rule', 'SavedSearch')),
    entity_id uuid NOT NULL,
    source_sha256 text NOT NULL CHECK (source_sha256 ~ '^[a-f0-9]{64}$'),
    customized boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, installation_id)
        REFERENCES marketplace_pack_installations(tenant_id, installation_id),
    UNIQUE (tenant_id, installation_id, entity_type, entity_id)
);

CREATE INDEX ix_marketplace_pack_assets_installation
    ON marketplace_pack_assets(tenant_id, installation_id, entity_type, template_key);

CREATE TABLE marketplace_pack_events (
    event_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id text NOT NULL,
    installation_id uuid NOT NULL,
    event_type text NOT NULL CHECK (length(btrim(event_type)) BETWEEN 1 AND 80),
    actor_user_id text NOT NULL CHECK (length(btrim(actor_user_id)) BETWEEN 1 AND 200),
    metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb
        CHECK (jsonb_typeof(metadata_json) = 'object'),
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, installation_id)
        REFERENCES marketplace_pack_installations(tenant_id, installation_id)
);

CREATE INDEX ix_marketplace_pack_events_installation
    ON marketplace_pack_events(tenant_id, installation_id, occurred_at DESC);

CREATE OR REPLACE FUNCTION reject_marketplace_pack_event_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE EXCEPTION 'Marketplace pack events are append-only';
END;
$$;

CREATE TRIGGER trg_marketplace_pack_events_immutable
BEFORE UPDATE OR DELETE ON marketplace_pack_events
FOR EACH ROW EXECUTE FUNCTION reject_marketplace_pack_event_mutation();

COMMENT ON TABLE marketplace_pack_installations IS
    'Tenant-scoped installation state for immutable Marketplace solution-pack versions.';
COMMENT ON TABLE marketplace_pack_assets IS
    'Provenance mapping from Marketplace templates to tenant-owned editable assets.';
COMMENT ON TABLE marketplace_pack_events IS
    'Append-only installation, configuration, asset-creation, update, and archive history.';
