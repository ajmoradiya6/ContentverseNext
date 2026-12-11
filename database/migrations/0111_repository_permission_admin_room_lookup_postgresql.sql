CREATE INDEX IF NOT EXISTS ix_rooms_tenant_active_permission_admin
    ON rooms(tenant_id, lower(display_name), room_id)
    WHERE status = 'Active';

COMMENT ON INDEX ix_rooms_tenant_active_permission_admin IS
    'Supports administrator room selection for repository access recovery without granting content visibility.';
