ALTER TABLE configuration_definitions
    ADD COLUMN allow_user_override boolean NOT NULL DEFAULT false,
    ADD COLUMN allow_user_room_override boolean NOT NULL DEFAULT false;

ALTER TABLE users ADD CONSTRAINT uq_users_user_tenant UNIQUE (user_id, tenant_id);
ALTER TABLE rooms ADD CONSTRAINT uq_rooms_room_tenant UNIQUE (room_id, tenant_id);

CREATE TABLE user_preference_values (
    user_preference_value_id uuid PRIMARY KEY,
    setting_key text NOT NULL REFERENCES configuration_definitions(setting_key),
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    user_id uuid NOT NULL,
    room_id uuid NULL,
    value_json jsonb NOT NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (user_id, tenant_id) REFERENCES users(user_id, tenant_id) ON DELETE CASCADE,
    FOREIGN KEY (room_id, tenant_id) REFERENCES rooms(room_id, tenant_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX ux_user_preference_values_global
    ON user_preference_values(tenant_id, user_id, setting_key)
    WHERE room_id IS NULL;

CREATE UNIQUE INDEX ux_user_preference_values_room
    ON user_preference_values(tenant_id, user_id, room_id, setting_key)
    WHERE room_id IS NOT NULL;

CREATE INDEX ix_user_preference_values_resolution
    ON user_preference_values(tenant_id, user_id, room_id);

CREATE TABLE user_preference_history (
    user_preference_history_id uuid PRIMARY KEY,
    user_preference_value_id uuid NOT NULL,
    setting_key text NOT NULL,
    tenant_id text NOT NULL,
    user_id uuid NOT NULL,
    room_id uuid NULL,
    old_value_json jsonb NULL,
    new_value_json jsonb NULL,
    operation text NOT NULL CHECK (operation IN ('Created', 'Updated', 'Reset')),
    version bigint NOT NULL CHECK (version > 0),
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_user_preference_history_lookup
    ON user_preference_history(tenant_id, user_id, setting_key, changed_at DESC);

CREATE OR REPLACE FUNCTION notify_contentverse_user_preference_changed()
RETURNS trigger AS $$
BEGIN
    PERFORM pg_notify(
        'contentverse_configuration_changed',
        json_build_object(
            'table', TG_TABLE_NAME,
            'tenantId', COALESCE(NEW.tenant_id, OLD.tenant_id),
            'changedAt', now()
        )::text
    );
    RETURN NULL;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER user_preference_values_changed
AFTER INSERT OR UPDATE OR DELETE ON user_preference_values
FOR EACH ROW EXECUTE FUNCTION notify_contentverse_user_preference_changed();

INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type,
    allow_deployment_override, allow_tenant_override, allow_room_override,
    allow_user_override, allow_user_room_override, default_value_json, validation_json
) VALUES
    ('preferences.default-room', 'Navigation', 'Default room', 'Room opened after sign-in.', 'String', false, true, false, true, false, '""'::jsonb, '{"maxLength": 36}'::jsonb),
    ('preferences.documents.page-size', 'Lists', 'Document page size', 'Documents loaded per page.', 'Integer', true, true, true, true, true, '25'::jsonb, '{"minimum": 10, "maximum": 200}'::jsonb),
    ('preferences.search.page-size', 'Lists', 'Search page size', 'Search results loaded per page.', 'Integer', true, true, true, true, true, '25'::jsonb, '{"minimum": 10, "maximum": 200}'::jsonb),
    ('preferences.search.load-more-size', 'Lists', 'Load more size', 'Additional results loaded by a load-more action.', 'Integer', true, true, true, true, true, '25'::jsonb, '{"minimum": 10, "maximum": 200}'::jsonb),
    ('preferences.viewer.mode', 'Viewer', 'Preferred viewer mode', 'Provider-neutral viewer preference.', 'String', true, true, true, true, true, '"Automatic"'::jsonb, '{"enum": ["Automatic", "Lightweight", "BroadFormat"]}'::jsonb),
    ('preferences.viewer.zoom', 'Viewer', 'Viewer zoom', 'Initial document zoom behavior.', 'String', true, true, true, true, true, '"FitWidth"'::jsonb, '{"enum": ["FitWidth", "FitPage", "ActualSize"]}'::jsonb),
    ('preferences.ui.compact-list', 'Appearance', 'Compact list', 'Use compact document list density.', 'Boolean', true, true, true, true, true, 'false'::jsonb, '{}'::jsonb),
    ('preferences.ui.date-format', 'Appearance', 'Date format', 'Preferred display date format.', 'String', true, true, true, true, true, '"TenantDefault"'::jsonb, '{"maxLength": 40}'::jsonb),
    ('preferences.ui.theme', 'Appearance', 'Theme', 'Validated UI theme token selection.', 'Json', true, true, true, true, true, '{"preset":"System"}'::jsonb, '{}'::jsonb),
    ('preferences.export.default-format', 'Export', 'Default export format', 'Default format presented by export commands.', 'String', true, true, true, true, true, '"Original"'::jsonb, '{"enum": ["Original", "PDF", "TIFF"]}'::jsonb),
    ('preferences.ocr.language', 'OCR', 'OCR language', 'Preferred OCR language code.', 'String', true, true, true, true, true, '"TenantDefault"'::jsonb, '{"maxLength": 35}'::jsonb),
    ('preferences.signature.provider', 'DigitalSignature', 'Signature provider', 'Preferred provider from the tenant-approved provider list.', 'String', false, true, true, true, true, '"TenantDefault"'::jsonb, '{"maxLength": 100}'::jsonb),
    ('preferences.signature.apply-all-frames', 'DigitalSignature', 'Apply signature to all frames', 'Apply a signature operation to all supported frames.', 'Boolean', true, true, true, true, true, 'false'::jsonb, '{}'::jsonb)
ON CONFLICT (setting_key) DO UPDATE SET
    allow_user_override = EXCLUDED.allow_user_override,
    allow_user_room_override = EXCLUDED.allow_user_room_override,
    validation_json = EXCLUDED.validation_json;
