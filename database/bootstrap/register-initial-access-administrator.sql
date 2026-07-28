\set ON_ERROR_STOP on

BEGIN;

SELECT set_config('contentverse.bootstrap.tenant_id', :'tenant_id', true);
SELECT set_config('contentverse.bootstrap.provider_id', :'provider_id', true);
SELECT set_config('contentverse.bootstrap.external_group_id', :'external_group_id', true);

DO $$
DECLARE
    requested_tenant_id text := current_setting('contentverse.bootstrap.tenant_id');
    requested_provider_id text := current_setting('contentverse.bootstrap.provider_id');
    requested_group_id text := current_setting('contentverse.bootstrap.external_group_id');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM tenants WHERE tenant_id = requested_tenant_id AND status = 'Active') THEN
        RAISE EXCEPTION 'Active tenant % was not found.', requested_tenant_id;
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM external_identity_providers
        WHERE tenant_id = requested_tenant_id AND provider_id = requested_provider_id AND is_enabled
    ) THEN
        RAISE EXCEPTION 'Enabled identity provider % was not found for tenant %.', requested_provider_id, requested_tenant_id;
    END IF;
    IF EXISTS (
        SELECT 1 FROM external_group_access_profile_mappings
        WHERE tenant_id = requested_tenant_id AND provider_id = requested_provider_id
          AND external_group_id = requested_group_id AND is_active
    ) THEN
        RAISE EXCEPTION 'Active access mapping already exists for group %.', requested_group_id;
    END IF;
END $$;

INSERT INTO access_profiles (
    access_profile_id, tenant_id, profile_code, display_name, description,
    seat_pool_id, priority, is_system, is_active, version, updated_by,
    created_at, updated_at)
VALUES (
    :'profile_id', :'tenant_id', :'profile_code', :'display_name',
    'Installer-created first administrator. Manage this profile through Licensing & Access.',
    NULL, 10000, true, true, 1, 'installation-bootstrap', now(), now());

INSERT INTO access_profile_permissions (access_profile_id, permission_code)
VALUES
    (:'profile_id', 'platform.tenant-admin'),
    (:'profile_id', 'licensing.manage');

INSERT INTO access_profile_history (
    history_id, access_profile_id, tenant_id, profile_code, display_name,
    description, seat_pool_id, priority, is_system, is_active,
    permissions_json, version, changed_by, changed_at)
VALUES (
    gen_random_uuid(), :'profile_id', :'tenant_id', :'profile_code', :'display_name',
    'Installer-created first administrator. Manage this profile through Licensing & Access.',
    NULL, 10000, true, true,
    '["licensing.manage","platform.tenant-admin"]'::jsonb,
    1, 'installation-bootstrap', now());

INSERT INTO external_group_access_profile_mappings (
    mapping_id, tenant_id, provider_id, external_group_id, external_group_path,
    access_profile_id, priority, is_active, version, updated_by, created_at, updated_at)
VALUES (
    :'mapping_id', :'tenant_id', :'provider_id', :'external_group_id', :'external_group_id',
    :'profile_id', 10000, true, 1, 'installation-bootstrap', now(), now());

INSERT INTO external_group_access_profile_mapping_history (
    history_id, mapping_id, tenant_id, provider_id, external_group_id,
    external_group_path, access_profile_id, priority, is_active,
    version, changed_by, changed_at)
VALUES (
    gen_random_uuid(), :'mapping_id', :'tenant_id', :'provider_id', :'external_group_id',
    :'external_group_id', :'profile_id', 10000, true,
    1, 'installation-bootstrap', now());

INSERT INTO audit_events (
    audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
    succeeded, failure_reason, metadata_json, occurred_at)
VALUES (
    gen_random_uuid(), :'tenant_id', 'installation-bootstrap',
    'InitialAccessAdministratorRegistered', 'ExternalGroupMapping', :'mapping_id',
    true, NULL,
    jsonb_build_object(
        'providerId', :'provider_id',
        'externalGroupId', :'external_group_id',
        'profileCode', :'profile_code'),
    now());

COMMIT;
