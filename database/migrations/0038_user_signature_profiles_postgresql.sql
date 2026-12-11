CREATE TABLE user_signature_profiles (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    user_id uuid NOT NULL,
    signature_object_id uuid NULL,
    signature_media_type text NULL,
    signature_updated_at timestamptz NULL,
    initials_object_id uuid NULL,
    initials_media_type text NULL,
    initials_updated_at timestamptz NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by text NOT NULL,
    PRIMARY KEY (tenant_id, user_id),
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, signature_object_id) REFERENCES storage_objects(tenant_id, object_id),
    FOREIGN KEY (tenant_id, initials_object_id) REFERENCES storage_objects(tenant_id, object_id),
    CHECK ((signature_object_id IS NULL) = (signature_media_type IS NULL)),
    CHECK ((initials_object_id IS NULL) = (initials_media_type IS NULL))
);

CREATE INDEX ix_user_signature_profiles_signature_object
    ON user_signature_profiles(tenant_id, signature_object_id)
    WHERE signature_object_id IS NOT NULL;

CREATE INDEX ix_user_signature_profiles_initials_object
    ON user_signature_profiles(tenant_id, initials_object_id)
    WHERE initials_object_id IS NOT NULL;

COMMENT ON TABLE user_signature_profiles IS
    'Private reusable signature and initials assets owned by one canonical tenant user. Object payloads remain encrypted outside PostgreSQL.';
