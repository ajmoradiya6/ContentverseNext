ALTER TABLE documents
    ADD COLUMN document_type_id uuid NULL,
    ADD COLUMN document_type_code text NULL,
    ADD COLUMN document_type_name text NULL,
    ADD COLUMN document_type_row_version bigint NULL,
    ADD CONSTRAINT fk_documents_document_type
        FOREIGN KEY (tenant_id, document_type_id)
        REFERENCES document_types(tenant_id, document_type_id);

CREATE INDEX ix_documents_document_type
    ON documents(tenant_id, document_type_id, created_at DESC)
    WHERE document_type_id IS NOT NULL;

CREATE TABLE document_metadata_values (
    document_id uuid NOT NULL,
    tenant_id text NOT NULL,
    room_id uuid NOT NULL,
    document_type_id uuid NOT NULL,
    field_id uuid NOT NULL,
    field_key text NOT NULL,
    field_label text NOT NULL,
    field_type text NOT NULL,
    value_json jsonb NOT NULL,
    is_searchable boolean NOT NULL,
    is_sensitive boolean NOT NULL,
    uniqueness_scope text NOT NULL
        CHECK (uniqueness_scope IN ('None', 'Tenant', 'Room')),
    normalized_value_hash text NULL
        CHECK (normalized_value_hash IS NULL OR normalized_value_hash ~ '^[0-9a-f]{64}$'),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (document_id, field_id),
    UNIQUE (document_id, field_key),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id)
        REFERENCES rooms(tenant_id, room_id),
    FOREIGN KEY (tenant_id, document_type_id)
        REFERENCES document_types(tenant_id, document_type_id)
);

CREATE UNIQUE INDEX uq_document_metadata_tenant_value
    ON document_metadata_values(
        tenant_id, document_type_id, field_key, normalized_value_hash)
    WHERE uniqueness_scope = 'Tenant' AND normalized_value_hash IS NOT NULL;

CREATE UNIQUE INDEX uq_document_metadata_room_value
    ON document_metadata_values(
        tenant_id, room_id, document_type_id, field_key, normalized_value_hash)
    WHERE uniqueness_scope = 'Room' AND normalized_value_hash IS NOT NULL;

CREATE INDEX ix_document_metadata_searchable
    ON document_metadata_values(tenant_id, document_type_id, field_key)
    WHERE is_searchable = true AND is_sensitive = false;

CREATE TABLE document_type_sequences (
    tenant_id text NOT NULL,
    document_type_id uuid NOT NULL,
    field_id uuid NOT NULL,
    next_value bigint NOT NULL DEFAULT 1 CHECK (next_value > 0),
    PRIMARY KEY (tenant_id, document_type_id, field_id),
    FOREIGN KEY (tenant_id, document_type_id)
        REFERENCES document_types(tenant_id, document_type_id)
);
