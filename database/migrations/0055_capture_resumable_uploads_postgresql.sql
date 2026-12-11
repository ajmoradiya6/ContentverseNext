CREATE TABLE capture_resumable_uploads (
    upload_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    session_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 1 AND 10000),
    file_name text NOT NULL CHECK (length(file_name) BETWEEN 1 AND 512),
    media_type text NOT NULL CHECK (length(media_type) BETWEEN 1 AND 200),
    total_bytes bigint NOT NULL CHECK (total_bytes BETWEEN 1 AND 67108864),
    received_bytes bigint NOT NULL DEFAULT 0 CHECK (received_bytes BETWEEN 0 AND 67108864),
    status text NOT NULL DEFAULT 'Open' CHECK (status IN ('Open', 'Completing', 'Completed')),
    expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, session_id) REFERENCES capture_sessions(tenant_id, session_id) ON DELETE CASCADE,
    UNIQUE (tenant_id, session_id, ordinal)
);

CREATE TABLE capture_resumable_upload_chunks (
    upload_id uuid NOT NULL REFERENCES capture_resumable_uploads(upload_id) ON DELETE CASCADE,
    chunk_ordinal integer NOT NULL CHECK (chunk_ordinal > 0),
    byte_offset bigint NOT NULL CHECK (byte_offset >= 0),
    length_bytes integer NOT NULL CHECK (length_bytes BETWEEN 1 AND 8388608),
    storage_id text NOT NULL,
    object_key text NOT NULL,
    encryption_key_id text NOT NULL,
    ciphertext_size_bytes bigint NOT NULL CHECK (ciphertext_size_bytes > 0),
    plaintext_sha256 text NOT NULL CHECK (length(plaintext_sha256) = 64),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (upload_id, chunk_ordinal),
    UNIQUE (upload_id, byte_offset),
    UNIQUE (object_key)
);

CREATE INDEX ix_capture_resumable_uploads_session
    ON capture_resumable_uploads(tenant_id, session_id, status, updated_at DESC);

COMMENT ON TABLE capture_resumable_uploads IS
    'Durable upload checkpoints for capture pages; payload chunks remain encrypted in object storage.';
