INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type,
    allow_deployment_override, allow_tenant_override, allow_room_override,
    allow_user_override, allow_user_room_override, default_value_json, validation_json
)
VALUES (
    'preferences.notifications.desktop-alerts',
    'Notifications',
    'Desktop notification alerts',
    'Shows action-required operating-system notifications while Contentverse is open in a background browser tab.',
    'String',
    true, true, false, true, false,
    '"Off"'::jsonb,
    '{"enum":["Enabled","Off"]}'::jsonb
)
ON CONFLICT (setting_key) DO UPDATE SET
    section = EXCLUDED.section,
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    value_type = EXCLUDED.value_type,
    allow_deployment_override = EXCLUDED.allow_deployment_override,
    allow_tenant_override = EXCLUDED.allow_tenant_override,
    allow_room_override = EXCLUDED.allow_room_override,
    allow_user_override = EXCLUDED.allow_user_override,
    allow_user_room_override = EXCLUDED.allow_user_room_override,
    default_value_json = EXCLUDED.default_value_json,
    validation_json = EXCLUDED.validation_json;
