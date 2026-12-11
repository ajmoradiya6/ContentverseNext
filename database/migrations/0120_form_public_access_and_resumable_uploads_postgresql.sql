CREATE TABLE form_verification_challenges (
    challenge_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    publication_id uuid NOT NULL,
    email text NOT NULL,
    code_hash text NOT NULL CHECK (length(code_hash) = 64),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts BETWEEN 0 AND 5),
    expires_at timestamptz NOT NULL,
    consumed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, challenge_id),
    FOREIGN KEY (tenant_id, publication_id) REFERENCES form_publications(tenant_id, publication_id) ON DELETE CASCADE
);
CREATE INDEX ix_form_verification_challenges_expiry ON form_verification_challenges(expires_at) WHERE consumed_at IS NULL;

CREATE TABLE form_verification_capabilities (
    capability_hash text PRIMARY KEY CHECK (length(capability_hash) = 64),
    tenant_id text NOT NULL,
    publication_id uuid NOT NULL,
    email text NOT NULL,
    expires_at timestamptz NOT NULL,
    consumed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, publication_id) REFERENCES form_publications(tenant_id, publication_id) ON DELETE CASCADE
);
CREATE INDEX ix_form_verification_capabilities_expiry ON form_verification_capabilities(expires_at) WHERE consumed_at IS NULL;

CREATE TABLE form_public_rate_limits (
    rate_key_hash text PRIMARY KEY CHECK (length(rate_key_hash) = 64),
    window_started_at timestamptz NOT NULL,
    request_count integer NOT NULL CHECK (request_count > 0),
    expires_at timestamptz NOT NULL
);
CREATE INDEX ix_form_public_rate_limits_expiry ON form_public_rate_limits(expires_at);

CREATE TABLE form_submission_upload_chunks (
    chunk_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    upload_id uuid NOT NULL,
    chunk_ordinal integer NOT NULL CHECK (chunk_ordinal > 0),
    byte_offset bigint NOT NULL CHECK (byte_offset >= 0),
    length_bytes integer NOT NULL CHECK (length_bytes > 0),
    storage_id text NOT NULL,
    object_key text NOT NULL,
    encryption_key_id text NOT NULL,
    ciphertext_size_bytes bigint NOT NULL CHECK (ciphertext_size_bytes > 0),
    plaintext_sha256 text NOT NULL CHECK (length(plaintext_sha256) = 64),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, chunk_id),
    UNIQUE (upload_id, byte_offset),
    UNIQUE (upload_id, chunk_ordinal),
    FOREIGN KEY (tenant_id, upload_id) REFERENCES form_submission_uploads(tenant_id, upload_id) ON DELETE CASCADE
);
