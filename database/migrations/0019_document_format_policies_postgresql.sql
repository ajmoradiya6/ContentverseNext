CREATE TABLE document_format_policies (
    policy_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    room_id uuid NULL,
    format_code text NOT NULL CHECK (format_code ~ '^[a-z0-9][a-z0-9-]{0,63}$'),
    upload_enabled boolean NULL,
    max_size_bytes bigint NULL CHECK (max_size_bytes IS NULL OR max_size_bytes > 0),
    action_overrides jsonb NOT NULL DEFAULT '{}'::jsonb
        CHECK (jsonb_typeof(action_overrides) = 'object'),
    updated_by text NOT NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id)
);

CREATE UNIQUE INDEX uq_document_format_policy_tenant
    ON document_format_policies(tenant_id, format_code)
    WHERE room_id IS NULL;

CREATE UNIQUE INDEX uq_document_format_policy_room
    ON document_format_policies(tenant_id, room_id, format_code)
    WHERE room_id IS NOT NULL;

CREATE INDEX ix_document_format_policy_resolution
    ON document_format_policies(tenant_id, format_code, room_id);

ALTER TABLE viewer_routing_decisions
    DROP CONSTRAINT IF EXISTS viewer_routing_decisions_selected_provider_check,
    ADD CONSTRAINT viewer_routing_decisions_selected_provider_check
        CHECK (selected_provider IN ('Leadtools', 'Syncfusion', 'Browser', 'Specialized'));

INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type,
    allow_deployment_override, allow_tenant_override, allow_room_override,
    allow_user_override, allow_user_room_override, is_secret,
    default_value_json, validation_json
) VALUES
    ('viewer.providers.specialized-enabled', 'Viewer', 'Specialized format handlers enabled',
     'Enables installed server-side handlers for scanned images, email messages, DjVu, and CAD formats.',
     'Boolean', true, true, true, false, false, false, 'false'::jsonb, '{}'::jsonb)
ON CONFLICT (setting_key) DO NOTHING;

COMMENT ON TABLE document_format_policies IS
    'Tenant and room restrictions over the immutable application-owned document format catalog.';
COMMENT ON COLUMN document_format_policies.action_overrides IS
    'Boolean action restrictions. A database value can disable a platform capability but cannot create a handler.';
