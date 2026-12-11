ALTER TABLE capture_profiles
    ADD COLUMN deleted_at timestamptz NULL;

ALTER TABLE capture_profiles
    DROP CONSTRAINT IF EXISTS capture_profiles_tenant_id_name_key;

CREATE UNIQUE INDEX uq_capture_profiles_active_name
    ON capture_profiles (tenant_id, lower(name))
    WHERE deleted_at IS NULL;

COMMENT ON COLUMN capture_profiles.deleted_at IS
    'Soft-delete marker. Historical capture sessions retain their profile reference while deleted profiles are unavailable for new capture.';
