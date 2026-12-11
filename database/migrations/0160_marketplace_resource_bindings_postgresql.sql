ALTER TABLE marketplace_pack_installations
ADD COLUMN resource_bindings_json jsonb NOT NULL DEFAULT '{}'::jsonb
CHECK (jsonb_typeof(resource_bindings_json) = 'object');

COMMENT ON COLUMN marketplace_pack_installations.resource_bindings_json IS
    'Tenant-owned governed resources selected for logical Marketplace pack slots; credentials are never stored here.';
