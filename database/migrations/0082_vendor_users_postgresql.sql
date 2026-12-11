CREATE TABLE vendor_users (
    vendor_user_id uuid PRIMARY KEY,
    provider_id text NOT NULL CHECK (length(btrim(provider_id)) BETWEEN 1 AND 120),
    provider_subject text NULL CHECK (provider_subject IS NULL OR length(btrim(provider_subject)) BETWEEN 1 AND 500),
    normalized_email text NOT NULL CHECK (length(btrim(normalized_email)) BETWEEN 3 AND 320),
    email text NOT NULL CHECK (length(btrim(email)) BETWEEN 3 AND 320),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 500),
    role text NOT NULL CHECK (role IN ('Administrator', 'Support', 'Viewer')),
    status text NOT NULL CHECK (status IN ('Active', 'Suspended')),
    version integer NOT NULL DEFAULT 1 CHECK (version > 0),
    last_signed_in_at timestamptz NULL,
    created_by text NOT NULL CHECK (length(btrim(created_by)) BETWEEN 1 AND 500),
    updated_by text NOT NULL CHECK (length(btrim(updated_by)) BETWEEN 1 AND 500),
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL,
    UNIQUE (provider_id, normalized_email)
);

CREATE INDEX ix_vendor_users_status_role
    ON vendor_users(status, role, display_name);

CREATE UNIQUE INDEX uq_vendor_users_provider_subject
    ON vendor_users(provider_id, provider_subject)
    WHERE provider_subject IS NOT NULL;

COMMENT ON TABLE vendor_users IS
    'Vendor control-center identities and least-privilege roles. Pending identities bind to an immutable provider subject only after a verified-email sign-in.';
