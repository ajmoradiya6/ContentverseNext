INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type,
    allow_deployment_override, allow_tenant_override, allow_room_override,
    allow_user_override, allow_user_room_override, default_value_json, validation_json
) VALUES (
    'preferences.repository.custom-columns',
    'Lists',
    'Repository custom columns',
    'Ordered metadata field identifiers displayed as columns in the repository list view.',
    'Json',
    false, false, false, true, true,
    '[]'::jsonb,
    '{}'::jsonb
)
ON CONFLICT (setting_key) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    allow_user_override = EXCLUDED.allow_user_override,
    allow_user_room_override = EXCLUDED.allow_user_room_override;
