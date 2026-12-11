CREATE TABLE capture_manifest_batches (
    manifest_batch_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    external_batch_id text NOT NULL CHECK (length(btrim(external_batch_id)) BETWEEN 1 AND 120),
    schema_version text NOT NULL CHECK (schema_version = '1.0'),
    room_id uuid NOT NULL,
    document_type_id uuid NOT NULL,
    initiated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id),
    FOREIGN KEY (tenant_id, document_type_id) REFERENCES document_types(tenant_id, document_type_id),
    UNIQUE (tenant_id, manifest_batch_id),
    UNIQUE (tenant_id, external_batch_id)
);

CREATE TABLE capture_manifest_items (
    manifest_item_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    manifest_batch_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 1 AND 10000),
    external_document_id text NOT NULL CHECK (length(btrim(external_document_id)) BETWEEN 1 AND 200),
    document_name text NOT NULL CHECK (length(btrim(document_name)) BETWEEN 1 AND 255),
    document_type_id uuid NOT NULL,
    index_fields_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    file_references_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    file_count integer NOT NULL CHECK (file_count BETWEEN 1 AND 10000),
    session_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, manifest_batch_id)
        REFERENCES capture_manifest_batches(tenant_id, manifest_batch_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_type_id) REFERENCES document_types(tenant_id, document_type_id),
    FOREIGN KEY (tenant_id, session_id) REFERENCES capture_sessions(tenant_id, session_id),
    UNIQUE (tenant_id, manifest_batch_id, ordinal),
    UNIQUE (tenant_id, manifest_batch_id, external_document_id),
    UNIQUE (tenant_id, session_id)
);

CREATE INDEX ix_capture_manifest_batches_recent
    ON capture_manifest_batches(tenant_id, updated_at DESC);

CREATE INDEX ix_capture_manifest_items_batch
    ON capture_manifest_items(tenant_id, manifest_batch_id, ordinal);

COMMENT ON TABLE capture_manifest_batches IS
    'Durable parent partitions for manifest-driven capture. Final document state remains authoritative in capture sessions.';
COMMENT ON TABLE capture_manifest_items IS
    'Validated manifest records linked one-to-one to governed capture sessions without duplicating session lifecycle state.';
