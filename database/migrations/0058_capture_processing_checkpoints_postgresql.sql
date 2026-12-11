CREATE TABLE capture_processing_checkpoints (
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    session_id uuid NOT NULL,
    initial_confidence numeric(5,4) NOT NULL CHECK (initial_confidence BETWEEN 0.0000 AND 1.0000),
    initial_result_json jsonb NOT NULL,
    candidate_results_json jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, session_id),
    FOREIGN KEY (tenant_id, session_id)
        REFERENCES capture_sessions(tenant_id, session_id) ON DELETE CASCADE
);

CREATE TABLE capture_processing_artifacts (
    artifact_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    session_id uuid NOT NULL,
    candidate_ordinal integer NOT NULL CHECK (candidate_ordinal BETWEEN 1 AND 10000),
    artifact_type text NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal >= 0),
    file_name text NOT NULL CHECK (length(btrim(file_name)) BETWEEN 1 AND 512),
    media_type text NOT NULL CHECK (length(btrim(media_type)) BETWEEN 1 AND 255),
    storage_id text NOT NULL,
    object_key text NOT NULL,
    encryption_key_id text NOT NULL,
    plaintext_size_bytes bigint NOT NULL CHECK (plaintext_size_bytes > 0),
    ciphertext_size_bytes bigint NOT NULL CHECK (ciphertext_size_bytes > 0),
    plaintext_sha256 text NOT NULL CHECK (length(plaintext_sha256) = 64),
    created_at timestamptz NOT NULL DEFAULT now(),
    staging_deleted_at timestamptz NULL,
    FOREIGN KEY (tenant_id, session_id)
        REFERENCES capture_processing_checkpoints(tenant_id, session_id) ON DELETE CASCADE,
    UNIQUE (tenant_id, session_id, candidate_ordinal, artifact_type, ordinal),
    UNIQUE (tenant_id, object_key)
);

CREATE INDEX ix_capture_processing_artifacts_cleanup
    ON capture_processing_artifacts (tenant_id, session_id)
    WHERE staging_deleted_at IS NULL;

COMMENT ON TABLE capture_processing_checkpoints IS
    'Durable OCR and separation checkpoints used to resume reviewed capture sessions without repeating expensive automation.';
COMMENT ON TABLE capture_processing_artifacts IS
    'Encrypted searchable-document and extracted-text outputs retained with capture staging until terminal cleanup.';
